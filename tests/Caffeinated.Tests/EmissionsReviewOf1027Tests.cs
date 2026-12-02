using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// A new review of the second desk pass (2026-10-27): the chamber-clear question after the prompt of the scan; an error
/// of the receiver during an automatic maximisation stays an error of the receiver; a stop that is not read back is never
/// accepted as a stop; a quiet scan is judged against a sloping floor.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void After_the_scans_prompt_the_finals_first_move_waits_for_the_chamber_to_be_said_clear()
    {
        // no prescan positions: each scan pauses so that the operator can set the mast, turntable and EUT — possibly in the chamber.
        // The automatic maximisation then moves both by itself.
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(300.0e6, Reading(40, "H"), Polarization: "H"));
        var template = AutoMaximising(b => b.MaxPeaks = 1);
        template.Polarizations = new List<string> { "H" };
        using var positioner = TwinPositioner(bench, template);
        var op = new NotClearOperator(bench.Mxe);

        var run = new EmissionsRunner(Factors, Limits).Run(template, rx, op, new EmissionsRun(), default, positioner);

        Assert.Equal("aborted", run.Outcome);
        Assert.Single(op.Asked);
        Assert.Empty(run.Finals);
    }

    /// <summary>A positioner whose turntable move reads the callback of the caller and stops in the same way as the Sunol mover.</summary>
    private sealed class StoppingPositioner(bool atRest) : IEmissionsPositioner
    {
        public bool HasMast => true;
        public bool HasTurntable => true;
        public string Describe() => "stopping twin";
        public IReadOnlyList<string> Check(IReadOnlyList<double> heightsM, IReadOnlyList<double> anglesDeg, IReadOnlyList<string> polarizations) => Array.Empty<string>();
        public void SetPolarization(string polarization, CancellationToken cancel) { }
        public double MoveMast(double heightM, CancellationToken cancel, Action<double>? whileMoving = null) => heightM;
        public double MoveTurntable(double deg, CancellationToken cancel, Action<double>? whileMoving = null)
        {
            try { whileMoving?.Invoke(deg); }
            catch (Exception ex)
            {
                if (!atRest) throw new SafetyException($"{ex.Message} — ST sent, but the position is still changing", ex);
                throw new ScpiException($"{ex.Message} — ST sent, stop read back (at rest)");
            }
            return deg;
        }
        public (double? MastM, double? TurntableDeg) MoveTo(double? heightM, double? deg, CancellationToken cancel) => (heightM, deg);
        public string ReadPosition() => "";
        public (double? MastM, double? TurntableDeg) ReadPositions() => (null, null);
        public event Action<Sc99vAxis, double>? PositionRead { add { } remove { } }
        public void Dispose() { }
    }

    [Fact]
    public void A_receivers_error_while_an_axis_moves_stays_the_receivers_once_the_stop_is_read_back()
    {
        var marked = new FaultMarkingPositioner(new StoppingPositioner(atRest: true), _ => true);
        var ex = Assert.Throws<BusFaultException>(() => marked.MoveTurntable(90, default, _ => throw new BusFaultException("MXE", "CALC:MARK:Y?", "no answer")));
        Assert.Contains("MXE", ex.Message);

        Assert.Throws<ScpiException>(() => marked.MoveTurntable(90, default, _ => throw new ScpiException("MXE: -1000 from a meter")));

        // the stop is NOT read back: it is a fault of the positioner, for any cause
        var unsure = new FaultMarkingPositioner(new StoppingPositioner(atRest: false), _ => true);
        var fault = Assert.Throws<PositionerFaultException>(() => unsure.MoveTurntable(90, default, _ => throw new ScpiException("MXE: -1000 from a meter")));
        Assert.IsType<SafetyException>(fault.InnerException);

        // a failure of the positioner itself, with no reading of the caller in it: it is a fault of the positioner
        Assert.Throws<PositionerFaultException>(() => new FaultMarkingPositioner(new FailingPositioner(), _ => true).MoveTurntable(90, default));
    }

    [Fact]
    public void A_scan_on_a_sloping_floor_with_nothing_on_it_is_quiet_and_one_with_an_emission_is_not()
    {
        // a 1–18 GHz floor that increases 20 dB across the band (the antenna factor, the slope of a preamp), with a small quantity of noise on it
        var random = new Random(7);
        var floor = Enumerable.Range(0, 4000).Select(i => new EmissionsPoint(1e9 + i * 4.25e6, 0, 20 + 20.0 * i / 4000 + random.NextDouble() * 2, null)).ToList();
        Assert.True(EmissionsRunner.StandsAbove(floor) < EmissionsRunner.QuietDb);

        var withOne = floor.ToList();
        withOne[2000] = withOne[2000] with { CorrectedDb = withOne[2000].CorrectedDb + 15 };
        Assert.True(EmissionsRunner.StandsAbove(withOne) > EmissionsRunner.QuietDb);
    }
}

public partial class Sc99vPositionerTests
{
    [Fact]
    public void A_cancel_whose_stop_is_not_read_back_is_a_safety_fault_not_a_cancel()
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        bench.Sc99v.Tower.IgnoresStop = true;
        using var cts = new CancellationTokenSource();
        var timing = PositionerTiming.For(Sc99vAxis.Tower) with
        {
            Sleep = d => { t += d.TotalSeconds; if (t > 3) cts.Cancel(); }
        };
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri), TransportFactory.Create(TowerUri, bench),
                               Sc99vAxis.Tower, PositionerRange.For(Sc99vAxis.Tower, null), timing);
        m.Connect();

        var ex = Assert.Throws<SafetyException>(() => m.MoveTo(400, cts.Token));
        Assert.Contains("still changes", ex.Message);
    }

    [Fact]
    public void The_speed_setting_a_move_wrote_is_put_back_as_it_was_found()
    {
        var bench = new VirtualBench();
        var t = 0.0;
        bench.Sc99v.Clock = () => t;
        bench.Sc99v.Tower.Speed = 1; // as TDK or the front panel left it
        var timing = PositionerTiming.For(Sc99vAxis.Tower) with { Sleep = d => t += d.TotalSeconds };
        var m = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, TowerUri), TransportFactory.Create(TowerUri, bench),
                               Sc99vAxis.Tower, PositionerRange.For(Sc99vAxis.Tower, null), timing) { Speed = 3 };
        m.Connect();
        Assert.Equal("", m.RestoreSpeed()); // nothing written yet: nothing sent

        m.MoveTo(200);
        Assert.Equal(3, bench.Sc99v.Tower.Speed);
        Assert.Equal("", m.RestoreSpeed());
        Assert.Equal(1, bench.Sc99v.Tower.Speed);
    }
}
