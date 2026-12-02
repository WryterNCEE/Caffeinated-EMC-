using System.Net;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>A prescan for which the run itself moves the mast and turntable, on the twins.</summary>
public partial class EmissionsRunTests
{
    /// <summary>The test template with prescan positions, and the turntable range of the twin (0–359°).</summary>
    private static EmissionsTemplate Moving(double[] heights, double[] angles, Action<EmissionsBand>? edit = null)
    {
        var t = Template(edit);
        t.Positioner = new EmissionsPositionerLimits { TurntableMinDeg = 0, TurntableMaxDeg = 359 };
        t.PrescanHeightsM = heights.ToList();
        t.PrescanAnglesDeg = angles.ToList();
        return t;
    }

    /// <summary>The positioner of the run on the first mast of the twin and its turntable, on a clock that advances only while a move waits.</summary>
    private static Sc99vRunPositioner TwinPositioner(VirtualBench bench, EmissionsTemplate template, Action<double>? onSleep = null)
    {
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        PositionerTiming Timing(Sc99vAxis axis) => PositionerTiming.For(axis) with { Sleep = d => { t += d.TotalSeconds; onSleep?.Invoke(t); } };
        return Sc99vRunPositioner.Open(template, (VirtualSc99v.TowerUris[0], "3 m"), (VirtualSc99v.TurntableUri, "turntable"), bench,
                                       Timing(Sc99vAxis.Tower), Timing(Sc99vAxis.Turntable));
    }

    private static string Mnemonic(string command) => command.Split(' ', 2)[0];

