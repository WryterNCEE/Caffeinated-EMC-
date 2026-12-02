using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The signal-path picture (the Hardware Setup dialog of EMC32, in Caffeinated EMC). The tests protect
/// this: the picture is a VIEW of the setup and of the route that a run composes. It must never show a
/// healthy rack when a run would refuse, never drop a path that it cannot place, and never invent a
/// route of its own. Bench, 2026-09-21: a rack that nobody routed cost a morning; this is the
/// screen that would have shown it.
/// </summary>
public class SignalPathViewTests
{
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

    private sealed record Rack(HardwareSetup Setup, Dictionary<string, DeviceProfile> Profiles, DeviceProfile Switch, DeviceProfile Amp);

    /// <summary>The low band of the lab as the importer and the shipped pack make it, bound the same way as the bench package binds it.</summary>
    private static Rack LowBand(DeviceMode mode = DeviceMode.Physical)
    {
        var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
        var map = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP").SwitchMap!.Clone();
        map.Paths.AddRange(Emc32Paths.Select(p => SwitchPath.Parse(p.Name, p.Cmd)));

        var gen = new DeviceProfile { Name = "SML03", Class = DeviceClass.Generator, Mode = mode, Limits = { MaxDriveDbm = 0 } };
        var meter = new DeviceProfile { Name = "R&S NRVD", Model = "NRVD", Class = DeviceClass.PowerMeter, Mode = mode, Quirks = { ["meterCh1Unit"] = "dBm" } };
        var amp = new DeviceProfile { Name = "AR 150W1000M3", Model = "150W1000M3", Class = DeviceClass.Amplifier, Mode = mode, Limits = { MaxForwardPowerW = 150, MaxReflectedPowerW = 25 } };
        var probe = new DeviceProfile { Name = "LSProbe 935", Class = DeviceClass.FieldProbe, Mode = mode };
        var sw = new DeviceProfile { Name = "TS-RSP", Class = DeviceClass.SwitchUnit, Mode = mode, SwitchMap = map };

        var setup = new HardwareSetup
        {
            Name = "IEC 61000-4-3 80M-3GHz [80-1000 MHz]",
            GeneratorProfileId = gen.Id, PowerMeterProfileId = meter.Id, FieldProbeProfileId = probe.Id,
            ForwardChannel = 1, ReflectedChannel = 2, ForwardCorrectionDb = 60, ForwardCorrectionName = "DC6180 FWD",
            SwitchUnitProfileId = sw.Id,
            SwitchPaths = new List<string> { "SMLnew-150W1000M3", "DC6180-NRVDA", "DC6180-NRVDB", "150W1000M3-ANT" },
            Elements =
            {
                new PathElement { Role = PathRole.Source, Name = "SMLnew" },
                new PathElement { Role = PathRole.Amplifier, Name = "150W1000M3", DeviceProfileId = amp.Id },
                new PathElement { Role = PathRole.Antenna, Name = "CBL6144" }
            }
        };
        var profiles = new[] { gen, meter, amp, probe, sw }.ToDictionary(p => p.Id);
        return new Rack(setup, profiles, sw, amp);
    }

    [Fact]
    public void The_labs_low_band_lands_every_path_on_its_link_and_shows_the_captured_bytes()
    {
        var rack = LowBand();

        var view = SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.Equal("SMLnew-150W1000M3", view.SourceToAmplifier!.PathName);
        Assert.Equal("K1_NC K2_NO", view.SourceToAmplifier.Relays);
        Assert.Equal("150W1000M3-ANT", view.AmplifierToAntenna!.PathName);
        Assert.Equal("DC6180-NRVDA", view.ForwardTap!.PathName);     // channel 1 is "A" in EMC32
        Assert.Equal("DC6180-NRVDB", view.ReflectedTap!.PathName);
        Assert.Empty(view.Unplaced);
        Assert.Empty(view.Problems);
        // byte for byte what EMC32 sent on 2026-09-21, because the composer of the run composes it
        Assert.Equal("WD009210 WD009310 WD009410 WD029510 WD0A9510 WD6A9510", view.Commands);
        Assert.Equal(PathNodeState.Bound, view.SwitchUnit.State);
        Assert.Equal("fwd ≤ 51.76 dBm (150 W)", view.Amplifier.Detail);
        Assert.Contains("reads dBm", view.ForwardMeter.Detail);
        Assert.Equal("CBL6144", view.Antenna.Name);
    }

    [Fact]
    public void A_bench_with_no_reflected_sensor_says_so_instead_of_drawing_a_meter()
    {
        var rack = LowBand();
        rack.Setup.ReflectedChannel = 0;
        rack.Setup.SwitchPaths.Remove("DC6180-NRVDB");

        var view = SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.Equal(PathNodeState.NotUsed, view.ReflectedMeter.State);
        Assert.Null(view.ReflectedTap);
        Assert.Empty(view.Problems);
    }

    [Fact]
    public void An_unrouted_rack_is_shown_as_unrouted_not_as_fine()
    {
        var rack = LowBand();
        rack.Setup.SwitchUnitProfileId = null;
        rack.Setup.SwitchPaths = new List<string>();

        var view = SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.False(view.IsRouted);
        Assert.Equal(PathNodeState.NotUsed, view.SwitchUnit.State);
        Assert.Contains("the path that the last software set", view.SwitchUnit.Detail);
        Assert.Equal("", view.Commands);
        Assert.Null(view.SourceToAmplifier);
    }

