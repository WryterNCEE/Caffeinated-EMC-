using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>The prescan taken during the movement, as TDK takes it: the receiver is in max hold while the mast and turntable of the twin travel.</summary>
public partial class EmissionsRunTests
{
    /// <summary>
    /// The template that moves continuously through the listed positions. Its band is swept on a 500 kHz step (1,941 points: the
    /// trace is read at every poll, and the staged emissions at 100 and 500 MHz are on that grid as they are on the 50 kHz grid).
    /// </summary>
    private static EmissionsTemplate Continuous(double[] heights, double[] angles)
    {
        var t = Moving(heights, angles, b => { b.ScanType = EmissionsScanType.Swept; b.StepHz = 500e3; });
        t.PrescanMotion = EmissionsPrescanMotion.Continuous;
        return t;
    }

    /// <summary>The positioner of the run on the twin, which runs at 50× life and is polled every 20 ms — real time, so the receiver is read during the travel.</summary>
    private static Sc99vRunPositioner FastTwinPositioner(VirtualBench bench, EmissionsTemplate template)
    {
        bench.Sc99v.TimeScale = 50;
        PositionerTiming Timing(Sc99vAxis axis) => PositionerTiming.For(axis) with { Poll = TimeSpan.FromMilliseconds(20) };
        return Sc99vRunPositioner.Open(template, (VirtualSc99v.TowerUris[0], "3 m"), (VirtualSc99v.TurntableUri, "turntable"), bench,
                                       Timing(Sc99vAxis.Tower), Timing(Sc99vAxis.Turntable));
    }