    [Fact]
    public void A_moving_prescan_scans_at_every_position_keeps_the_maximum_and_starts_each_final_where_it_was_found()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        // one emission is strongest with the mast at 2 m (6 dB weaker for each metre away from it), and one is strongest at 90° of turntable
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2));
        bench.Mxe.Emissions.Add(new VirtualEmission(500.04e6, Reading(44, "V"), Polarization: "V", BestAngleDeg: 90));
        var template = Moving(new[] { 1.0, 2, 3 }, new[] { 0.0, 90 });
        using var positioner = TwinPositioner(bench, template);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);

        Assert.Equal("complete", run.Outcome);
        Assert.Contains("6 position(s) each", run.OutcomeDetail);
        var h = run.Scans.Single(s => s.Polarization == "H");
        // height by height, with the turntable through its angles at each height (as listed at 1 m, back at 2 m, as listed at 3 m): six positions, each read back
        Assert.Equal(new[] { (1.0, 0.0), (1.0, 90.0), (2.0, 90.0), (2.0, 0.0), (3.0, 0.0), (3.0, 90.0) }, h.Positions.Select(p => (p.MastM!.Value, p.TurntableDeg!.Value)));
        // the V scan goes back along the same path from where the H scan stopped: no return trip to (1 m, 0°) without a scan
        Assert.Equal(new[] { (3.0, 90.0), (3.0, 0.0), (2.0, 0.0), (2.0, 90.0), (1.0, 90.0), (1.0, 0.0) },
                     run.Scans.Single(s => s.Polarization == "V").Positions.Select(p => (p.MastM!.Value, p.TurntableDeg!.Value)));
        Assert.All(h.Positions, p => { Assert.Equal(p.MastM!.Value, p.MastReadM!.Value, 2); Assert.Equal(p.TurntableDeg!.Value, p.TurntableReadDeg!.Value, 1); });
        Assert.All(h.Positions, p => Assert.Equal(h.Points.Count, p.Points.Count));
        // the trace of the scan is the maximum of the positions: the emission at its full level, as found at 2 m; 6 dB down at 1 m
        Assert.InRange(h.Points.Single(p => Math.Abs(p.Hz - 100.02e6) < 1).CorrectedDb, 39.4, 40.6);
        Assert.InRange(h.Positions[0].Points.Single(p => Math.Abs(p.Hz - 100.02e6) < 1).CorrectedDb, 33.4, 34.6);
        Assert.Equal("mast 2.00 m, turntable 90°", h.BestPositionAt(100.02e6)!.Describe()); // the first 2 m position on the path (the angle makes no difference to this emission)
        Assert.Equal(2.0, h.Positions.MaxBy(p => p.MaxCorrectedDb)!.MastM);
        // each final started where the prescan found it highest, and was measured there: the H final at 2 m, the V final at 90°
        var hFinal = Assert.Single(run.Finals, f => f.Polarization == "H");
        Assert.Equal("mast 2.00 m, turntable 90°", hFinal.PrescanPosition);
        Assert.StartsWith("started at the prescan maximum (mast 2.00 m, turntable 90°)", hFinal.Position);
        Assert.Equal(3.52, hFinal.MarginDb, 2);
        var vFinal = Assert.Single(run.Finals, f => f.Polarization == "V");
        Assert.Equal(90.0, run.Scans.Single(s => s.Polarization == "V").BestPositionAt(500.04e6)!.TurntableDeg);
        Assert.Contains("turntable 90°", vFinal.PrescanPosition);
        Assert.Equal(2.02, vFinal.MarginDb, 2);
        // where each final was taken, in numbers: the positioner was read immediately before the measurement
        Assert.InRange(hFinal.MastM!.Value, 1.98, 2.02);
        Assert.InRange(hFinal.TurntableDeg!.Value, 89, 91);
        Assert.InRange(vFinal.MastM!.Value, 2.98, 3.02);
        Assert.InRange(vFinal.TurntableDeg!.Value, 89, 91);
        // every move was a bounded GOTO through the mover; every scan first, then the finals polarisation by polarisation —
        // the polarisation of the antenna first (V, after the last scan), so the antenna is turned only one more time, back to H
        var tower = bench.GetInstrument("sc99v-tower").CommandLog;
        Assert.Equal(new[] { "GOTO 100", "GOTO 100", "GOTO 200", "GOTO 200", "GOTO 300", "GOTO 300",   // H: the six positions, height by height
                             "GOTO 300", "GOTO 300", "GOTO 200", "GOTO 200", "GOTO 100", "GOTO 100",   // V: back along the path from 3 m
                             "GOTO 300", "GOTO 200" },                                                 // the V final at 3 m (first seen at its highest there, during the travel back), then the H final at 2 m
                     tower.Where(c => c.StartsWith("GOTO")));
        Assert.Equal(new[] { "PV", "PH" }, tower.Where(c => c is "PV" or "PH"));
        Assert.DoesNotContain(tower, c => c is "UP" or "DN");
        Assert.All(tower, c => Assert.Contains(Mnemonic(c), Sc99vMover.Commands));
        var table = bench.GetInstrument("sc99v-turntable").CommandLog;
        Assert.Equal(new[] { "GOTO 0", "GOTO 90", "GOTO 90", "GOTO 0", "GOTO 0", "GOTO 90",   // H: the six positions, the turntable back and forth at each height
                             "GOTO 90", "GOTO 0", "GOTO 0", "GOTO 90", "GOTO 90", "GOTO 0",   // V: back along the path from 90°
                             "GOTO 90", "GOTO 90" },                                          // the V final at 90°, then the H final at 90° (its 2 m seen first there)
                     table.Where(c => c.StartsWith("GOTO")));
        Assert.All(table, c => Assert.Contains(Mnemonic(c), Sc99vMover.Commands));
        Assert.False(bench.Sc99v.Tower.PositionRedefined);
        Assert.Contains(run.Warnings, w => w.Contains("moving the mast and turntable itself") && w.Contains("mast 1, 2, 3 m × turntable 0, 90°"));
        Assert.Equal("mast '3 m' at virtual://sc99v-tower; turntable 'turntable' at virtual://sc99v-turntable", run.Positioner);
        Assert.True(bench.Mxe.MetersContinuous); // released as always
    }

    [Fact]
    public void A_moving_prescan_is_refused_before_anything_moves_without_a_positioner_or_with_a_position_the_controller_would_refuse()
    {
        var (bench, rx) = Twin();
        var mxe = bench.GetInstrument("mxe");
        var tower = bench.GetInstrument("sc99v-tower");
        var template = Moving(new[] { 1.0, 2, 3.8 }, Array.Empty<double>());

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.Equal("refused", run.Outcome);
        Assert.Contains("no mast or turntable is set up", run.OutcomeDetail);
        Assert.Empty(mxe.CommandLog);

        // the antenna of the twin is permitted to be vertical only up to 3.5 m: when V is measured, 3.8 m is refused at the start, not with the mast half-way up
        bench.Sc99v.Tower.VerticalUpper = 350;
        using var positioner = TwinPositioner(bench, template);
        run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);
        Assert.Equal("refused", run.Outcome);
        Assert.Contains("vertical only between 1 and 3.5 m", run.OutcomeDetail);
        Assert.Contains("3.8 m", run.OutcomeDetail);
        Assert.DoesNotContain(tower.CommandLog, c => c.StartsWith("GOTO") || c is "PV" or "PH");
        Assert.Empty(mxe.CommandLog);

        // only H: the vertical limits do not apply, only the mast moves, and the turntable (no angles listed) is never turned
        template.Polarizations = new() { "H" };
        run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), default, positioner);
        Assert.Equal("complete", run.Outcome);
        var scan = run.Scans.Single();
        Assert.Equal(new double?[] { 1.0, 2, 3.8 }, scan.Positions.Select(p => p.MastM));
        Assert.All(scan.Positions, p => Assert.Null(p.TurntableDeg));
        Assert.DoesNotContain(bench.GetInstrument("sc99v-turntable").CommandLog, c => c.StartsWith("GOTO"));
        Assert.All(run.Finals, f => Assert.StartsWith("started at the prescan maximum (mast ", f.Position));

        // angles without a turntable channel; a turntable with continuous rotation on (its soft limits off)
        var withAngles = Moving(new[] { 1.0 }, new[] { 0.0, 180 });
        using var mastOnly = Sc99vRunPositioner.Open(withAngles, (VirtualSc99v.TowerUris[0], "3 m"), null, bench);
        var (bench2, rx2) = Twin();
        run = new EmissionsRunner(Factors, Limits).Run(withAngles, rx2, new Operator(bench2.Mxe), new EmissionsRun(), default, mastOnly);
        Assert.Equal("refused", run.Outcome);
        Assert.Contains("no turntable is set up", run.OutcomeDetail);
        bench.Sc99v.Turntable.ContinuousRotation = true;
        using var both = TwinPositioner(bench, withAngles);
        run = new EmissionsRunner(Factors, Limits).Run(withAngles, rx2, new Operator(bench2.Mxe), new EmissionsRun(), default, both);
        Assert.Equal("refused", run.Outcome);
        Assert.Contains("continuous rotation is ON", run.OutcomeDetail);
        Assert.Empty(bench2.GetInstrument("mxe").CommandLog);
    }

    [Fact]
    public void The_plan_checks_the_prescan_positions_against_the_ranges_and_says_what_they_cost()
    {
        var plan = EmissionsPlan.Check(Moving(new[] { 1.0, 2, 4.5 }, new[] { 0.0, 400 }), Factors, Limits);
        Assert.Contains(plan.Problems, p => p.Contains("prescan height 4.5 m is outside the mast range 1–4 m"));
        Assert.Contains(plan.Problems, p => p.Contains("prescan angle 400° is outside the turntable range 0–359°"));

        var t = Moving(new[] { 1.0, 1 }, new[] { 0.0 });
        t.Positioner = null;
        plan = EmissionsPlan.Check(t, Factors, Limits);
        Assert.Contains(plan.Problems, p => p.Contains("listed twice"));
        Assert.Contains(plan.Problems, p => p.Contains("no turntable range"));

        // the order in which the positions are taken: height by height, with the turntable through its angles as listed at one height and back at the next
        t = Moving(new[] { 3.0, 1, 2 }, new[] { 0.0, 90, 180 });
        Assert.Equal(new[] { (1.0, 0.0), (1.0, 90.0), (1.0, 180.0), (2.0, 180.0), (2.0, 90.0), (2.0, 0.0), (3.0, 0.0), (3.0, 90.0), (3.0, 180.0) },
                     t.PrescanPositions().Select(p => (p.HeightM!.Value, p.AngleDeg!.Value)));
        Assert.Equal("mast 1, 2, 3 m × turntable 0, 90, 180°", t.DescribePrescanPositions());
        Assert.True(EmissionsPlan.Check(t, Factors, Limits).Ok);
        Assert.False(Template().MovesPositioner);
        Assert.Empty(Template().PrescanPositions());

        // 16 positions × 2 polarisations × 16,167 points at approximately 6 ms each: most of an hour, and the plan says so
        var warnings = EmissionsPlan.Check(Moving(new[] { 1.0, 2, 3, 4 }, new[] { 0.0, 90, 180, 270 }), Factors, Limits).Warnings;
        Assert.Contains(warnings, w => w.Contains("16 position(s) per polarisation") && w.Contains("min of scan time"));
        Assert.DoesNotContain(EmissionsPlan.Check(Moving(new[] { 1.0, 2 }, Array.Empty<double>()), Factors, Limits).Warnings, w => w.Contains("min of scan time"));
    }

    [Fact]
    public void Stop_during_a_move_stops_the_mast_with_ST_and_ends_the_run_aborted()
    {
        var (bench, rx) = Twin();
        var template = Moving(new[] { 1.0, 3 }, Array.Empty<double>());
        using var cts = new CancellationTokenSource();
        // the operator presses Stop while the mast moves from 1 to 3 m
        using var positioner = TwinPositioner(bench, template, onSleep: _ => { if (bench.Sc99v.Tower.Position > 150) cts.Cancel(); });

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun(), cts.Token, positioner);

        Assert.Equal("aborted", run.Outcome);
        // and what the stop did (the review of 2026-10-27)
        Assert.Equal("stopped by the operator: the move was cancelled — Caffeinated EMC sent ST and read back the stop (the positioner is at rest)", run.OutcomeDetail);
        Assert.Contains("ST", bench.GetInstrument("sc99v-tower").CommandLog);
        Assert.False(bench.Sc99v.Tower.Moving);
        Assert.InRange(bench.Sc99v.Tower.Position, 150, 200);
        Assert.Empty(run.Scans); // the H scan had one position of two: not a scan
        Assert.True(bench.Mxe.MetersContinuous);
    }

    [Fact]
    public void The_record_keeps_each_positions_trace_and_the_report_says_where_the_prescan_was_taken()
    {
        var (bench, rx) = Twin();
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H"), Polarization: "H", BestHeightM: 2));
        var template = Moving(new[] { 1.0, 2 }, new[] { 0.0 });
        template.Polarizations = new() { "H" };
        using var positioner = TwinPositioner(bench, template);
        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" }, default, positioner);
        Assert.Equal("complete", run.Outcome);

        var root = Path.Combine(Path.GetTempPath(), "caffeinated-emi-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var dir = EmissionsRecords.Save(data, run, new AuditLog(data));
            foreach (var f in new[] { "scan 30-1000 H.csv", "scan 30-1000 H at 1.00 m 0 deg.csv", "scan 30-1000 H at 2.00 m 0 deg.csv" })
                Assert.True(File.Exists(Path.Combine(dir, f)), f);

            // read back in full: the trace of each position from its CSV, so that the best position can be found again
            var back = EmissionsRecords.Load(dir);
            var scan = back.Scans.Single();
            Assert.Equal(2, scan.Positions.Count);
            Assert.Equal(run.Scans[0].Positions[1].Points.Count, scan.Positions[1].Points.Count);
            Assert.Equal(run.Scans[0].Positions[1].PointCount, scan.Positions[1].PointCount);
            Assert.Equal("mast 2.00 m, turntable 0°", scan.BestPositionAt(100.02e6)!.Describe());
            Assert.Equal(2.0, scan.Positions[1].MastReadM!.Value, 2);

            var html = File.ReadAllText(Path.Combine(dir, "report.html"));
            Assert.Contains("the prescan taken by the run moving the mast and turntable itself", html);
            Assert.Contains(WebUtility.HtmlEncode("mast 1, 2 m × turntable 0°"), html);
            Assert.Contains(WebUtility.HtmlEncode("started at the prescan maximum (mast 2.00 m, turntable 0°)"), html);
            Assert.Contains("the prescan at 2 position(s) the run moved to", html);
            var finals = File.ReadAllText(Path.Combine(dir, "finals.csv"));
            Assert.Contains("prescan_position", finals);
            Assert.Contains("mast 2.00 m, turntable 0°", finals);
            Assert.True(SessionIntegrity.Verify(dir, new AuditLog(data)).Ok);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_twin_reads_an_emission_lower_away_from_its_best_height_and_angle()
    {
        var bench = new VirtualBench();
        bench.Mxe.NoiseFloorDbuv = 0;
        bench.Mxe.Emissions.Add(new VirtualEmission(300e6, 50, BestHeightM: 2, BestAngleDeg: 90));
        bench.Sc99v.Tower.Position = 100;
        bench.Sc99v.Turntable.Position = 0;
        Assert.Equal(50 - 6 - 9, bench.Mxe.LevelDbuvAt(300e6, 120e3), 6);
        bench.Sc99v.Tower.Position = 200;
        bench.Sc99v.Turntable.Position = 90;
        Assert.Equal(50, bench.Mxe.LevelDbuvAt(300e6, 120e3), 6);
        bench.Sc99v.Turntable.Position = 350; // 100° away in the shorter direction
        Assert.Equal(40, bench.Mxe.LevelDbuvAt(300e6, 120e3), 6);
        // an emission with no best position reads the same everywhere
        bench.Mxe.Emissions.Add(new VirtualEmission(400e6, 30));
        Assert.Equal(30, bench.Mxe.LevelDbuvAt(400e6, 120e3), 6);
    }

    [Fact]
    public void The_scans_alternate_their_polarisations_band_by_band_and_a_two_axis_move_runs_both_at_once_and_stops_both_on_a_refusal()
    {
        // band 1 H then V, band 2 V then H, band 3 H then V: one antenna turn for each band change, never two in sequence
        var t = Moving(new[] { 1.0, 2 }, new[] { 0.0, 90 });
        t.Bands.Add(new EmissionsBand { Name = "b2", StartHz = 300e6, StopHz = 400e6, RbwHz = 120e3, StepHz = 60e3, Finals = { }, ScanLimitName = "" });
        t.Bands.Add(new EmissionsBand { Name = "b3", StartHz = 400e6, StopHz = 500e6, RbwHz = 120e3, StepHz = 60e3, Finals = { }, ScanLimitName = "" });
        Assert.Equal(new[] { ("30-1000", "H"), ("30-1000", "V"), ("b2", "V"), ("b2", "H"), ("b3", "H"), ("b3", "V") },
                     EmissionsRunner.ScanOrder(t).Select(x => (x.Band.Name, x.Polarization)));

        // both axes at the same time: each has its own GOTO, and each is read back
        var (bench, _) = Twin();
        var template = Moving(new[] { 1.0, 3 }, new[] { 0.0, 90 });
        using var positioner = TwinPositioner(bench, template);
        var (mast, table) = positioner.MoveTo(3.0, 90.0, default);
        Assert.Equal(3.0, mast!.Value, 2);
        Assert.Equal(90.0, table!.Value, 1);
        Assert.Contains("GOTO 300", bench.GetInstrument("sc99v-tower").CommandLog);
        Assert.Contains("GOTO 90", bench.GetInstrument("sc99v-turntable").CommandLog);
        var one = positioner.MoveTo(null, 2.0, default); // one axis given: only that one moves
        Assert.Null(one.MastM);
        Assert.Equal(2.0, one.TurntableDeg!.Value, 1);

        // a height that the controller would refuse (outside the soft limits) stops the move before anything is sent for it, and
        // the move of the turntable with it: nothing continues to turn
        Assert.ThrowsAny<Exception>(() => positioner.MoveTo(9.0, 45.0, default));
        Assert.False(bench.Sc99v.Turntable.Moving);
        Assert.False(bench.Sc99v.Tower.Moving);
    }
}