    [Fact]
    public void A_path_the_unit_does_not_define_is_a_problem_and_no_bytes_are_shown()
    {
        var rack = LowBand();
        rack.Setup.SwitchPaths[0] = "SMLnew-150W1000M3-typo";

        var view = SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.Equal(PathNodeState.Problem, view.SwitchUnit.State);
        Assert.Equal("", view.Commands);
        Assert.Contains(view.Problems, p => p.Contains("SMLnew-150W1000M3-typo"));
        // the misspelt path is still on the picture, marked — never silently dropped
        var all = new[] { view.SourceToAmplifier, view.AmplifierToAntenna, view.ForwardTap, view.ReflectedTap }
            .Where(s => s is not null).Concat(view.Unplaced).ToList();
        Assert.Contains(all, s => s!.PathName == "SMLnew-150W1000M3-typo" && s.State == PathNodeState.Problem);
        Assert.Equal(rack.Setup.SwitchPaths.Count, all.Count);
    }

    [Fact]
    public void A_route_that_would_move_an_unverified_relay_is_red_on_a_physical_rack_only()
    {
        // K11 in position 2 is necessary for 25A250AM2-ANT, and the bit of K11 was never captured
        var physical = LowBand();
        physical.Setup.SwitchPaths = new List<string> { "SMLnew-150W1000M3", "25A250AM2-ANT" };
        var view = SignalPathView.Build(physical.Setup, physical.Profiles);

        Assert.Equal(PathNodeState.Problem, view.SwitchUnit.State);
        Assert.Contains(view.Problems, p => p.Contains("K11") && p.Contains("refuses"));
        Assert.Contains(view.Unplaced, p => p.PathName == "25A250AM2-ANT" && p.Note.Contains("K11"));
        Assert.Equal("", view.Commands);    // no bytes next to a refusal: the run will send nothing here

        var simulated = LowBand(DeviceMode.Virtual);
        simulated.Setup.SwitchPaths = new List<string> { "SMLnew-150W1000M3", "25A250AM2-ANT" };
        var sim = SignalPathView.Build(simulated.Setup, simulated.Profiles);
        Assert.Equal(PathNodeState.Virtual, sim.SwitchUnit.State);
        Assert.DoesNotContain(sim.Problems, p => p.Contains("K11"));
        Assert.NotEqual("", sim.Commands);  // a simulated panel is permitted to rehearse it
    }

    [Fact]
    public void A_fresh_import_shows_the_EMC32_role_names_as_unbound_boxes()
    {
        var rack = LowBand();
        rack.Setup.GeneratorProfileId = "";
        rack.Setup.PowerMeterProfileId = "";
        rack.Setup.Elements.First(e => e.Role == PathRole.Amplifier).DeviceProfileId = null;

        var view = SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.Equal(("SMLnew", PathNodeState.Unbound), (view.Generator.Name, view.Generator.State));
        Assert.Equal(("150W1000M3", PathNodeState.Unbound), (view.Amplifier.Name, view.Amplifier.State));
        Assert.Equal(PathNodeState.Unbound, view.ForwardMeter.State);
        Assert.Contains("No generator bound", view.Problems);
        Assert.Contains("No power meter bound", view.Problems);
        // the amplifier links still resolve from the imported role name only
        Assert.Equal("SMLnew-150W1000M3", view.SourceToAmplifier!.PathName);
    }

    [Fact]
    public void A_physical_amplifier_with_no_forward_limit_is_a_problem_box()
    {
        var rack = LowBand();
        rack.Amp.Limits.MaxForwardPowerW = null;

        var view = SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.Equal(PathNodeState.Problem, view.Amplifier.State);
        Assert.Equal("NO forward limit", view.Amplifier.Detail);
    }

    [Fact]
    public void The_picture_never_changes_the_setup_it_draws()
    {
        var rack = LowBand();
        var hash = rack.Setup.ContentHash();
        var paths = rack.Setup.SwitchPaths.ToList();

        SignalPathView.Build(rack.Setup, rack.Profiles);

        Assert.Equal(hash, rack.Setup.ContentHash());
        Assert.Equal(paths, rack.Setup.SwitchPaths);
    }

    [Theory]
    [InlineData("IEC 61000-4-3 80M-3GHz [80-1000 MHz]", "IEC 61000-4-3 80M-3GHz", "80-1000 MHz")]
    [InlineData("IEC 61000-4-3 80M-3GHz [1000-3000 MHz]", "IEC 61000-4-3 80M-3GHz", "1000-3000 MHz")]
    [InlineData("Hand-cabled bench", "Hand-cabled bench", "")]
    [InlineData("[odd]", "[odd]", "")]
    public void Bands_of_one_rack_share_the_name_before_the_bracket(string name, string baseName, string band)
    {
        Assert.Equal(baseName, SignalPathView.BandBaseName(name));
        Assert.Equal(band, SignalPathView.BandLabel(name));
    }
}