    [Fact]
    public void A_continuous_prescan_holds_the_maximum_while_the_positioner_moves_and_each_final_starts_where_its_emission_was_first_seen_highest()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2.5));
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(44, "V"), Polarization: "V", BestAngleDeg: 180));
        var template = Continuous(new[] { 1.0, 4 }, new[] { 0.0, 359 }); // (1, 0) → (1, 359) → (4, 359) → (4, 0): the turntable goes round at each height
        // the twin is on a stepped clock: a poll every 250 ms of its time, so the mast is sampled every 2.5 cm and the turntable every 1.5°
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.Zero }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var h = run.Scans.Single(s => s.Polarization == "H");
        Assert.StartsWith("continuous: 3 move(s) through mast 1, 4 m × turntable 0, 359°", h.Motion);
        Assert.Contains("in max hold", h.Motion);
        Assert.Equal(1941, h.Points.Count);
        // the max hold caught the emission when the mast went through 2.5 m during its travel up
        Assert.InRange(h.Points.Single(p => Math.Abs(p.Hz - 100.0e6) < 1).CorrectedDb, 39.4, 40.6);
        Assert.True(bench.Mxe.SweepsHeld > 200, $"sweeps {bench.Mxe.SweepsHeld}");
        // the kept samples say where each final point was first seen at its highest, and the final started there
        Assert.NotEmpty(h.Positions);
        Assert.All(h.Positions, p => Assert.True(p.Sampled));
        var hFinal = Assert.Single(run.Finals, f => f.Polarization == "H");
        Assert.StartsWith("started at the prescan maximum (mast 2.5", hFinal.Position);
        var seen = h.BestPositionAt(100.0e6)!;
        Assert.InRange(seen.MastReadM!.Value, 2.49, 2.56);
        Assert.InRange(seen.TurntableReadDeg!.Value, 357, 361); // during the travel up, which comes after the turn at 1 m: at the second angle
        Assert.InRange(hFinal.MarginDb, 3.3, 3.9); // measured where it was seen, and not maximised (no operator)
        var vSeen = run.Scans.Single(s => s.Polarization == "V").BestPositionAt(500.0e6)!;
        Assert.InRange(vSeen.TurntableReadDeg!.Value, 179, 184);
        Assert.Equal(4, vSeen.MastReadM!.Value, 1); // the V scan goes back along the path from the top, where H stopped: its first turn is at 4 m
        // the receiver was stopped and put back to clear-write; every move was a bounded GOTO along the path, then to the position of the final
        Assert.False(bench.Mxe.ScanRunning);
        Assert.Equal("WRIT", bench.Mxe.TraceMode);
        var log = bench.GetInstrument("mxe").CommandLog;
        Assert.Contains(":DISPlay:WINDow:TRACe1:MODE MAXHold", log);
        Assert.Contains(":INITiate2:CONTinuous ON", log);
        Assert.Contains(":SENSe:FSCan:SCAN:ABORt", log);
        var tower = bench.GetInstrument("sc99v-tower").CommandLog;
        // H: to (1, 0), up one time at 359° after the turn at 1 m; V: from (4, 0) where H stopped, down one time at 359°
        Assert.Equal(new[] { "GOTO 100", "GOTO 400", "GOTO 400", "GOTO 100" }, tower.Where(c => c.StartsWith("GOTO")).Take(4));
        Assert.All(tower, c => Assert.Contains(c.Split(' ', 2)[0], Sc99vMover.Commands));
        Assert.Contains(run.Warnings, w => w.Contains("sweeping in max hold while Caffeinated EMC moved"));
    }

    [Fact]
    public void Each_final_of_a_continuous_prescan_starts_at_its_own_emissions_position_when_the_later_seen_one_is_lower_in_frequency()
    {
        // Two emissions in one polarisation, and their samples come in the opposite order to their frequencies: 300 MHz is seen
        // highest during the climb at 2.5 m, 100 MHz only on the last leg (4 m, through 180°). A max hold keeps every earlier
        // maximum, so the later sample ties the earlier one at 300 MHz. Before 2026-10-23 the samples kept for the finals
        // were in peak order, and a tie went to the sample that was first in that list. Every final then started where the
        // emission that peaked last was seen, and was measured 9 dB low there.
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(300.0e6, Reading(42, "H"), Polarization: "H", BestHeightM: 2.5));
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H", BestHeightM: 4, BestAngleDeg: 180));
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(44, "V"), Polarization: "V", BestAngleDeg: 180));
        var template = Continuous(new[] { 1.0, 4 }, new[] { 0.0, 359 }); // (1, 0) → (1, 359) → (4, 359) → (4, 0)
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.Zero }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail}");
        var h = run.Scans.Single(s => s.Polarization == "H");
        var at300 = h.BestPositionAt(300.0e6)!;
        var at100 = h.BestPositionAt(100.0e6)!;
        Assert.InRange(at300.MastReadM!.Value, 2.49, 2.56);       // its own: the climb, not where 100 MHz peaked later
        Assert.InRange(at300.TurntableReadDeg!.Value, 357, 361);
        Assert.InRange(at100.MastReadM!.Value, 3.95, 4.05);       // its own: the last leg
        Assert.InRange(at100.TurntableReadDeg!.Value, 175, 185);
        // and each final was measured there, at the full level of its emission
        var f300 = Assert.Single(run.Finals, f => f.Polarization == "H" && Math.Abs(f.Hz - 300.0e6) < 1e6);
        var f100 = Assert.Single(run.Finals, f => f.Polarization == "H" && Math.Abs(f.Hz - 100.0e6) < 1e6);
        Assert.StartsWith("mast 2.5", f300.PrescanPosition);
        Assert.StartsWith("mast 4.0", f100.PrescanPosition);
        Assert.InRange(f300.MarginDb, 3.3, 4.7);
        Assert.InRange(f100.MarginDb, 2.8, 4.2);
    }

    [Fact]
    public void A_second_polarisation_sweeps_in_max_hold_as_the_first_did_with_the_receiver_read_once_a_second()
    {
        // caffeinated-emissions rehearse, 2026-10-21: the H polarisation held its maximum and the V polarisation "never swept" — the
        // receiver was read one time each second during the travel, and the twin ran at 50× life in real time
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(100.0e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2.5));
        bench.Mxe.Emissions.Add(new VirtualEmission(500.0e6, Reading(44, "V"), Polarization: "V", BestAngleDeg: 180));
        var template = Continuous(new[] { 1.0, 4 }, new[] { 0.0, 359 });
        using var positioner = FastTwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits) { PeekEvery = TimeSpan.FromSeconds(1) }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail} | running {bench.Mxe.ScanRunning}, continuous {bench.Mxe.ScanContinuous}, mode {bench.Mxe.TraceMode}, sweeps {bench.Mxe.SweepsHeld}");
        Assert.Equal(2, run.Scans.Count);
        Assert.All(run.Scans, s => Assert.Equal(1941, s.Points.Count));
        // when it is read one time each second, the twin sweeps one time each second (the real receiver sweeps independently): the V emission is seen, at some angle during the travel
        Assert.InRange(run.Scans.Single(s => s.Polarization == "V").Points.Single(p => Math.Abs(p.Hz - 500.0e6) < 1).CorrectedDb, 30, 44.6);
    }

    [Fact]
    public void The_console_rehearsal_of_the_high_band_sweeps_both_polarisations_in_max_hold()
    {
        // caffeinated-emissions rehearse of the 1.8-8 GHz template with continuous motion, 2026-10-21: H held its maximum and V
        // "never swept" — the same flow as that of the console, on the twins: a 6.2 s sweep, the receiver read one time each second,
        // the staged emissions of the rehearsal, and a spare mover on the mast, as the console keeps one
        EmissionsFactor Flat(string name, EmissionsFactorKind kind, double db) => new() { Name = name, Kind = kind, Points = { new CorrectionPoint(1e9, db), new CorrectionPoint(9e9, db) } };
        var factors = new Dictionary<string, EmissionsFactor>(StringComparer.OrdinalIgnoreCase) { ["Horn"] = Flat("Horn", EmissionsFactorKind.AntennaFactor, 30), ["Cable"] = Flat("Cable", EmissionsFactorKind.CableLoss, 4) };
        var limits = new Dictionary<string, LimitLine>(StringComparer.OrdinalIgnoreCase) { ["Avg"] = new LimitLine { Name = "Avg", Points = { new(1e9, 54), new(9e9, 54) } } };
        var template = new EmissionsTemplate
        {
            Name = "high", Positioner = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359 },
            PrescanHeightsM = { 1, 4 }, PrescanAnglesDeg = { 0, 359 }, PrescanMotion = EmissionsPrescanMotion.Continuous,
            Bands =
            {
                new EmissionsBand
                {
                    Name = "1.8 - 8 GHz", StartHz = 1.8e9, StopHz = 8e9, RbwHz = 1e6, StepHz = 500e3, ScanType = EmissionsScanType.Swept, AttenuationDb = 10,
                    AntennaFactor = "Horn", Factors = { "Cable" }, ScanLimitName = "Avg",
                    Finals = { new EmissionsFinal { Detector = EmissionsDetector.Peak, LimitName = "Avg", DwellS = 1 }, new EmissionsFinal { Detector = EmissionsDetector.CisprAverage, LimitName = "Avg", DwellS = 1 } },
                }
            }
        };
        var (bench, rx) = Twin();
        EmissionsRehearsal.Stage(bench.Mxe, template, factors, limits);
        using var spare = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, VirtualSc99v.TowerUris[0]), TransportFactory.Create(VirtualSc99v.TowerUris[0], bench), Sc99vAxis.Tower,
                                         PositionerRange.For(Sc99vAxis.Tower, template.Positioner));
        spare.Connect();
        using var positioner = FastTwinPositioner(bench, template);

        var run = new EmissionsRunner(factors, limits) { PeekEvery = TimeSpan.FromSeconds(1) }.Run(template, rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true }, default, positioner);

        Assert.True(run.Outcome == "complete", $"{run.Outcome}: {run.OutcomeDetail} | running {bench.Mxe.ScanRunning}, continuous {bench.Mxe.ScanContinuous}, mode {bench.Mxe.TraceMode}, sweeps {bench.Mxe.SweepsHeld}");
        Assert.Equal(2, run.Scans.Count);
        Assert.All(run.Scans, s => { Assert.Equal(12401, s.Points.Count); Assert.Contains("in max hold", s.Motion); });
    }

    [Fact]
    public void The_plan_knows_CISPR_16_2_3_Table_4s_prescan_heights_and_says_which_are_missing()
    {
        Assert.Equal(new[] { 1.0, 1.5, 2, 2.5 }, EmissionsPlan.Table4HeightsM(3, 30e6, 1e9, "H"));
        Assert.Equal(new[] { 1.0, 1.5, 2 }, EmissionsPlan.Table4HeightsM(3, 30e6, 1e9, "V"));
        Assert.Equal(new[] { 2.5 }, EmissionsPlan.Table4HeightsM(3, 30e6, 90e6, "H"));
        Assert.Equal(new[] { 1.0, 1.5, 2.5, 4 }, EmissionsPlan.Table4HeightsM(10, 30e6, 1e9, "H"));
        Assert.Equal(new[] { 1.0, 1.5, 2, 3.5 }, EmissionsPlan.Table4HeightsM(10, 30e6, 1e9, "V"));
        Assert.Empty(EmissionsPlan.Table4HeightsM(3, 1.8e9, 8e9, "H")); // above 1 GHz the antenna is aimed at the source as an alternative (7.3.6.1)
        Assert.Empty(EmissionsPlan.Table4HeightsM(5, 30e6, 1e9, "H"));

        var t = Moving(new[] { 1.0, 2, 3, 4 }, Array.Empty<double>());
        t.MeasurementDistance = "3 m";
        var plan = EmissionsPlan.Check(t, Factors, Limits);
        Assert.Contains(plan.Warnings, w => w.Contains("Table 4 recommends prescan heights of 1, 1.5, 2, 2.5 m at 3 m") && w.Contains("not 1.5, 2.5 m"));
        t.PrescanHeightsM = new() { 1, 1.5, 2, 2.5 };
        Assert.DoesNotContain(EmissionsPlan.Check(t, Factors, Limits).Warnings, w => w.Contains("Table 4"));
        Assert.Equal(new[] { 1.0, 1.5, 2, 2.5 }, EmissionsPlan.Table4HeightsM(t));
        t.MeasurementDistance = ""; // no distance: nothing to recommend, nothing said
        Assert.DoesNotContain(EmissionsPlan.Check(t, Factors, Limits).Warnings, w => w.Contains("Table 4"));
    }

    [Fact]
    public void The_plan_says_when_the_prescan_does_not_explore_the_full_turn_or_the_whole_mast_and_what_a_max_hold_can_miss()
    {
        // at fixed positions: azimuths more than 90° apart
        var few = Moving(new[] { 1.0 }, new[] { 0.0, 180 });
        Assert.Contains(EmissionsPlan.Check(few, Factors, Limits).Warnings, w => w.Contains("2 azimuth(s) (0, 180°), up to 180° apart") && w.Contains("every 22.5°"));
        var quadrants = Moving(new[] { 1.0 }, new[] { 0.0, 90, 180, 270 });
        Assert.DoesNotContain(EmissionsPlan.Check(quadrants, Factors, Limits).Warnings, w => w.Contains("azimuth(s)"));

        // during the movement: travel that is less than 1–4 m or less than a full turn, and what a max hold can miss
        var partial = Continuous(new[] { 1.0, 3 }, new[] { 0.0, 180 });
        var warnings = EmissionsPlan.Check(partial, Factors, Limits).Warnings;
        Assert.Contains(warnings, w => w.Contains("the mast travels 1–3 m, not the whole 1–4 m"));
        Assert.Contains(warnings, w => w.Contains("the turntable turns 0–180°, not a full turn"));
        Assert.Contains(warnings, w => w.Contains("holds the maximum for about") && w.Contains("synchronous with the period of the sweep"));
        Assert.DoesNotContain(warnings, w => w.Contains("a swept one can be repeated")); // the caveat of the hold replaces the single-sweep caveat
        var full = Continuous(new[] { 1.0, 4 }, new[] { 0.0, 359 });
        Assert.DoesNotContain(EmissionsPlan.Check(full, Factors, Limits).Warnings, w => w.Contains("not the whole") || w.Contains("not a full turn"));
    }

    [Fact]
    public void The_plan_refuses_continuous_motion_with_a_stepped_band_or_one_position_and_says_when_few_sweeps_fit()
    {
        var stepped = Moving(new[] { 1.0, 4 }, new[] { 0.0, 359 });
        stepped.PrescanMotion = EmissionsPrescanMotion.Continuous;
        Assert.Contains(EmissionsPlan.Check(stepped, Factors, Limits).Problems, p => p.Contains("is stepped") && p.Contains("must have a swept band"));

        var one = Continuous(new[] { 2.0 }, Array.Empty<double>());
        Assert.Contains(EmissionsPlan.Check(one, Factors, Limits).Problems, p => p.Contains("a minimum of two positions"));

        var good = Continuous(new[] { 1.0, 4 }, new[] { 0.0, 359 });
        Assert.Equal(149.7, good.EstimatedMotionS(), 1); // a turn at 6°/s at 1 m, 3 m up at 10 cm/s, a turn back at 4 m
        Assert.Equal("continuously through mast 1, 4 m × turntable 0, 359°, the receiver in max hold", good.DescribePrescanMotion());
        Assert.Equal("at mast 1, 4 m × turntable 0, 359°", Moving(new[] { 1.0, 4 }, new[] { 0.0, 359 }).DescribePrescanMotion());
        var plan = EmissionsPlan.Check(good, Factors, Limits);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("fit the"));

        // a short path: one sweep of 0.97 s fits the second during which the mast moves
        var brief = Continuous(new[] { 1.0, 1.1 }, Array.Empty<double>());
        Assert.Contains(EmissionsPlan.Check(brief, Factors, Limits).Warnings, w => w.Contains("sweep(s) of 0.97 s fit the 1 s"));
    }

    [Fact]
    public void The_twin_sweeps_at_each_fetch_while_scanning_continuously_and_holds_the_maximum()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 0;
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, 50, BestHeightM: 2));
        rx.PrepareScan(EmiScanSettings.Of(Swept().Bands[0]));
        var mxe = bench.GetInstrument("mxe");
        double At300() => MxeScanner.ParsePairs(mxe.Handle(":FETCh:FSCan2?")!).Single(p => Math.Abs(p.Hz - 300e6) < 1).Dbuv;

        mxe.Handle(":DISPlay:WINDow:TRACe1:MODE MAXHold");
        mxe.Handle(":INITiate2:CONTinuous ON");
        Assert.True(bench.Mxe.ScanRunning);
        bench.Sc99v.Tower.Position = 100;
        Assert.InRange(At300(), 43.4, 44.6); // 6 dB down, a metre from its best height (the ±0.5 dB ripple of the twin)
        bench.Sc99v.Tower.Position = 200;
        Assert.InRange(At300(), 49.4, 50.6);
        bench.Sc99v.Tower.Position = 100;
        Assert.InRange(At300(), 49.4, 50.6); // held
        Assert.Equal(3, bench.Mxe.SweepsHeld);

        // clear-write: each sweep replaces the last sweep; stopped: a fetch does not sweep now
        mxe.Handle(":DISPlay:WINDow:TRACe1:MODE WRITe");
        Assert.InRange(At300(), 43.4, 44.6);
        mxe.Handle(":SENSe:FSCan:SCAN:ABORt");
        Assert.False(bench.Mxe.ScanRunning);
        bench.Sc99v.Tower.Position = 200;
        Assert.InRange(At300(), 43.4, 44.6);
    }

    [Fact]
    public void A_max_hold_whose_trace_was_never_swept_is_refused_and_the_scan_stopped_all_the_same()
    {
        var (bench, rx) = Twin();
        var s = EmiScanSettings.Of(Swept().Bands[0]);
        rx.PrepareScan(s);
        bench.Mxe.ScanNeverWritesTrace = true;
        rx.StartMaxHold(s);
        Assert.True(bench.Mxe.ScanRunning);

        var ex = Assert.Throws<ScpiException>(() => rx.StopMaxHold(s));

        Assert.Contains("never swept", ex.Message);
        Assert.False(bench.Mxe.ScanRunning);
        Assert.Equal("WRIT", bench.Mxe.TraceMode);
    }
}
