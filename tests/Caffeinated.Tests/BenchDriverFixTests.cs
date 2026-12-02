using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Two driver defects that the real rack showed on 2026-09-21. The virtual bench reproduces them so
/// that they stay fixed. The first: an identify leaves an error, and the next guarded read fails
/// because of that error. The second: the unit of a power meter is different from the unit that its
/// profile declares, and nothing reports the difference.
/// </summary>
public class BenchDriverFixTests
{
    private static PlaybackRunner Runner(TestWorld world) =>
        new(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20));

    [Fact]
    public async Task An_error_left_behind_by_identify_is_not_blamed_on_the_first_reading()
    {
        var world = new TestWorld();
        // the NRVD: it answers *IDN? correctly, then shows this error at the next read of the error queue.
        // The meter profile has no drain-on-connect, exactly the same as the bench profile.
        world.Bench.InjectError("meter", "-400,\"Query error\"");

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome); // before the fix, the run failed on the first guarded read — with RF keyed
        Assert.Contains(session.Events, e => e.Type == "identify.error" && e.Detail.Contains("-400"));
    }

    [Fact]
    public void Identify_reports_what_it_drained()
    {
        var world = new TestWorld();
        world.Bench.InjectError("meter", "-400,\"Query error\"");
        using var meter = world.NewMeter();
        meter.Connect();

        meter.Identify();

        Assert.Contains("-400", Assert.Single(meter.IdentifyErrors));
        Assert.Equal(world.Bench.ForwardW, meter.ReadChannelW(1), 15); // and the next guarded read has no error
    }

    [Fact]
    public async Task A_meter_whose_unit_contradicts_its_profile_stops_the_run_before_any_RF()
    {
        var world = new TestWorld();
        // the virtual meter answers in watts; the profile (incorrectly) says dBm. On the bench it was
        // the opposite — and a −63.6 "W" noise floor stayed below every forward-power trip.
        world.MeterProfile.Quirks["meterCh1Unit"] = "dBm";

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("refused-by-safety", session.Outcome);
        Assert.Empty(session.Points);
        Assert.DoesNotContain("OUTP ON", world.Bench.GetInstrument("gen").CommandLog);
        var refusal = Assert.Single(session.Events, e => e.Type == "run.refused");
        Assert.Contains("noise floor in watts", refusal.Detail);
        Assert.Contains("meterCh1Unit", refusal.Detail);
    }

    [Theory]
    [InlineData("W", 3.2e-10, true)]      // watts declared, tiny positive floor: consistent
    [InlineData("dBm", -63.6, true)]      // dBm declared, large negative floor: consistent
    [InlineData("W", -63.6, false)]       // the bench failure
    [InlineData("dBm", 3.2e-10, false)]
    [InlineData("V", 4.1e-5, true)]       // an insertion unit that reads volts: this rule makes no decision
    [InlineData("W", 0.5, true)]          // not a floor that this rule can classify: no decision, no false alarm
    public void Unit_check_classifies_a_noise_floor(string declared, double reading, bool accepted)
    {
        var profile = new DeviceProfile
        {
            Name = "METER", Class = DeviceClass.PowerMeter,
            Quirks = { ["settleMs"] = "0", ["meterCh1Unit"] = declared }
        };
        using var meter = new ScpiPowerMeter(profile, new CannedTransport(reading));
        meter.Connect();

        if (accepted) meter.VerifyUnitAtRest(1);
        else Assert.Throws<SafetyException>(() => meter.VerifyUnitAtRest(1));
    }

    /// <summary>Answers every measurement query with one number. The error queue always shows no error.</summary>
    private sealed class CannedTransport : ITransport
    {
        private readonly double _reading;
        private string _last = "";
        public CannedTransport(double reading) => _reading = reading;
        public string Descriptor => "fake://meter";
        public bool IsOpen { get; private set; }
        public void Open() => IsOpen = true;
        public void Close() => IsOpen = false;
        public void Write(string command) => _last = command;
        public string ReadLine(int timeoutMs) => _last.StartsWith("SYST:ERR", StringComparison.OrdinalIgnoreCase)
            ? "0,\"No error\""
            : _reading.ToString("E6", System.Globalization.CultureInfo.InvariantCulture);
        public string Query(string command, int timeoutMs) { Write(command); return ReadLine(timeoutMs); }
        public void Clear() { }
        public void Dispose() => Close();
    }
}
