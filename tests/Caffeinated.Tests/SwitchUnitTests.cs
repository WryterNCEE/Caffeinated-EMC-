using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;

namespace Caffeinated.Tests;

/// <summary>
/// The TS-RSP relay panel, compared with ground truth: an NI I/O Trace capture of EMC32. In the
/// capture, EMC32 sets the 80 MHz–1 GHz path at test start and switches to 1–3 GHz at the band change
/// (bench, 2026-09-21). The composer must reproduce those bytes exactly. The bench morning before the
/// capture is the reason: a rack that nobody routed measures as a dead low band.
/// </summary>
public class SwitchUnitTests
{
    // the path definitions of EMC32 ([TS-RSP] PathCmd strings), copied exactly
    private static readonly (string Name, string Cmd)[] Emc32Paths =
    {
        ("SMLnew-150W1000M3", "K1_NC K2_NO"),
        ("150W1000M3-ANT", "K11_1 K12_1 K13_1"),
        ("DC6180-NRVDA", "K3_NC K4_NO"),
        ("DC6180-NRVDB", "K5_NC K6_NO K7_NO"),
        ("SMLnew-30S1G3M3", "K2_NC"),
        ("30S1G3M3-ANT", "K12_2 K13_1"),
        ("DC7154-NRVDA", "K4_NC"),
        ("DC7154-NRVDB", "K6_NC K7_NO"),
        ("25A250AM2-ANT", "K11_2 K12_1 K13_1"),
    };

    private static readonly string[] LowBand = { "SMLnew-150W1000M3", "DC6180-NRVDA", "DC6180-NRVDB", "150W1000M3-ANT" };
    private static readonly string[] HighBand = { "SMLnew-30S1G3M3", "DC7154-NRVDA", "DC7154-NRVDB", "30S1G3M3-ANT" };

    private static SwitchUnitMap ShippedMapWithLabPaths()
    {
        var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
        var pack = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP");
        var map = pack.SwitchMap!.Clone();
        map.Paths.AddRange(Emc32Paths.Select(p => SwitchPath.Parse(p.Name, p.Cmd)));
        return map;
    }

    private static Dictionary<string, int> AfterInit(SwitchUnitMap map) =>
        map.InitCommands.Select(map.TryParse).Where(p => p is not null)
           .ToDictionary(p => p!.Value.Register, p => p!.Value.Value, StringComparer.OrdinalIgnoreCase);

    private static DeviceProfile Profile(SwitchUnitMap map, DeviceMode mode) => new()
    {
        Name = "TS-RSP", Class = DeviceClass.SwitchUnit, Model = "R&S TS-RSP", Mode = mode,
        TransportUri = "fake://", SwitchMap = map, Quirks = { ["expectIdn"] = "IEC-TTL-INTERFACE" }
    };

    [Fact]
    public void Low_band_at_run_start_reproduces_the_captured_bytes()
    {
        var map = ShippedMapWithLabPaths();
        var plan = SwitchRouteComposer.Compose(map, LowBand, AfterInit(map), runStart: true);

        Assert.Empty(plan.Errors);
        Assert.Equal(new[] { "WD009210", "WD009310", "WD009410", "WD029510", "WD0A9510", "WD6A9510" }, plan.Commands);
        Assert.Equal(0x6A, plan.Registers["95"]);
        Assert.Equal(0x00, plan.Registers["94"]);
    }

    [Fact]
    public void Band_change_to_1_3_GHz_reproduces_the_captured_bytes()
    {
        var map = ShippedMapWithLabPaths();
        var low = SwitchRouteComposer.Compose(map, LowBand, AfterInit(map), runStart: true);

        var high = SwitchRouteComposer.Compose(map, HighBand, low.Registers, runStart: false);

        Assert.Empty(high.Errors);
        Assert.Equal(new[] { "WD689510", "WD609510", "WD409510", "WD049410" }, high.Commands);
        Assert.Empty(high.UnverifiedMoves); // K12 is proven; K13 stays at rest
    }

