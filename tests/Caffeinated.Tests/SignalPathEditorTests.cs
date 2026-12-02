using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Clicks on the signal-path picture. The tests protect these facts. A click edits the same setup
/// fields that the form edits (no second truth). A path goes on the link that the operator put it
/// on, also when its name does not obey the convention of EMC32. Nothing that a click does changes
/// what a run would send, unless the operator changed the route itself.
/// </summary>
public class SignalPathEditorTests
{
    private static readonly (string Name, string Cmd)[] Emc32Paths =
    {
        ("SMLnew-150W1000M3", "K1_NC K2_NO"),
        ("150W1000M3-ANT", "K11_1 K12_1 K13_1"),
        ("DC6180-NRVDA", "K3_NC K4_NO"),
        ("DC6180-NRVDB", "K5_NC K6_NO K7_NO"),
        ("SMLnew-30S1G3M3", "K2_NC"),
        ("30S1G3M3-ANT", "K12_2 K13_1"),
    };

    private sealed record Rack(HardwareSetup Setup, List<DeviceProfile> Profiles, DeviceProfile Switch, DeviceProfile Gen, DeviceProfile Gen2);

    private static Rack LowBand()
    {
        var repoPacks = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "packs"));
        var map = PackLibrary.LoadFrom(repoPacks).Single(p => p.Model == "R&S TS-RSP").SwitchMap!.Clone();
        map.Paths.AddRange(Emc32Paths.Select(p => SwitchPath.Parse(p.Name, p.Cmd)));
        // a manually made path with a name that says nothing about where it goes
        map.Paths.Add(SwitchPath.Parse("BENCH-B", "K12_2 K13_1"));

        var gen = new DeviceProfile { Name = "SML03", Class = DeviceClass.Generator, Mode = DeviceMode.Physical, Limits = { MaxDriveDbm = 0 } };
        var gen2 = new DeviceProfile { Name = "SMR40", Class = DeviceClass.Generator, Mode = DeviceMode.Physical, Limits = { MaxDriveDbm = 0 } };
        var meter = new DeviceProfile { Name = "R&S NRVD", Model = "NRVD", Class = DeviceClass.PowerMeter, Mode = DeviceMode.Physical };
        var amp = new DeviceProfile { Name = "AR 150W1000M3", Model = "150W1000M3", Class = DeviceClass.Amplifier, Mode = DeviceMode.Physical, Limits = { MaxForwardPowerW = 150 } };
        var sw = new DeviceProfile { Name = "TS-RSP", Class = DeviceClass.SwitchUnit, Mode = DeviceMode.Physical, SwitchMap = map };

        var setup = new HardwareSetup
        {
            Name = "IEC 61000-4-3 80M-3GHz [80-1000 MHz]",
            GeneratorProfileId = gen.Id, PowerMeterProfileId = meter.Id,
            ForwardChannel = 1, ReflectedChannel = 2,
            SwitchUnitProfileId = sw.Id,
            SwitchPaths = new List<string> { "SMLnew-150W1000M3", "DC6180-NRVDA", "DC6180-NRVDB", "150W1000M3-ANT" },
            Elements =
            {
                new PathElement { Role = PathRole.Amplifier, Name = "150W1000M3", DeviceProfileId = amp.Id },
                new PathElement { Role = PathRole.Antenna, Name = "CBL6144" }
            }
        };
        return new Rack(setup, new List<DeviceProfile> { gen, gen2, meter, amp, sw }, sw, gen, gen2);
    }

    private static SignalPathView View(Rack rack) => SignalPathView.Build(rack.Setup, rack.Profiles.ToDictionary(p => p.Id));

    [Fact]
    public void A_path_dropped_on_a_link_lands_there_whatever_its_name_says_and_replaces_what_sat_there()
    {
        var rack = LowBand();

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.AmplifierToAntenna,
            new PathChoice(PathChoiceKind.AssignPath, "", "BENCH-B"));

        var view = View(rack);
        Assert.Equal("BENCH-B", view.AmplifierToAntenna!.PathName);
        Assert.DoesNotContain("150W1000M3-ANT", rack.Setup.SwitchPaths);   // the old path left the route
        Assert.Contains("BENCH-B", rack.Setup.SwitchPaths);
        Assert.Empty(view.Unplaced);
        Assert.Empty(view.Problems);
        Assert.NotEqual("", view.Commands);                                 // still a route that a run can send
        Assert.Equal("BENCH-B", rack.Setup.SwitchPathLinks[SwitchLink.AmplifierToAntenna]);
    }

    [Fact]
    public void Placing_by_hand_what_the_convention_already_placed_changes_nothing_a_run_would_send()
    {
        var rack = LowBand();
        var hash = rack.Setup.ContentHash();
        var commands = View(rack).Commands;

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.ForwardTap,
            new PathChoice(PathChoiceKind.AssignPath, "", "DC6180-NRVDA"));

        Assert.Equal(hash, rack.Setup.ContentHash());
        Assert.Equal(commands, View(rack).Commands);
        Assert.Equal("DC6180-NRVDA", View(rack).ForwardTap!.PathName);
    }

    [Fact]
    public void Clearing_a_link_takes_its_path_out_of_the_route()
    {
        var rack = LowBand();

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.ForwardTap, new PathChoice(PathChoiceKind.ClearPath, ""));

        Assert.Null(View(rack).ForwardTap);
        Assert.DoesNotContain("DC6180-NRVDA", rack.Setup.SwitchPaths);
        Assert.Equal(3, rack.Setup.SwitchPaths.Count);
    }

    [Fact]
    public void A_path_sits_on_one_link_only()
    {
        var rack = LowBand();
        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.SourceToAmplifier, new PathChoice(PathChoiceKind.AssignPath, "", "BENCH-B"));

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.AmplifierToAntenna, new PathChoice(PathChoiceKind.AssignPath, "", "BENCH-B"));

        var view = View(rack);
        Assert.Equal("BENCH-B", view.AmplifierToAntenna!.PathName);
        Assert.Null(view.SourceToAmplifier);
        Assert.Single(rack.Setup.SwitchPaths, p => p == "BENCH-B");
    }

    [Fact]
    public void A_link_on_an_unrouted_rack_says_to_bind_the_unit_first()
    {
        var rack = LowBand();
        rack.Setup.SwitchUnitProfileId = null;

        var choices = SignalPathEditor.ChoicesFor(rack.Setup, rack.Profiles, SignalPathPart.SourceToAmplifier);

        var only = Assert.Single(choices);
        Assert.Equal(PathChoiceKind.Note, only.Kind);
        Assert.False(only.IsEnabled);
        Assert.Contains("SWITCH UNIT", only.Label);
    }

    [Fact]
    public void A_routed_link_offers_the_units_paths_with_the_one_on_it_ticked_and_a_way_to_define_more()
    {
        var rack = LowBand();

        var choices = SignalPathEditor.ChoicesFor(rack.Setup, rack.Profiles, SignalPathPart.SourceToAmplifier);

        var paths = choices.Where(c => c.Kind == PathChoiceKind.AssignPath).ToList();
        Assert.Equal(7, paths.Count);
        Assert.Single(paths, p => p.IsCurrent && p.Value == "SMLnew-150W1000M3");
        Assert.Contains(paths, p => p.Value == "SMLnew-150W1000M3" && p.Label.Contains("K1_NC K2_NO"));
        Assert.Contains(choices, c => c.Kind == PathChoiceKind.ClearPath && c.IsEnabled);
        Assert.Contains(choices, c => c.Kind == PathChoiceKind.DefinePath);
    }

    [Fact]
    public void The_reflected_meter_box_offers_channels_and_not_measured()
    {
        var rack = LowBand();

        var choices = SignalPathEditor.ChoicesFor(rack.Setup, rack.Profiles, SignalPathPart.ReflectedMeter);
        Assert.Single(choices, c => c.Kind == PathChoiceKind.SetChannel && c.Value == "2" && c.IsCurrent);
        var none = Assert.Single(choices, c => c.Kind == PathChoiceKind.SetChannel && c.Value == "0");
        Assert.Contains(choices, c => c.Kind == PathChoiceKind.BindDevice && c.IsCurrent && c.Label.StartsWith("R&S NRVD"));

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.ReflectedMeter, none);

        Assert.Equal(0, rack.Setup.ReflectedChannel);
        Assert.Equal(PathNodeState.NotUsed, View(rack).ReflectedMeter.State);
    }

    [Fact]
    public void A_device_box_binds_a_profile_of_its_class_and_offers_to_add_one()
    {
        var rack = LowBand();

        var choices = SignalPathEditor.ChoicesFor(rack.Setup, rack.Profiles, SignalPathPart.Generator);
        Assert.Equal(2, choices.Count(c => c.Kind == PathChoiceKind.BindDevice));
        Assert.Single(choices, c => c.Kind == PathChoiceKind.BindDevice && c.IsCurrent && c.Value == rack.Gen.Id);
        var add = Assert.Single(choices, c => c.Kind == PathChoiceKind.NewDevice);
        Assert.Equal(nameof(DeviceClass.Generator), add.Value);

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.Generator, choices.First(c => c.Value == rack.Gen2.Id));

        Assert.Equal(rack.Gen2.Id, rack.Setup.GeneratorProfileId);
        Assert.Equal("SMR40", View(rack).Generator.Name);
    }

    [Fact]
    public void Unbinding_the_switch_unit_drops_the_route_with_it()
    {
        var rack = LowBand();
        rack.Setup.SwitchPathLinks[SwitchLink.ForwardTap] = "DC6180-NRVDA";

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.SwitchUnit, new PathChoice(PathChoiceKind.Unbind, ""));

        Assert.Null(rack.Setup.SwitchUnitProfileId);
        Assert.Empty(rack.Setup.SwitchPaths);
        Assert.Empty(rack.Setup.SwitchPathLinks);
        Assert.False(View(rack).IsRouted);
    }

    [Fact]
    public void The_antenna_is_a_name_and_the_amplifier_can_be_left_out()
    {
        var rack = LowBand();

        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.Antenna, new PathChoice(PathChoiceKind.Rename, "", "  BiLog 3142  "));
        SignalPathEditor.Apply(rack.Setup, rack.Profiles, SignalPathPart.Amplifier, new PathChoice(PathChoiceKind.Unbind, ""));

        var view = View(rack);
        Assert.Equal("BiLog 3142", view.Antenna.Name);
        Assert.Equal(PathNodeState.Unbound, view.Amplifier.State);
        Assert.Equal("150W1000M3", view.Amplifier.Name);   // the imported role name stays as the hint
    }
}
