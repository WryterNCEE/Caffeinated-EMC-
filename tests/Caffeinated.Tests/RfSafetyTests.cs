using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Milestone 1 of the 1.0 roadmap: RF cannot stay on after a fault. Every assertion examines
/// what the (virtual) generator really received — the command log — and not what the
/// runner believes it did.
/// </summary>
public class RfSafetyTests
{
    /// <summary>A real meter that multiplies its forward reading number <c>n</c> — an amplifier that jumps in the middle of a point.</summary>
    private sealed class InflatingMeter : IPowerMeter
    {
        private readonly IPowerMeter _inner;
        private readonly int _inflateRead;
        private readonly double _factor;
        private int _forwardReads;
        public InflatingMeter(IPowerMeter inner, int inflateRead, double factor) { _inner = inner; _inflateRead = inflateRead; _factor = factor; }
        public void Connect() => _inner.Connect();
        public string Identify() => _inner.Identify();
        public void VerifyUnitAtRest(int channel) => _inner.VerifyUnitAtRest(channel);
        public double ReadChannelW(int channel)
        {
            var w = _inner.ReadChannelW(channel);
            return channel == 1 && ++_forwardReads == _inflateRead ? w * _factor : w;
        }
        public void Dispose() => _inner.Dispose();
    }

    /// <summary>A meter that fails with something that no runner catches specifically.</summary>
    private sealed class BreakingMeter : IPowerMeter
    {
        private readonly IPowerMeter _inner;
        private readonly int _breakAt;
        private int _forwardReads;
        public BreakingMeter(IPowerMeter inner, int breakAt) { _inner = inner; _breakAt = breakAt; }
        public void Connect() => _inner.Connect();
        public string Identify() => _inner.Identify();
        public void VerifyUnitAtRest(int channel) => _inner.VerifyUnitAtRest(channel);
        public double ReadChannelW(int channel) =>
            channel == 1 && ++_forwardReads == _breakAt ? throw new InvalidOperationException("sensor unplugged") : _inner.ReadChannelW(channel);
        public void Dispose() => _inner.Dispose();
    }

