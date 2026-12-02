using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The runner and the plan, routed. Bench, 2026-09-21: the drivers of Caffeinated EMC keyed RF into a
/// rack that nobody routed. The last run of EMC32 ended on the 1–3 GHz path. Thus the 150 W amplifier
/// was in Operate with no input, and the low band measured dead for a morning. A routed setup now sets
/// its own path: before the first point, and again at every band boundary, with RF off both times.
/// </summary>
public class SwitchRoutingTests
{
    private static readonly string[] LowPaths = { "SRC-AMP1", "AMP1-ANT" };
    private static readonly string[] HighPaths = { "SRC-AMP2", "AMP2-ANT" };

    private static DeviceProfile SwitchProfile(DeviceMode mode = DeviceMode.Virtual) => new()
    {
        Name = "SIM-SWITCH", Class = DeviceClass.SwitchUnit, Model = "PANEL-SIM", Mode = mode,
        TransportUri = "fake://switch",
        SwitchMap = new SwitchUnitMap
        {
            CommandTemplate = "WD{data}{reg}10",
            InitCommands = { "WD009510", "WD009410" },
            RunStartCommands = { "WD009410" },
            InterWriteDelayMs = 0,
            Relays =
            {
                new SwitchRelay { Name = "K1", Register = "95", Bit = 0, Verified = true },
                new SwitchRelay { Name = "K2", Register = "95", Bit = 1, Verified = true },
                new SwitchRelay { Name = "K12", Register = "94", Bit = 2, Verified = true },
                new SwitchRelay { Name = "K13", Register = "94", Bit = 3, Verified = false }
            },
            Paths =
            {
                SwitchPath.Parse("SRC-AMP1", "K1_NC K2_NO"),
                SwitchPath.Parse("AMP1-ANT", "K12_1"),
                SwitchPath.Parse("SRC-AMP2", "K2_NC"),
                SwitchPath.Parse("AMP2-ANT", "K12_2"),
                SwitchPath.Parse("UNPROVEN", "K13_2")
            }
        }
    };

    /// <summary>Records each route with the RF state of the generator AT THE MOMENT the relays were asked to move.</summary>
    private sealed class SpySwitch : ISwitchUnit
    {
        private readonly Func<bool> _rfOn;
        public List<(string Paths, bool RfOn, bool RunStart, string Proof)> Routes { get; } = new();
        public bool Connected { get; private set; }
        public IReadOnlyDictionary<string, int> Registers { get; } = new Dictionary<string, int>();
        public event Action<string, string>? Log;

        public SpySwitch(Func<bool> rfOn) => _rfOn = rfOn;
        public void Connect(RfOffProof rfOff) => Connected = true;
        public string Identify() => "SPY,SWITCH,0,1.0";
        public SwitchRoutePlan SetPaths(IReadOnlyList<string> pathNames, RfOffProof rfOff, bool runStart = false)
        {
            Routes.Add((string.Join("+", pathNames), _rfOn(), runStart, rfOff.Source));
            Log?.Invoke("switch.route", string.Join(" + ", pathNames));
            return new SwitchRoutePlan();
        }
        public void Dispose() { }
    }

