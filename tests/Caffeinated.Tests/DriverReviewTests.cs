using System.Net.Sockets;
using System.Text.RegularExpressions;
using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The instrument layer, from the 2026-10-05 review. An error queue that does not answer is not an
/// empty queue. A late error-queue entry is not a reading. RF KILL holds against a write that is
/// already in progress. An EUT monitor that cannot run says so at every point and does not drop out.
/// </summary>
public class DriverReviewTests
{
    /// <summary>A transport that answers from a script: the script gives what each command returns, throws or triggers.</summary>
    private sealed class Scripted(Func<string, string?> answer) : ITransport
    {
        public List<string> Sent { get; } = new();
        public int Clears { get; private set; }
        public Action? OnClear { get; set; }
        public Func<string, bool>? FailWrite { get; set; }
        private readonly Queue<string> _replies = new();

        public string Descriptor => "scripted://test";
        public bool IsOpen { get; private set; }
        public void Open() => IsOpen = true;
        public void Close() => IsOpen = false;
        public void Dispose() => Close();

        public void Write(string command)
        {
            if (FailWrite?.Invoke(command) == true) throw new TimeoutException($"{command}: write timed out");
            Sent.Add(command);
            if (answer(command) is { } reply) _replies.Enqueue(reply);
        }

        public string ReadLine(int timeoutMs) =>
            _replies.Count > 0 ? _replies.Dequeue() : throw new TimeoutException("no reply");

        public string Query(string command, int timeoutMs)
        {
            Write(command);
            return ReadLine(timeoutMs);
        }

        public void Clear()
        {
            Clears++;
            _replies.Clear();
            OnClear?.Invoke();
        }
    }

    private static DeviceProfile Profile(DeviceClass kind) => new()
    {
        Id = "p", Name = "DUT", Class = kind, Mode = DeviceMode.Virtual, TransportUri = "virtual://x",
        Quirks = { ["timeoutMs"] = "50", ["settleMs"] = "0" }
    };

    // ── the error queue ──

    [Fact]
    public void A_reading_whose_error_check_never_answered_is_a_bus_fault_not_a_reading()
    {
        // the meter answers its measurement; its error queue stays silent, before and after a device clear
        var transport = new Scripted(cmd => cmd == "SYST:ERR?" ? null : "1.25E-3");
        using var meter = new ScpiPowerMeter(Profile(DeviceClass.PowerMeter), transport);
        meter.Connect();

        var fault = Assert.Throws<BusFaultException>(() => meter.ReadChannelW(1));
        Assert.Contains("SYST:ERR?", fault.Message);
        Assert.Equal(1, transport.Clears);                         // the ladder: one clear, one retry, then the fault
    }

    [Fact]
    public void An_error_queue_that_answers_after_a_clear_still_guards_the_reading()
    {
        var silentOnce = true;
        var transport = new Scripted(cmd =>
        {
            if (cmd != "SYST:ERR?") return "1.25E-3";
            if (silentOnce) { silentOnce = false; return null; }
            return "0,\"No error\"";
        });
        using var meter = new ScpiPowerMeter(Profile(DeviceClass.PowerMeter), transport);
        meter.Connect();
        var events = new List<string>();
        meter.BusRecovery += (type, _) => events.Add(type);

        Assert.Equal(1.25e-3, meter.ReadChannelW(1), 9);
        Assert.Contains("bus.retry", events);                      // and the record gets the information that it was necessary to ask twice
        Assert.Contains("bus.recovered", events);
    }

    [Fact]
    public void A_late_error_queue_entry_is_never_read_as_the_measurement_zero()
    {
        // the reply that missed its deadline arrives as the answer to the measurement query
        var transport = new Scripted(cmd => "0,\"No error\"");
        using var meter = new ScpiPowerMeter(Profile(DeviceClass.PowerMeter), transport);
        meter.Connect();

        var ex = Assert.Throws<ScpiException>(() => meter.ReadChannelW(1));
        Assert.Contains("error-queue entry, not a reading", ex.Message);
    }