    /// <summary>A meter that does not look at the path: it reads the RF-off floor for everything that the generator does.</summary>
    private sealed class BlindMeter : IPowerMeter
    {
        private readonly IPowerMeter _inner;
        public BlindMeter(IPowerMeter inner) => _inner = inner;
        public void Connect() => _inner.Connect();
        public string Identify() => _inner.Identify();
        public void VerifyUnitAtRest(int channel) => _inner.VerifyUnitAtRest(channel);
        public double ReadChannelW(int channel) => 1e-9;
        public void Dispose() => _inner.Dispose();
    }

    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }

    /// <summary>An EUT that fails at more than 8 V/m (the channel of the threshold-search tests).</summary>
    private sealed class FieldTripChannel : IMonitorChannel
    {
        private readonly VirtualBench _bench;
        public FieldTripChannel(VirtualBench bench) => _bench = bench;
        public string Name => "eut";
        public MonitorPolicy Policy => MonitorPolicy.FailPoint;
        public void Start() { }
        public ChannelSample Sample() => _bench.FieldVm > 8.0
            ? new ChannelSample(EutVerdict.Fail, "upset") : new ChannelSample(EutVerdict.Ok, "fine");
        public void Dispose() { }
    }

    private static List<string> GenLog(TestWorld world) => world.Bench.GetInstrument("gen").CommandLog;

    private static double PowOf(string command) => double.Parse(command[4..], CultureInfo.InvariantCulture);

    // ── the trip is the cut ──────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_trip_at_the_end_of_a_dwell_switches_RF_off_at_the_trip()
    {
        var world = new TestWorld(); // 80 % AM: the limits use the dwell-end reading
        // the second forward read is the dwell-end read of the first point: 10 × 123 W is more than the 500 W rating
        var meter = new InflatingMeter(world.NewMeter(), inflateRead: 2, factor: 10);
        var session = await new PlaybackRunner(world.NewGenerator(), meter, world.Setup, new Watchdog(20, maxForwardW: 500))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        var log = GenLog(world);
        // immediately after the modulation came on for the dwell, the next command that the generator
        // gets is RF OFF. The error-queue poll, the journal and the next loop pass do not come first.
        Assert.Equal("OUTP OFF", log[log.IndexOf("AM:STAT ON") + 1]);
        Assert.Contains(session.Events, e => e.Type == "rf.off" && e.Detail.Contains("watchdog trip"));
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_trip_during_the_threshold_search_never_raises_the_level_again()
    {
        var world = new TestWorld();
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 10.0;
        // forward reads: 1 = CW check, 2 = dwell end, 3 = the first step of the search → trips the rating
        var meter = new InflatingMeter(world.NewMeter(), inflateRead: 3, factor: 10);
        var runner = new PlaybackRunner(world.NewGenerator(), meter, world.Setup, new Watchdog(20, maxForwardW: 500),
            new PlaybackOptions { Monitors = new IMonitorChannel[] { new FieldTripChannel(world.Bench) } });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("halted-by-watchdog", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "threshold.aborted");
        var log = GenLog(world);
        var lastOn = log.LastIndexOf("OUTP ON");
        var cut = log.IndexOf("OUTP OFF", lastOn);
        // after the cut the only level that the generator gets is the park at -60 dBm — the old
        // code restored the dwell level here, with RF still on
        Assert.All(log.Skip(cut).Where(c => c.StartsWith("POW ")), c => Assert.True(PowOf(c) <= RfSafety.ParkLevelDbm + 1e-9, c));
        Assert.False(world.Bench.RfOn);
    }

    // ── the exit path proves it ──────────────────────────────────────────────────────────────

    [Fact]
    public async Task Every_run_ends_with_RF_off_read_back_from_the_generator()
    {
        var world = new TestWorld();
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "rf.off.verified");
        Assert.Contains("OUTP?", GenLog(world));
    }

    [Fact]
    public void A_generator_that_swallowed_RF_OFF_is_caught_by_the_read_back_and_switched_off()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        gen.SetRf(true);
        world.Bench.GetInstrument("gen").Wedged = true; // accepts bytes, parses nothing
        var events = new List<(string Type, string Detail)>();
        gen.BusRecovery += (t, d) => events.Add((t, d));

        RfSafety.OffOrEscalate(gen, (t, d) => events.Add((t, d)), "test");

        // the first RF OFF was written and the generator ignored it; the read-back timed out, the device
        // clear of the ladder released the parser, OUTP? said 1, the second RF OFF had effect, OUTP? said 0
        Assert.False(world.Bench.RfOn);
        Assert.Contains(events, e => e.Type == "bus.retry");
        Assert.Contains(events, e => e.Type == "rf.off.verified");
        Assert.DoesNotContain(events, e => e.Type == RfSafety.StateUnknownEvent);
        Assert.Equal(RfSafety.ParkLevelDbm, world.Bench.LevelDbm);
    }

    [Fact]
    public void A_generator_that_never_answers_is_reported_as_unknown_state()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        world.Bench.GetInstrument("gen").Unresponsive = true; // takes bytes, never answers, a clear does not help
        var events = new List<(string Type, string Detail)>();

        RfSafety.OffOrEscalate(gen, (t, d) => events.Add((t, d)), "test");

        Assert.Contains(events, e => e.Type == "rf.off.unverified");
        Assert.Contains(events, e => e.Type == RfSafety.StateUnknownEvent && e.Detail.Contains("front panel"));
    }

    // ── RF KILL and cancellation ─────────────────────────────────────────────────────────────

    [Fact]
    public void RF_KILL_latches_the_connection()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        gen.SetRf(true);

        gen.EmergencyRfOff();

        Assert.False(world.Bench.RfOn);
        Assert.Throws<SafetyException>(() => gen.SetRf(true));
        Assert.False(world.Bench.RfOn);
        gen.SetRf(false); // to set RF to off is always permitted
    }

    [Fact]
    public async Task RF_KILL_mid_run_cuts_RF_ahead_of_the_run_and_nothing_keys_it_again()
    {
        var world = new TestWorld();
        var gen = world.NewGenerator();
        using var cts = new CancellationTokenSource();
        var runner = new PlaybackRunner(gen, world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            // the operator presses RF KILL when the first point completes
            Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 1) { gen.EmergencyRfOff(); cts.Cancel(); } })
        });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" }, cts.Token);

        Assert.Equal("cancelled", session.Outcome);
        Assert.Single(session.Points);
        var log = GenLog(world);
        Assert.Equal(1, log.Count(c => c == "OUTP ON"));
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task RF_KILL_alone_still_stops_the_run_at_its_next_RF_ON()
    {
        var world = new TestWorld();
        var gen = world.NewGenerator();
        var runner = new PlaybackRunner(gen, world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            Progress = new SyncProgress<PlaybackProgress>(p => { if (p.Index == 1) gen.EmergencyRfOff(); })
        });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("refused-by-safety", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "run.refused" && e.Detail.Contains("RF KILL"));
        Assert.Equal(1, GenLog(world).Count(c => c == "OUTP ON"));
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_stop_while_the_operator_prompt_is_up_is_honoured_before_RF()
    {
        var world = new TestWorld();
        using var cts = new CancellationTokenSource();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            OperatorPrompt = _ => { cts.Cancel(); return Task.CompletedTask; } // Cancel on the prompt dialog
        });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" }, cts.Token);

        Assert.Equal("cancelled", session.Outcome);
        Assert.DoesNotContain("OUTP ON", GenLog(world));
        Assert.Empty(session.Points);
    }

    // ── the generator's signal state ─────────────────────────────────────────────────────────

    [Fact]
    public async Task A_pulse_left_on_by_another_program_is_cleared_and_read_back_before_RF()
    {
        var world = new TestWorld(); // the virtual SML has its pulse option; the profile declares it
        var gen = world.Bench.GetInstrument("gen");
        gen.Handle("PULM:STAT ON");  // the last pulse test of EMC32, a front-panel user, a killed process
        gen.Handle("AM:SOUR EXT");   // and AM that stayed on the external input
        gen.CommandLog.Clear();

        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        var log = gen.CommandLog;
        var firstOn = log.IndexOf("OUTP ON");
        Assert.True(log.IndexOf("PULM:STAT OFF") is >= 0 and var off && off < firstOn, "pulse cleared before RF");
        Assert.True(log.IndexOf("PULM:STAT?") < firstOn, "and read back");
        Assert.True(log.IndexOf("AM:SOUR INT") < firstOn, "AM source set to internal before RF");
        Assert.False(world.Bench.PulseOn);
        Assert.Equal("INT", world.Bench.AmSource);
    }

    [Fact]
    public async Task A_calibration_is_CW_even_when_the_generator_was_left_pulsing()
    {
        var world = new TestWorld();
        var gen = world.Bench.GetInstrument("gen");
        gen.Handle("PULM:STAT ON");
        gen.CommandLog.Clear();

        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15,
            watchdog: new Watchdog(20, maxForwardW: 500));
        var result = await runner.RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), 10.0, "X", "000003");

        Assert.True(result.Complete, string.Join("; ", result.Issues));
        var log = gen.CommandLog;
        Assert.True(log.IndexOf("PULM:STAT OFF") < log.IndexOf("OUTP ON"));
        Assert.False(world.Bench.PulseOn);
    }

    // ── refusals the plan now makes ──────────────────────────────────────────────────────────

    [Theory]
    [InlineData(0.0)]
    [InlineData(-3.0)]
    [InlineData(double.NaN)]
    public void A_template_level_that_is_not_a_positive_number_is_refused(double target)
    {
        var world = new TestWorld();
        world.Template.TargetValue = target; // before, this played the cal back at its own full 10 V/m
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("not a positive number"));
        Assert.Empty(plan.Points);
    }

    [Fact]
    public void A_cal_point_with_no_forward_power_is_refused()
    {
        var world = new TestWorld();
        var p = world.Cal.Points[2];
        world.Cal.Points[2] = p with { ForwardPowerW = 0 };
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("no usable forward power"));
    }

    [Fact]
    public void A_zero_dwell_no_positions_or_a_NaN_step_is_refused()
    {
        var world = new TestWorld();
        world.Template.DwellSeconds = 0;
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("dwell"));

        world = new TestWorld();
        world.Template.Positions.Clear();
        var noPositions = world.BuildPlan();
        Assert.False(noPositions.IsRunnable);
        Assert.Contains(noPositions.Issues, i => i.Message.Contains("no positions"));

        world = new TestWorld();
        world.Template.Segments[0].StepPercent = double.NaN;
        Assert.False(world.BuildPlan().IsRunnable);
        Assert.Throws<ArgumentException>(() => FrequencyList.LogSteps("x", 80e6, 100e6, double.NaN));
    }

    [Fact]
    public void A_profile_marked_virtual_with_a_real_address_is_held_to_the_physical_rules()
    {
        Assert.True(DeviceProfile.IsHardwareTransport("visa://GPIB0::28::INSTR"));
        Assert.True(DeviceProfile.IsHardwareTransport("tcp://127.0.0.1:10000"));
        Assert.False(DeviceProfile.IsHardwareTransport("virtual://gen"));
        Assert.False(DeviceProfile.IsHardwareTransport(""));

        var world = new TestWorld();
        Assert.False(world.GenProfile.TouchesHardware);
        world.GenProfile.TransportUri = "visa://GPIB0::28::INSTR"; // Mode still says Virtual
        Assert.True(world.GenProfile.TouchesHardware);

        var plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("marked Virtual but its transport"));
        // and the physical-only checks now apply to it
        Assert.Contains(plan.Issues, i => i.Message.Contains("uncertainty budget"));
    }

    // ── a run always ends as a record ────────────────────────────────────────────────────────

    [Fact]
    public async Task An_unexpected_failure_mid_run_still_ends_as_a_record_with_a_reason_and_RF_off()
    {
        var world = new TestWorld();
        var meter = new BreakingMeter(world.NewMeter(), breakAt: 3); // the CW check of the second point
        var session = await new PlaybackRunner(world.NewGenerator(), meter, world.Setup, new Watchdog(20))
            .RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("error", session.Outcome);
        Assert.Contains(session.Events, e => e.Type == "run.error" && e.Detail.Contains("InvalidOperationException") && e.Detail.Contains("MHz"));
        Assert.Single(session.Points); // the session keeps the first point
        Assert.Contains(session.Events, e => e.Type == "rf.off.verified");
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_band_without_its_setup_context_is_refused_before_RF()
    {
        var world = new TestWorld();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
            new PlaybackOptions { SetupContexts = new Dictionary<string, SetupContext>() });

        var session = await runner.RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("refused-by-safety", session.Outcome);
        Assert.DoesNotContain("OUTP ON", GenLog(world));
    }

    // ── calibration ──────────────────────────────────────────────────────────────────────────

    [Fact]
    public async Task A_calibration_whose_meter_does_not_see_the_path_records_nothing()
    {
        var world = new TestWorld();
        var runner = new CalibrationRunner(world.NewGenerator(), new BlindMeter(world.NewMeter()), world.NewProbe(), world.Setup,
            maxDriveDbm: 15, watchdog: new Watchdog(20, maxForwardW: 500));
        var result = await runner.RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), 10.0, "X", "000003");

        // the probe levelled the field, but "forward power" was the noise floor: that is not a cal point
        Assert.True(result.Halted);
        Assert.Contains("not looking at this path", result.HaltReason);
        Assert.Empty(result.Table.Points);
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task The_saturation_check_never_pushes_an_amplifier_past_the_level_setting_power()
    {
        // 10 V/m = 123 W into a 150 W amplifier: the old check stepped UP 5.1 dB (400 W) and a cap was necessary;
        // the check as IEC 61000-4-3 writes it steps DOWN, so the check never comes near the rating
        var world = new TestWorld();
        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup,
            maxDriveDbm: 15, watchdog: new Watchdog(20, maxForwardW: 150));
        var result = await runner.RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), 10.0, "X", "000003");

        Assert.True(result.Complete, string.Join("; ", result.Issues));
        Assert.False(result.Halted);
        Assert.Empty(result.SaturationFailures);
        Assert.All(result.Table.Points, p => Assert.InRange(p.SaturationDropDb!.Value, 5.0, 5.2));
    }

    // ── drivers ──────────────────────────────────────────────────────────────────────────────

    [Fact]
    public void A_frequency_that_is_not_a_number_never_reaches_the_wire()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        Assert.Throws<SafetyException>(() => gen.SetFrequencyHz(double.NaN));
        Assert.Throws<SafetyException>(() => gen.SetFrequencyHz(-1));
        Assert.DoesNotContain(GenLog(world), c => c.StartsWith("FREQ NaN") || c.StartsWith("FREQ -"));
    }

    [Fact]
    public void A_late_reply_to_an_error_poll_is_cleared_away_instead_of_answering_the_next_query()
    {
        var world = new TestWorld();
        using var meter = world.NewMeter();
        meter.Connect();
        var sim = world.Bench.GetInstrument("meter");
        sim.LateReplies = 1;

        meter.DrainErrors();                // SYST:ERR? misses its deadline; its reply would arrive later
        var w = meter.ReadChannelW(1);      // without the clear, this read got "0,No error" as its answer

        Assert.Equal(1, sim.DeviceClears);
        Assert.Equal(VirtualBench.NoiseW, w, 15);
    }

    [Fact]
    public void A_probe_is_told_its_frequency_again_after_a_device_clear()
    {
        var world = new TestWorld();
        world.ProbeProfile.Quirks["fieldFrequencyCommand"] = ":SYST:FREQ {hz}";
        using var probe = world.NewProbe();
        var events = new List<(string, string)>();
        probe.BusRecovery += (t, d) => events.Add((t, d));
        probe.Connect();
        probe.SetFrequencyHz(100e6);
        var sim = world.Bench.GetInstrument("probe");
        sim.LateReplies = 1; // the next read misses its deadline: the ladder clears and tries again

        probe.ReadVm();

        Assert.Equal(2, sim.CommandLog.Count(c => c == ":SYST:FREQ 100000000"));
        Assert.Contains(events, e => e.Item2.Contains("frequency re-sent"));
    }

    [Fact]
    public void A_relay_map_with_a_bit_outside_a_byte_is_refused_before_anything_is_sent()
    {
        var map = new SwitchUnitMap
        {
            CommandTemplate = "WD{data}{reg}10",
            Relays = { new SwitchRelay { Name = "K9", Register = "95", Bit = 8 } }
        };
        var profile = new DeviceProfile { Name = "panel", Class = DeviceClass.SwitchUnit, TransportUri = "fake://", SwitchMap = map };
        Assert.Throws<InvalidOperationException>(() => new RegisterSwitchUnit(profile, new VirtualTransport(new VirtualBench().GetInstrument("tsrsp"))));
        Assert.Throws<InvalidOperationException>(() => map.Format("95", 0x100));
        Assert.Throws<InvalidOperationException>(() => map.Format("9", 0x01));
        Assert.Equal("WD0195" + "10", map.Format("95", 0x01));
    }
}