    private static (TestWorld World, HardwareSetup Band2, SweepPlan Plan, Dictionary<string, SetupContext> Contexts, DeviceProfile Switch)
        TwoRoutedBands()
    {
        var world = new TestWorld();
        var sw = SwitchProfile();
        world.Setup.SwitchUnitProfileId = sw.Id;
        world.Setup.SwitchPaths.AddRange(LowPaths);
        world.Cal.SetupHash = world.Setup.ContentHash();

        var band2 = new HardwareSetup
        {
            Name = "SIM-BAND-2", GeneratorProfileId = world.GenProfile.Id, PowerMeterProfileId = world.MeterProfile.Id,
            SwitchUnitProfileId = sw.Id,
            Elements = { new PathElement { Name = "SIM-AMP-150W", Role = PathRole.Amplifier, DeviceProfileId = world.AmpProfile.Id } }
        };
        band2.SwitchPaths.AddRange(HighPaths);
        var cal2 = new CalTable
        {
            Name = "SIM-CAL-2", CalLevel = TestWorld.CalLevelVm, SetupHash = band2.ContentHash(), PerformedAt = DateTimeOffset.UtcNow,
            Points = world.Cal.Points.ToList()
        };
        world.Template.Segments.Add(new BandSegment
        {
            Name = "seg-band-2", StartHz = 80e6, StopHz = 100e6, StepPercent = 5,
            HardwareSetupId = band2.Id, CalTableName = cal2.Name
        });

        var setups = world.Setups; setups[band2.Id] = band2;
        var cals = world.Cals; cals[cal2.Name] = cal2;
        var profiles = world.Profiles; profiles[sw.Id] = sw;
        world.AmpProfile.Limits.MaxReflectedPowerW = 30;

        var plan = SweepPlanBuilder.Build(world.Template, setups, cals, profiles);
        var contexts = new[] { world.Setup, band2 }.ToDictionary(s => s.Id, s => SetupContext.Resolve(s, profiles, null));
        return (world, band2, plan, contexts, sw);
    }