    [Fact]
    public void A_generator_that_stopped_answering_fails_the_per_point_poll_instead_of_passing_it()
    {
        var transport = new Scripted(_ => null);                   // accepts every byte, answers nothing
        using var gen = new ScpiGenerator(Profile(DeviceClass.Generator), transport);
        gen.Connect();

        Assert.Empty(gen.DrainErrors());                           // the removal of stale entries: silence is "nothing there"
        Assert.Throws<BusFaultException>(() => gen.PollErrors());  // the check: silence is a generator that does not listen
    }

    [Fact]
    public void An_error_the_instrument_queued_is_not_read_away_by_the_checks_own_recovery()
    {
        // the meter rejects the read and leaves a stale value (the NRVD does this); its error queue misses its
        // deadline once, and after the device clear it holds the -114 that the read left there
        var asked = 0;
        var transport = new Scripted(cmd =>
        {
            if (cmd != "SYST:ERR?") return "1.25E-3";
            asked++;
            return asked == 1 ? null : asked == 2 ? "-114,\"Header suffix out of range\"" : "0,\"No error\"";
        });
        using var meter = new ScpiPowerMeter(Profile(DeviceClass.PowerMeter), transport);
        meter.Connect();

        // the entry belongs to THIS read: it is the verdict of this read, not a stale entry to clear before "No error"
        var rejected = Assert.Throws<ScpiException>(() => meter.ReadChannelW(1));
        Assert.Contains("-114", rejected.Message);
    }

    [Fact]
    public void An_error_check_that_had_to_be_recovered_vouches_for_nothing_and_the_reading_is_taken_again()
    {
        // a read of the error queue empties it: the -114 that this read left went out in the reply that came
        // too late and was cleared, and the second query says "No error"
        (Scripted Transport, Func<int> Reads) Meter(Func<int, string?> errorQueue)
        {
            var asked = 0;
            var reads = 0;
            var t = new Scripted(cmd =>
            {
                if (cmd != "SYST:ERR?") { reads++; return "1.25E-3"; }
                return errorQueue(++asked);
            });
            return (t, () => reads);
        }

        // taken again, the read is rejected again, and this time the queue says so
        var (rejecting, _) = Meter(n => n == 1 ? null : n == 2 ? "0,\"No error\"" : n == 3 ? "-114,\"Header suffix out of range\"" : "0,\"No error\"");
        using (var meter = new ScpiPowerMeter(Profile(DeviceClass.PowerMeter), rejecting))
        {
            meter.Connect();
            Assert.Contains("-114", Assert.Throws<ScpiException>(() => meter.ReadChannelW(1)).Message);
        }

        // a healthy meter whose queue was only slow once: the second reading is the reading returned
        var (slowOnce, reads) = Meter(n => n == 1 ? null : "0,\"No error\"");
        using (var meter = new ScpiPowerMeter(Profile(DeviceClass.PowerMeter), slowOnce))
        {
            meter.Connect();
            Assert.Equal(1.25e-3, meter.ReadChannelW(1), 9);
            Assert.Equal(2, reads());
        }
    }

    [Fact]
    public void A_line_ended_by_a_carriage_return_alone_is_a_line_and_one_left_unfinished_is_not_lost()
    {
        var assembler = new LineAssembler();
        Assert.Equal(new[] { "FAULT: brownout" }, assembler.Feed("FAULT: brownout\r"));    // CR only: common in firmware
        Assert.Equal(new[] { "OK 1" }, assembler.Feed("OK 1\r\n"));                          // CR LF is one line end, not a line and an empty line
        Assert.Equal(new[] { "a", "b" }, assembler.Feed("a\rb\n"));

        Assert.Empty(assembler.Feed("READY>"));                                              // a prompt with no line end at all
        Assert.Equal("READY>", assembler.Flush());                                           // supplied after the port became quiet
        Assert.Null(assembler.Flush());

        var cfg = new MonitorChannelConfig { Type = MonitorChannelType.Serial, Target = "COM9", ErrorPattern = "FAULT" };
        Assert.Equal(EutVerdict.Fail, SerialChannel.EvaluatePassive(cfg, new LineAssembler().Feed("FAULT: brownout\r"), 0).Verdict);
    }

