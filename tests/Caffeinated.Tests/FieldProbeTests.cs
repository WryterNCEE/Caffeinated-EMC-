using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// A field probe that must be told the frequency and asked if it is ready, and that says
/// NAN when it has no reading — the LUMILOOP LSProbe, first contact 2026-09-21. The rule that
/// the full file defends: an unknown field is never a field of zero, and never a drive level.
/// </summary>
public partial class FieldProbeTests
{
    private static PlaybackRunner Runner(TestWorld world, IFieldProbe probe) =>
        new(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
            new PlaybackOptions { FieldProbe = probe });

    /// <summary>A scripted probe. It records when it was told a frequency and if RF was on at that moment.</summary>
    private sealed class ScriptedProbe : IFieldProbe
    {
        private readonly Func<double> _read;
        private readonly Func<bool> _rfOn;
        public bool Ready { get; set; } = true;
        public List<(double Hz, bool RfOn)> FrequenciesTold { get; } = new();

        public ScriptedProbe(Func<double> read, Func<bool> rfOn) { _read = read; _rfOn = rfOn; }
        public void Connect() { }
        public double ReadVm() => _read();
        public void SetFrequencyHz(double hz) => FrequenciesTold.Add((hz, _rfOn()));
        public bool IsReady => Ready;
        public void Dispose() { }
    }

    [Fact]
    public async Task A_witness_probe_records_the_field_each_cal_level_actually_made()
    {
        var world = new TestWorld(); // cal and bench agree: 10 V/m
        using var probe = world.NewProbe();

        var session = await Runner(world, probe).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(10.0, p.FieldVm!.Value, 2));
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict)); // a witness never changes a verdict
        Assert.Contains(session.Events, e => e.Type == "probe.witness");
    }

    [Fact]
    public async Task The_probe_is_told_each_frequency_before_RF_comes_up_at_it()
    {
        var world = new TestWorld();
        var probe = new ScriptedProbe(() => 9.9, () => world.Bench.RfOn);

        var session = await Runner(world, probe).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal(session.Points.Select(p => p.FrequencyHz), probe.FrequenciesTold.Select(t => t.Hz));
        // RF from the previous point can still be on when the next frequency is announced (the
        // sweep does not key off between points) — but the FIRST announcement comes before any RF
        Assert.False(probe.FrequenciesTold[0].RfOn);
    }

    [Fact]
    public async Task No_reading_is_recorded_as_no_reading_never_as_zero()
    {
        var world = new TestWorld();
        var probe = new ScriptedProbe(() => double.NaN, () => world.Bench.RfOn);

        var session = await Runner(world, probe).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Null(p.FieldVm));
        Assert.Single(session.Events, e => e.Type == "probe.noreading"); // said one time, not for each point
        Assert.DoesNotContain(",0.000\n", Caffeinated.Data.SessionExport.PointsCsv(session).Replace("\r", ""));
    }

    [Fact]
    public async Task A_witness_that_is_not_ready_stops_the_run_before_any_RF()
    {
        var world = new TestWorld();
        var probe = new ScriptedProbe(() => double.NaN, () => world.Bench.RfOn) { Ready = false };

        var session = await Runner(world, probe).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("refused-by-safety", session.Outcome);
        Assert.DoesNotContain("OUTP ON", world.Bench.GetInstrument("gen").CommandLog);
        Assert.Contains(session.Events, e => e.Type == "run.refused" && e.Detail.Contains("not ready"));
    }

    [Fact]
    public void A_leveling_loop_fed_NaN_stops_instead_of_commanding_a_NaN_level()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        var loop = new LevelingLoop(gen, () => double.NaN, LeveledKind.FieldStrength, maxDriveDbm: 10);

        var result = loop.Run(target: 10.0, startLevelDbm: -30);

        Assert.False(result.Converged);
        Assert.Equal(1, result.Iterations);                       // the first dead reading stops it
        Assert.Equal(-30, result.FinalLevelDbm);                  // and the level never moved
        Assert.DoesNotContain(world.Bench.GetInstrument("gen").CommandLog, c => c.Contains("NaN"));
    }

    [Fact]
    public void A_generator_refuses_a_level_that_is_not_a_number()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();

        Assert.Throws<SafetyException>(() => gen.SetLevelDbm(double.NaN)); // no ceiling comparison can catch NaN
        Assert.Throws<SafetyException>(() => gen.SetLevelDbm(double.PositiveInfinity));
    }

    [Fact]
    public void LSProbe_is_a_profile_not_code()
    {
        var wire = new ProbeWire();
        var profile = new DeviceProfile
        {
            Name = "LSProbe", Class = DeviceClass.FieldProbe,
            Quirks =
            {
                ["settleMs"] = "0",
                ["fieldReadCommand"] = ":MEAS:MAG?",
                ["fieldFrequencyCommand"] = ":SYST:FREQ {hz}",
                ["fieldReadyQuery"] = ":MEAS:RDY?"
            }
        };
        using var probe = new ScpiFieldProbe(profile, wire);
        probe.Connect();

        wire.Ready = "0";
        Assert.False(probe.IsReady);
        wire.Ready = "1";
        Assert.True(probe.IsReady);

        probe.SetFrequencyHz(99_577_268.8);
        Assert.Contains(":SYST:FREQ 99577269", wire.Sent);

        wire.Field = "0.34447";
        Assert.Equal(0.34447, probe.ReadVm(), 6);
        wire.Field = "NAN";                                         // laser off: seen live
        Assert.True(double.IsNaN(probe.ReadVm()));

        wire.NextError = "-222,\"Data out of range\"";
        Assert.Throws<ScpiException>(() => probe.SetFrequencyHz(9e9)); // a rejected frequency must not pass without a message
    }

    /// <summary>The part of the LUMILOOP TCP server that a probe driver touches.</summary>
    private sealed class ProbeWire : ITransport
    {
        private string _last = "";
        public List<string> Sent { get; } = new();
        public string Ready { get; set; } = "1";
        public string Field { get; set; } = "0.0";
        public string? NextError { get; set; }

        public string Descriptor => "fake://lsprobe";
        public bool IsOpen { get; private set; }
        public void Open() => IsOpen = true;
        public void Close() => IsOpen = false;
        public void Write(string command) { _last = command; Sent.Add(command); }
        public string ReadLine(int timeoutMs)
        {
            if (_last.StartsWith("SYST:ERR", StringComparison.OrdinalIgnoreCase))
            {
                var e = NextError ?? "0,\"No error\"";
                NextError = null;
                return e;
            }
            return _last switch { ":MEAS:RDY?" => Ready, ":MEAS:MAG?" => Field, _ => "" };
        }
        public string Query(string command, int timeoutMs) { Write(command); return ReadLine(timeoutMs); }
        public void Clear() { }
        public void Dispose() => Close();
    }
}