    [Fact]
    public async Task The_first_band_is_routed_before_the_first_point_and_the_next_band_at_the_boundary_RF_off_both_times()
    {
        var (world, _, plan, contexts, _) = TwoRoutedBands();
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));

        var spy = new SpySwitch(() => world.Bench.RfOn);
        var prompts = new List<string>();
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            contexts[world.Setup.Id].NewWatchdog(), new PlaybackOptions
            {
                SetupContexts = contexts,
                SwitchUnit = spy,
                OperatorPrompt = p => { prompts.Add(p); return Task.CompletedTask; }
            }, contexts[world.Setup.Id].Corrections);

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.True(spy.Connected);
        Assert.Equal(2, spy.Routes.Count);
        Assert.Equal(("SRC-AMP1+AMP1-ANT", false, true), (spy.Routes[0].Paths, spy.Routes[0].RfOn, spy.Routes[0].RunStart));
        Assert.Equal(("SRC-AMP2+AMP2-ANT", false, false), (spy.Routes[1].Paths, spy.Routes[1].RfOn, spy.Routes[1].RunStart));
        Assert.All(spy.Routes, r => Assert.Contains("OUTP? = 0", r.Proof)); // the runner asked the generator, it did not assume

        // the route occurred BEFORE the first RF ON of each band
        var firstRoute = session.Events.FindIndex(e => e.Type == "switch.route");
        Assert.True(firstRoute >= 0 && firstRoute < session.Events.FindIndex(e => e.Type == "prompt.acknowledged"));

        // Caffeinated EMC moved the relays, so it does not tell the operator to do it manually now
        Assert.Contains("BAND CHANGE", prompts[1]);
        Assert.Contains("Caffeinated EMC set the signal path", prompts[1]);
        Assert.DoesNotContain("HARDWARE CHANGE", prompts[1]);
        Assert.Contains(session.InstrumentManifest, m => m.Contains("SPY,SWITCH"));
    }

    [Fact]
    public async Task A_single_setup_run_is_routed_too()
    {
        var world = new TestWorld();
        var sw = SwitchProfile();
        world.Setup.SwitchUnitProfileId = sw.Id;
        world.Setup.SwitchPaths.AddRange(LowPaths);
        world.Cal.SetupHash = world.Setup.ContentHash();
        var profiles = world.Profiles; profiles[sw.Id] = sw;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, profiles);

        var spy = new SpySwitch(() => world.Bench.RfOn);
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
            new PlaybackOptions { SwitchUnit = spy }); // no SetupContexts at all

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        var route = Assert.Single(spy.Routes);
        Assert.False(route.RfOn);
        Assert.True(route.RunStart);
    }

    [Fact]
    public async Task A_routed_setup_without_a_switch_unit_refuses_to_key_RF()
    {
        var world = new TestWorld();
        var sw = SwitchProfile();
        world.Setup.SwitchUnitProfileId = sw.Id;
        world.Setup.SwitchPaths.AddRange(LowPaths);
        world.Cal.SetupHash = world.Setup.ContentHash();
        var profiles = world.Profiles; profiles[sw.Id] = sw;
        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, profiles);

        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20),
            new PlaybackOptions()); // the app forgot to give the switch unit

        var session = await runner.RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("refused-by-safety", session.Outcome);
        Assert.Empty(session.Points);
        Assert.DoesNotContain("OUTP ON", world.Bench.GetInstrument("gen").CommandLog);
        Assert.Contains(session.Events, e => e.Type == "run.refused" && e.Detail.Contains("unknown path"));
    }

    [Fact]
    public void The_plan_rejects_a_route_that_cannot_be_set_before_any_RF()
    {
        var (world, band2, _, _, sw) = TwoRoutedBands();
        var setups = world.Setups; setups[band2.Id] = band2;
        var cals = world.Cals;
        cals["SIM-CAL-2"] = new CalTable { Name = "SIM-CAL-2", CalLevel = 10, SetupHash = band2.ContentHash(), Points = world.Cal.Points.ToList() };
        var profiles = world.Profiles; profiles[sw.Id] = sw;

        band2.SwitchPaths.Clear();
        band2.SwitchPaths.AddRange(new[] { "SRC-AMP1", "SRC-AMP2" }); // the two paths want K2 in different states
        var conflict = SweepPlanBuilder.Build(world.Template, setups, cals, profiles);
        Assert.False(conflict.IsRunnable);
        Assert.Contains(conflict.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("K2"));

        band2.SwitchPaths.Clear();
        band2.SwitchPaths.Add("NO-SUCH-PATH");
        Assert.Contains(SweepPlanBuilder.Build(world.Template, setups, cals, profiles).Issues,
                        i => i.Severity == IssueSeverity.Error && i.Message.Contains("not defined"));

        // an unverified relay: permitted on a virtual panel, an error on a real panel
        band2.SwitchPaths.Clear();
        band2.SwitchPaths.Add("UNPROVEN");
        Assert.DoesNotContain(SweepPlanBuilder.Build(world.Template, setups, cals, profiles).Issues,
                              i => i.Message.Contains("never verified"));
        sw.Mode = DeviceMode.Physical;
        Assert.Contains(SweepPlanBuilder.Build(world.Template, setups, cals, profiles).Issues,
                        i => i.Severity == IssueSeverity.Error && i.Message.Contains("K13"));
    }

    [Fact]
    public void A_physical_bench_with_an_unused_switch_unit_is_warned_about_loudly()
    {
        var world = new TestWorld();
        world.GenProfile.Mode = DeviceMode.Physical;
        var profiles = world.Profiles;
        var sw = SwitchProfile(DeviceMode.Physical);
        profiles[sw.Id] = sw;

        var plan = SweepPlanBuilder.Build(world.Template, world.Setups, world.Cals, profiles);

        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("will NOT route it"));
    }

    [Fact]
    public void A_route_is_part_of_what_a_cal_table_was_taken_through()
    {
        var setup = new HardwareSetup { Name = "s", GeneratorProfileId = "g", PowerMeterProfileId = "m" };
        var unrouted = setup.ContentHash();

        setup.SwitchUnitProfileId = "sw";
        Assert.Equal(unrouted, setup.ContentHash());          // a unit with no paths routes nothing: the legacy hash stays the same
        setup.SwitchPaths.AddRange(LowPaths);
        var low = setup.ContentHash();
        Assert.NotEqual(unrouted, low);

        setup.SwitchPaths.Reverse();
        Assert.NotEqual(low, setup.ContentHash());            // the paths are applied in order, so the order is part of the identity
    }
}