    // ── RF KILL ──

    [Fact]
    public void RF_KILL_holds_against_an_RF_ON_the_bus_ladder_was_about_to_retry()
    {
        ScpiGenerator? gen = null;
        var failedOnce = false;
        var transport = new Scripted(_ => null)
        {
            // the RF ON of the run fails on the bus once...
            FailWrite = cmd => cmd == "OUTP ON" && !failedOnce && (failedOnce = true),
        };
        // ...and RF KILL comes while the ladder clears, before the retry
        transport.OnClear = () => gen!.EmergencyRfOff();
        gen = new ScpiGenerator(Profile(DeviceClass.Generator), transport);
        gen.Connect();

        Assert.Throws<SafetyException>(() => gen.SetRf(true));

        Assert.Contains("OUTP OFF", transport.Sent);
        Assert.DoesNotContain("OUTP ON", transport.Sent);          // the retry looked at the latch and sent nothing
        Assert.Throws<SafetyException>(() => gen.SetRf(true));     // and the connection stays latched
        gen.Dispose();
    }

    // ── EUT monitors ──

    [Fact]
    public void A_serial_line_that_arrives_in_pieces_is_judged_as_one_line()
    {
        var assembler = new LineAssembler();
        Assert.Empty(assembler.Feed("FAU"));
        Assert.Equal(new[] { "FAULT: brownout" }, assembler.Feed("LT: brownout\r\nO"));
        Assert.Equal(new[] { "OK 123" }, assembler.Feed("K 123\r\n"));
        Assert.Equal(new[] { "a", "b" }, assembler.Feed("a\nb\n\n"));

        // the judgement sees full lines: it finds the fault, and the heartbeat is not broken in two
        var cfg = new MonitorChannelConfig { Type = MonitorChannelType.Serial, Target = "COM9", ErrorPattern = "FAULT", ExpectPattern = "^OK" };
        var pieces = new LineAssembler();
        var lines = new[] { "FAU", "LT: brownout\r\n" }.SelectMany(pieces.Feed).ToList();
        Assert.Equal(EutVerdict.Fail, SerialChannel.EvaluatePassive(cfg, lines, 0).Verdict);

        // a poll starts clean: half a line that stayed from before is not the start of the reply
        assembler.Feed("stale half");
        assembler.Reset();
        Assert.Equal(new[] { "OK" }, assembler.Feed("OK\n"));
    }