    [Fact]
    public void Setting_the_route_that_is_already_set_sends_nothing()
    {
        var map = ShippedMapWithLabPaths();
        var low = SwitchRouteComposer.Compose(map, LowBand, AfterInit(map), runStart: false);

        var again = SwitchRouteComposer.Compose(map, LowBand, low.Registers, runStart: false);

        Assert.Empty(again.Commands);
    }

    [Fact]
    public void Paths_that_fight_over_a_relay_are_refused_whole()
    {
        var map = ShippedMapWithLabPaths();
        var plan = SwitchRouteComposer.Compose(
            map, new[] { "SMLnew-150W1000M3", "SMLnew-30S1G3M3" }, AfterInit(map), runStart: false);

        Assert.Contains(plan.Errors, e => e.Contains("K2"));
        Assert.Empty(plan.Commands); // not even the half that composed
    }

    [Fact]
    public void Unknown_path_and_unplaceable_relay_are_errors_not_guesses()
    {
        var map = ShippedMapWithLabPaths();
        map.Paths.Add(SwitchPath.Parse("BCI probe1", "K9_NO K10_1"));

        Assert.Contains(SwitchRouteComposer.Compose(map, new[] { "no such path" }, AfterInit(map), false).Errors,
                        e => e.Contains("not defined"));
        // K9 is nowhere in the map and the path must have it energized: the composer cannot form a write
        Assert.Contains(SwitchRouteComposer.Compose(map, new[] { "BCI probe1" }, AfterInit(map), false).Errors,
                        e => e.Contains("K9"));
    }

    [Fact]
    public void Emc32_path_strings_parse_including_the_DEL_terminator()
    {
        var path = SwitchPath.Parse("150W1000M3-ANT", "K11_1 K12_1 K13_1");

        Assert.Equal(3, path.States.Count);
        Assert.Equal("1", path.States["K13"]);
        Assert.Throws<FormatException>(() => SwitchPath.Parse("bad", "K1NC"));
    }

    [Fact]
    public void Driver_inits_on_connect_and_writes_relay_commands_raw()
    {
        var map = ShippedMapWithLabPaths();
        var wire = new RecordingTransport("  R&S,IEC-TTL-INTERFACE,2.2,29.09.99");
        using var rsp = new RegisterSwitchUnit(Profile(map, DeviceMode.Physical), wire) { Delay = _ => { } };
        var events = new List<string>();
        rsp.Log += (type, detail) => events.Add($"{type} {detail}");

        rsp.Connect(RfOffProof.AssertedByCaller("unit test"));
        rsp.SetPaths(LowBand, RfOffProof.AssertedByCaller("unit test"), runStart: true);

        Assert.Equal(new[] { "*IDN?" }, wire.Terminated);                     // the only LF-terminated write
        Assert.Equal(map.InitCommands.Concat(new[] { "WD009210", "WD009310", "WD009410", "WD029510", "WD0A9510", "WD6A9510" }),
                     wire.Raw);                                                // relay bytes: no terminator
        Assert.Equal(0, wire.Clears);                                          // a device clear can drop every relay
        Assert.Equal(0x6A, rsp.Registers["95"]);
        Assert.Contains(events, e => e.StartsWith("switch.route") && e.Contains("asserted: unit test"));
    }

    [Fact]
    public void Driver_refuses_the_wrong_instrument_before_sending_a_single_relay_byte()
    {
        var wire = new RecordingTransport("ROHDE&SCHWARZ,NRVD,100000/001,V1.52");
        using var rsp = new RegisterSwitchUnit(Profile(ShippedMapWithLabPaths(), DeviceMode.Physical), wire) { Delay = _ => { } };

        Assert.Throws<SafetyException>(() => rsp.Connect(RfOffProof.AssertedByCaller("unit test")));
        Assert.Empty(wire.Raw);
    }

