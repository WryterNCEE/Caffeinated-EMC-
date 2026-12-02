using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The bus recovery ladder (design-plan §8.2): timeout → device clear → one retry →
/// operator-visible bus fault. The tests inject faults at the transport of the virtual bench.
/// Thus the tests prove every rung — and every exit from the ladder — without hardware.
/// </summary>
public class BusRecoveryTests
{
    private static (ScpiPowerMeter Meter, VirtualInstrument Sim, List<(string Type, string Detail)> Events)
        ConnectedMeter(TestWorld world)
    {
        var meter = world.NewMeter();
        var events = new List<(string, string)>();
        meter.BusRecovery += (t, d) => events.Add((t, d));
        meter.Connect();
        return (meter, world.Bench.GetInstrument("meter"), events);
    }

    private static void KeyRf(TestWorld world)
    {
        using var gen = world.NewGenerator();
        gen.Connect();
        gen.SetLevelDbm(world.GenLevelDbm);
        gen.SetRf(true);
    }

    // ── the ladder itself ──────────────────────────────────────────────────────

    [Fact]
    public void A_hung_instrument_is_recovered_by_device_clear_and_one_retry()
    {
        var world = new TestWorld();
        KeyRf(world);
        var (meter, sim, events) = ConnectedMeter(world);
        using var _ = meter;

        sim.Wedged = true; // hung parser: nothing answers until a device clear
        var fwd = meter.ReadChannelW(1);

        Assert.Equal(world.TargetForwardW, fwd, 2);
        Assert.Equal(1, sim.DeviceClears);
        Assert.Contains(events, e => e.Type == "bus.retry");
        Assert.Contains(events, e => e.Type == "bus.recovered"); // recoveries are also evidence
    }

    [Fact]
    public void A_late_reply_is_discarded_by_the_clear_so_answers_stay_aligned()
    {
        var world = new TestWorld();
        KeyRf(world);
        var (meter, sim, _) = ConnectedMeter(world);
        using var __ = meter;

        sim.LateReplies = 1; // MEAS1? answers — after its deadline
        var fwd = meter.ReadChannelW(1);
        Assert.Equal(world.TargetForwardW, fwd, 2);

        // the exchange is still aligned: channel 2 reads reflected, not an old forward reading
        var refl = meter.ReadChannelW(2);
        Assert.Equal(fwd * world.Bench.ReflectedFraction, refl, 4);
    }

    [Fact]
    public void Without_a_clear_a_late_reply_shifts_every_answer_by_one()
    {
        // shows WHY the ladder clears before it retries (transport level, the ladder is not used)
        var sim = new VirtualBench().GetInstrument("gen");
        using var t = new VirtualTransport(sim);
        t.Open();

        sim.LateReplies = 1;
        Assert.Throws<TimeoutException>(() => t.Query("*IDN?", 100));
        Assert.StartsWith("CaffeinatedEMC-VIRTUAL", t.Query("SYST:ERR?", 100)); // the answer to the PREVIOUS question

        t.Clear();
        sim.LateReplies = 1;
        Assert.Throws<TimeoutException>(() => t.Query("*IDN?", 100));
        t.Clear();
        Assert.StartsWith("0,", t.Query("SYST:ERR?", 100)); // cleared: the correct answer
    }

    [Fact]
    public void A_silent_instrument_is_a_bus_fault_after_exactly_one_retry()
    {
        var world = new TestWorld();
        var (meter, sim, events) = ConnectedMeter(world);
        using var _ = meter;

        sim.Unresponsive = true;
        sim.CommandLog.Clear();

        var ex = Assert.Throws<BusFaultException>(() => meter.ReadChannelW(1));
        Assert.Equal("SIM-METER-1", ex.Instrument);
        Assert.Equal("MEAS1?", ex.Command);
        Assert.Contains("device clear + one retry", ex.Message);
        Assert.Equal(1, sim.DeviceClears);
        Assert.Equal(2, sim.CommandLog.Count(c => c == "MEAS1?")); // original + ONE retry — never a loop
        Assert.Single(events, e => e.Type == "bus.retry");
    }

    [Fact]
    public void A_disconnected_instrument_faults_at_the_clear()
    {
        var world = new TestWorld();
        var (meter, sim, _) = ConnectedMeter(world);
        using var __ = meter;

        sim.Disconnected = true;

        var ex = Assert.Throws<BusFaultException>(() => meter.ReadChannelW(1));
        Assert.Contains("device clear also failed", ex.Message);
        Assert.IsType<TransportException>(ex.InnerException);
    }

