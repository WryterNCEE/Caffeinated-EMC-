using Caffeinated.App;
using Caffeinated.Core;

namespace Caffeinated.App.Tests;

/// <summary>
/// The view models of the switch-path editor (roadmap T-3): paths edited as a relay-position table on a
/// copy of the map of the unit, the wire commands previewed from the init state, unverified relays
/// flagged, and the editor says so when a map cannot be saved.
/// </summary>
public class SwitchPathEditorTests
{
    private static DeviceProfile Unit() => new()
    {
        Name = "TS-RSP", Class = DeviceClass.SwitchUnit,
        SwitchMap = new SwitchUnitMap
        {
            CommandTemplate = "WD{data}{reg}10",
            Relays =
            {
                new SwitchRelay { Name = "K1", Register = "95", Bit = 0, Verified = true },
                new SwitchRelay { Name = "K2", Register = "95", Bit = 1, Verified = false }
            },
            Paths = { SwitchPath.Parse("SRC-LOW", "K1_NO") }
        }
    };

    [Fact]
    public void Editing_a_relay_position_changes_the_path_and_its_preview_but_not_the_unit()
    {
        var unit = Unit();
        var vm = new SwitchPathEditorViewModel(unit);
        Assert.Equal("SRC-LOW", vm.Selected!.Name);
        Assert.Equal("K1_NO", vm.PathCmd);
        Assert.StartsWith("From the init state: sends WD", vm.Preview);
        Assert.False(vm.PreviewIsProblem);

        // K2 is not verified on this bench: its setting is flagged, and a physical unit refuses it
        var k2 = vm.Rows.Single(r => r.Relay == "K2");
        k2.Token = "NO";
        Assert.Equal("K1_NO K2_NO", vm.Selected.Summary);
        Assert.True(vm.PreviewIsProblem);
        Assert.Contains("unverified relay(s) K2", vm.Preview);

        // the editor works on a copy: the profile changes only when the dialog saves it
        Assert.Equal("NO", vm.Map.Paths[0].States["K2"]);
        Assert.False(unit.SwitchMap!.Paths[0].States.ContainsKey("K2"));
    }

    [Fact]
    public void New_and_duplicated_paths_get_names_nothing_else_has()
    {
        var vm = new SwitchPathEditorViewModel(Unit());
        vm.DuplicatePathCommand.Execute(null);
        Assert.Equal("SRC-LOW 2", vm.Selected!.Name);
        Assert.Equal("K1_NO", vm.Selected.Summary);          // a duplicate has the relay positions
        vm.NewPathCommand.Execute(null);
        Assert.Equal("NEW-PATH", vm.Selected!.Name);
        Assert.Equal("no relay set", vm.Selected.Summary);
        vm.DeletePathCommand.Execute(null);
        Assert.Equal(2, vm.Paths.Count);
        Assert.Equal("", vm.Validate());
    }

    [Fact]
    public void A_map_that_cannot_be_saved_says_why()
    {
        var vm = new SwitchPathEditorViewModel(Unit());
        vm.NewPathCommand.Execute(null);
        vm.Selected!.Name = "src-low";                        // the same name, other case
        Assert.Contains("Two paths have the name", vm.Validate());

        vm = new SwitchPathEditorViewModel(Unit());
        vm.Relays[1].Register = "9";
        Assert.Contains("two hex digits", vm.Validate());
        vm.Relays[1].Register = "9e";
        vm.Relays[1].Bit = "8";
        Assert.Contains("the bit is 0 to 7", vm.Validate());
        vm.Relays[1].Bit = "2";
        Assert.Equal("", vm.Validate());
        Assert.Equal("9E", vm.Map.Relays[1].Register);        // written as it is on the wire
    }
}