    [Fact]
    public void Physical_unit_refuses_to_move_an_unverified_relay_but_a_virtual_one_may()
    {
        // K11 in position 2 is necessary for 25A250AM2-ANT — the bit of K11 was never seen to move
        string[] route = { "25A250AM2-ANT" };

        var physicalWire = new RecordingTransport("R&S,IEC-TTL-INTERFACE,2.2");
        using var physical = new RegisterSwitchUnit(Profile(ShippedMapWithLabPaths(), DeviceMode.Physical), physicalWire) { Delay = _ => { } };
        physical.Connect(RfOffProof.AssertedByCaller("unit test"));
        var sentByInit = physicalWire.Raw.Count;
        var ex = Assert.Throws<SafetyException>(() => physical.SetPaths(route, RfOffProof.AssertedByCaller("unit test")));
        Assert.Contains("K11", ex.Message);
        Assert.Equal(sentByInit, physicalWire.Raw.Count); // nothing after init

        var virtualWire = new RecordingTransport("R&S,IEC-TTL-INTERFACE,2.2");
        using var sim = new RegisterSwitchUnit(Profile(ShippedMapWithLabPaths(), DeviceMode.Virtual), virtualWire) { Delay = _ => { } };
        sim.Connect(RfOffProof.AssertedByCaller("unit test"));
        sim.SetPaths(route, RfOffProof.AssertedByCaller("unit test"));
        Assert.Equal("WD029410", virtualWire.Raw[^1]);
    }

    [Fact]
    public void Route_before_connect_is_refused_because_register_state_is_unknown()
    {
        using var rsp = new RegisterSwitchUnit(Profile(ShippedMapWithLabPaths(), DeviceMode.Physical),
                                               new RecordingTransport("R&S,IEC-TTL-INTERFACE,2.2"));
        Assert.Throws<InvalidOperationException>(() => rsp.SetPaths(LowBand, RfOffProof.AssertedByCaller("unit test")));
    }

    [Fact]
    public void Pack_applies_its_switch_map_once_and_never_over_a_bench_map()
    {
        var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
        var pack = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP");
        Assert.True(pack.Matches("  R&S,IEC-TTL-INTERFACE,2.2,29.09.99"));
        Assert.Empty(pack.SwitchMap!.Paths); // named paths are rack wiring — they never ship in a pack

        var profile = new DeviceProfile { Name = "TS-RSP" };
        Assert.NotNull(pack.ApplyTo(profile).SwitchMapApplied);
        profile.SwitchMap!.Paths.Add(SwitchPath.Parse("DC6180-NRVDA", "K3_NC K4_NO"));

        Assert.Null(pack.ApplyTo(profile).SwitchMapApplied);
        Assert.Single(profile.SwitchMap.Paths);                              // the bench map is still there
        Assert.NotSame(pack.SwitchMap, profile.SwitchMap);                   // and it was a copy, not the map of the pack
    }

    [Fact]
    public void Profile_with_a_switch_map_survives_a_json_round_trip()
    {
        var profile = Profile(ShippedMapWithLabPaths(), DeviceMode.Physical);

        var back = JsonStore.Deserialize<DeviceProfile>(JsonStore.Serialize(profile));

        var plan = SwitchRouteComposer.Compose(back.SwitchMap!, LowBand, AfterInit(back.SwitchMap!), runStart: true);
        Assert.Equal("WD6A9510", plan.Commands[^1]);
    }

    [Fact]
    public void Visa_uri_accepts_termchar_lf_and_rejects_anything_else()
    {
        var ex = Assert.Throws<TransportException>(() => TransportFactory.Create("visa://GPIB0::4::INSTR?termchar=cr"));
        Assert.Contains("termchar", ex.Message);
    }

    /// <summary>Records what went through the wire and how; answers *IDN? with a fixed identity.</summary>
    private sealed class RecordingTransport : ITransport
    {
        private readonly string _idn;
        public List<string> Raw { get; } = new();
        public List<string> Terminated { get; } = new();
        public int Clears { get; private set; }

        public RecordingTransport(string idn) => _idn = idn;

        public string Descriptor => "fake://switch";
        public bool IsOpen { get; private set; }
        public void Open() => IsOpen = true;
        public void Close() => IsOpen = false;
        public void Write(string command) => Terminated.Add(command);
        public void WriteRaw(string command) => Raw.Add(command);
        public string ReadLine(int timeoutMs) => _idn;
        public string Query(string command, int timeoutMs) { Write(command); return ReadLine(timeoutMs); }
        public void Clear() => Clears++;
        public void Dispose() => Close();
    }
}