    [Fact]
    public void A_rejected_command_is_a_dialect_error_and_never_climbs_the_ladder()
    {
        var world = new TestWorld();
        world.MeterProfile.Quirks.Remove("meterCh2Read"); // MEAS2? → -114 on the virtual NRVD
        var (meter, sim, events) = ConnectedMeter(world);
        using var _ = meter;

        Assert.Throws<ScpiException>(() => meter.ReadChannelW(2));
        Assert.Equal(0, sim.DeviceClears);
        Assert.Empty(events);
    }

    [Fact]
    public void Query_timeout_is_a_profile_quirk()
    {
        Assert.Equal(2000, new DeviceProfile().QueryTimeoutMs);
        var slow = new DeviceProfile { Quirks = { ["timeoutMs"] = "8000" } };
        Assert.Equal(8000, slow.QueryTimeoutMs);

        using var meter = new ScpiPowerMeter(slow, new VirtualTransport(new VirtualBench().GetInstrument("meter")));
        Assert.Equal(8000, meter.QueryTimeoutMs);
    }

    [Fact]
    public void Pre_488_2_instruments_are_never_asked_for_an_identity()
    {
        var sim = new VirtualBench().GetInstrument("switch");
        var profile = new DeviceProfile
        {
            Name = "TS-RSP", Model = "TS-RSP",
            Quirks = { ["noIdn"] = "true", ["settleMs"] = "0" }
        };
        // any SCPI driver uses the shared base; the switch sim gives no answer to *IDN?
        using var instrument = new ScpiGenerator(profile, new VirtualTransport(sim));
        instrument.Connect();

        Assert.Contains("no *IDN?", instrument.Identify());
        Assert.DoesNotContain("*IDN?", sim.CommandLog);
        Assert.Equal(0, sim.DeviceClears);
    }

    // ── runners: a bus fault is an outcome, not a crash ────────────────────────

    [Fact]
    public async Task Meter_dying_mid_run_ends_in_bus_fault_with_rf_off_and_nothing_fabricated()
    {
        var world = new TestWorld();
        var meterSim = world.Bench.GetInstrument("meter");
        var plan = world.BuildPlan();
        Assert.True(plan.Points.Count > 3);

        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20), new PlaybackOptions
            {
                Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 2) meterSim.Unresponsive = true; })
            });

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("bus-fault", session.Outcome);
        Assert.Equal(2, session.Points.Count);                    // the measured points are kept
        var fault = Assert.Single(session.Events, e => e.Type == "bus.fault");
        Assert.Contains("MEAS1?", fault.Detail);
        Assert.Contains("not recorded", fault.Detail);            // the program does not guess the point that was in progress
        Assert.Contains(session.Events, e => e.Type == "bus.retry");
        Assert.Contains(session.Events, e => e.Type == "rf.off");
        Assert.DoesNotContain(session.Events, e => e.Type == RfSafety.StateUnknownEvent);
        Assert.False(world.Bench.RfOn);
        Assert.Contains(session.Events, e => e.Type == "run.end");
    }

    [Fact]
    public async Task A_transient_timeout_mid_run_is_recovered_and_the_run_completes()
    {
        var world = new TestWorld();
        var meterSim = world.Bench.GetInstrument("meter");
        var plan = world.BuildPlan();

        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20), new PlaybackOptions
            {
                Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 2) meterSim.Wedged = true; })
            });

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.Equal(plan.Points.Count, session.Points.Count);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
        Assert.Contains(session.Events, e => e.Type == "bus.recovered");
    }

    [Fact]
    public async Task Generator_lost_mid_run_escalates_because_rf_off_cannot_be_confirmed()
    {
        var world = new TestWorld();
        var genSim = world.Bench.GetInstrument("gen");
        var plan = world.BuildPlan();

        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20), new PlaybackOptions
            {
                PollGeneratorErrors = false,
                Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 2) genSim.Disconnected = true; })
            });

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("bus-fault", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "rf.off.failed");
        var unknown = Assert.Single(session.Events, e => e.Type == RfSafety.StateUnknownEvent);
        Assert.Contains("front panel", unknown.Detail);
        Assert.True(world.Bench.RfOn); // honest: the software was NOT able to set RF to off — thus the escalation
    }

    [Fact]
    public async Task Calibration_interrupted_by_the_bus_throws_after_logging_and_rf_off()
    {
        var world = new TestWorld();
        var probeSim = world.Bench.GetInstrument("probe");
        var events = new List<string>();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);

        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(),
            world.Setup, maxDriveDbm: 15, new CalibrationOptions
            {
                EventSink = (t, _) => events.Add(t),
                Progress = new SyncProgress<CalPointProgress>(p => { if (p.Index == 1) probeSim.Disconnected = true; })
            });

        await Assert.ThrowsAsync<BusFaultException>(() =>
            runner.RunAsync(freqs, targetFieldVm: 10.0, calName: "X", probeSerial: "000003"));

        Assert.Contains("bus.fault", events);
        Assert.Contains("rf.off", events);
        Assert.False(world.Bench.RfOn);
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }
}