    [Fact]
    public void A_pattern_that_is_not_a_regular_expression_is_refused_before_RF()
    {
        Assert.Null(MonitorPatterns.Problem(""));
        Assert.Null(MonitorPatterns.Problem("ERR|FAULT|reboot"));
        Assert.NotNull(MonitorPatterns.Problem("FAULT("));

        var world = new TestWorld();
        world.Template.MonitorChannels.Add(new MonitorChannelConfig { Name = "console", Type = MonitorChannelType.Serial, Target = "COM9", ErrorPattern = "FAULT(" });
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("EUT monitor 'console'") &&
                                          i.Message.Contains("not a valid regular expression"));
    }

    [Fact]
    public void A_pattern_that_runs_away_on_a_line_times_out_instead_of_hanging_the_run()
    {
        Assert.Throws<RegexMatchTimeoutException>(() => MonitorPatterns.IsMatch(new string('a', 40) + "!", "^(a+)+$"));
        Assert.True(MonitorPatterns.IsMatch("FAULT: brownout", "ERR|FAULT"));
    }

    [Fact]
    public void A_refusing_EUT_fails_and_a_network_problem_on_this_side_is_inconclusive()
    {
        Assert.Equal(EutVerdict.Fail, TcpChannel.VerdictFor(new SocketException((int)SocketError.ConnectionRefused)));
        Assert.Equal(EutVerdict.Fail, TcpChannel.VerdictFor(new SocketException((int)SocketError.TimedOut)));
        Assert.Equal(EutVerdict.Inconclusive, TcpChannel.VerdictFor(new SocketException((int)SocketError.HostNotFound)));
        Assert.Equal(EutVerdict.Inconclusive, TcpChannel.VerdictFor(new SocketException((int)SocketError.NetworkDown)));
        Assert.Equal(EutVerdict.Inconclusive, TcpChannel.VerdictFor(new InvalidOperationException("anything else")));
    }

    private sealed class WillNotStart : IMonitorChannel
    {
        public string Name => "console";
        public MonitorPolicy Policy => MonitorPolicy.FailPoint;
        public void Start() => throw new UnauthorizedAccessException("Access to the port 'COM9' is denied.");
        public ChannelSample Sample() => throw new InvalidOperationException("never started");
        public void Dispose() { }
    }

    [Fact]
    public async Task A_monitor_that_will_not_start_reads_inconclusive_at_every_point_and_says_why()
    {
        var world = new TestWorld();
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
            new PlaybackOptions { Monitors = new IMonitorChannel[] { new WillNotStart() } }).RunAsync(world.BuildPlan(), new TestSession());

        Assert.Equal("completed", session.Outcome);
        Assert.NotEmpty(session.Points);
        // not "NotMonitored": the template requested a monitor, and it did not run
        Assert.All(session.Points, p => Assert.Equal(EutVerdict.Inconclusive, p.Eut));
        Assert.All(session.Points, p => Assert.NotEqual(PointVerdict.Fail, p.Verdict));   // a monitoring problem never fails a point
        Assert.Contains(session.Events, e => e.Type == "monitor.start.failed" && e.Detail.Contains("COM9"));
        Assert.Contains(session.Events, e => e.Type == "monitor.inconclusive" && e.Detail.Contains("NOT monitoring") && e.Detail.Contains("COM9"));
    }

    // ── a simulated probe bridge ──

    [Fact]
    public void A_probe_that_identifies_as_simulated_is_refused_beside_a_real_generator()
    {
        // caffeinated-probe --sim that was not stopped: a steady, invented 9.8 V/m
        ScpiFieldProbe SimulatedProbe() => new(Profile(DeviceClass.FieldProbe), new Scripted(cmd =>
            cmd == "*IDN?" ? "ETS-Lindgren,HI-6005 SIMULATED,SIM,caffeinated-probe --sim" : cmd == "SYST:ERR?" ? "0,\"No error\"" : "9.800"));

        var world = new TestWorld();
        world.GenProfile.Mode = DeviceMode.Physical;               // the generator is real
        using (var bench = new BenchSession(world.NewGenerator(), world.NewMeter(), (_, _) => { }, "calibration", probe: SimulatedProbe()))
        {
            var refused = Assert.Throws<SafetyException>(() => bench.Start(new Modulation { Enabled = false }));
            Assert.Contains("simulated", refused.Message);
            Assert.Contains("without --sim", refused.Message);
        }

        // on the simulated bench, this is its purpose
        var demo = new TestWorld();
        using var all = new BenchSession(demo.NewGenerator(), demo.NewMeter(), (_, _) => { }, "calibration", probe: SimulatedProbe());
        all.Start(new Modulation { Enabled = false });
        Assert.Contains(all.Identities, i => i.Contains("SIMULATED"));
    }

    // ── the bus scan ──

    [Fact]
    public void A_serial_port_is_listed_by_the_scan_and_never_queried()
    {
        Assert.True(BusScanner.IsSerialPort("ASRL3::INSTR"));
        Assert.True(BusScanner.IsSerialPort("asrl10::INSTR"));
        Assert.False(BusScanner.IsSerialPort("GPIB0::28::INSTR"));
        Assert.False(BusScanner.IsSerialPort("TCPIP0::192.0.2.10::inst0::INSTR"));
    }
}
