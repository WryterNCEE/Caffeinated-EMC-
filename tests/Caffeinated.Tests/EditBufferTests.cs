using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-6: an editor works on a copy. The object that runs and readiness use changes only when the
/// edit is committed, and then in place.
/// </summary>
public class EditBufferTests
{
    private static TestTemplate Template() => new()
    {
        Name = "T",
        TargetValue = 3,
        DwellSeconds = 1,
        Segments = { new BandSegment { StartHz = 80e6, StopHz = 1e9, StepPercent = 1, CalTableName = "CAL" } },
        Positions = { "Face 1 / H" }
    };

    [Fact]
    public void Edits_stay_in_the_copy_until_committed()
    {
        var live = Template();
        var buffer = new EditBuffer<TestTemplate>(live);
        Assert.False(buffer.IsDirty);
        Assert.NotSame(live, buffer.Copy);

        buffer.Copy.TargetValue = 10;
        buffer.Copy.Segments[0].CalTableName = "OTHER";
        buffer.Copy.Positions.Add("Face 2 / V");

        Assert.True(buffer.IsDirty);
        Assert.Equal(3, live.TargetValue);                 // the values that a run uses: the saved values
        Assert.Equal("CAL", live.Segments[0].CalTableName);
        Assert.Equal(2, live.Positions.Count);
    }

    [Fact]
    public void Commit_puts_the_saved_values_into_the_same_object_and_shares_nothing()
    {
        var live = Template();
        var segmentBefore = live.Segments;
        var buffer = new EditBuffer<TestTemplate>(live);
        buffer.Copy.Name = "T renamed";
        buffer.Copy.TargetValue = 10;
        buffer.Copy.Segments[0].StopHz = 2e9;

        buffer.Commit();

        Assert.Same(live, buffer.Live);                    // identity kept: every holder sees the save
        Assert.Equal("T renamed", live.Name);
        Assert.Equal(10, live.TargetValue);
        Assert.Equal(2e9, live.Segments[0].StopHz);
        Assert.NotSame(segmentBefore, live.Segments);      // a new list, not the list of the form
        Assert.False(buffer.IsDirty);

        // an edit after the save changes the form only
        buffer.Copy.Segments[0].StopHz = 3e9;
        Assert.Equal(2e9, live.Segments[0].StopHz);
        Assert.True(buffer.IsDirty);
    }

    [Fact]
    public void Discard_puts_the_form_back_to_what_is_saved()
    {
        var live = Template();
        var buffer = new EditBuffer<TestTemplate>(live);
        buffer.Copy.TargetValue = 99;

        buffer.Discard();

        Assert.Equal(3, buffer.Copy.TargetValue);
        Assert.False(buffer.IsDirty);
        Assert.NotSame(live, buffer.Copy);
    }

    [Fact]
    public void A_change_saved_elsewhere_is_followed_and_the_forms_own_edits_are_kept()
    {
        var unit = new DeviceProfile { Name = "TS-RSP", Class = DeviceClass.SwitchUnit, TransportUri = "virtual://tsrsp" };
        var buffer = new EditBuffer<DeviceProfile>(unit);

        // no edits pending: the form follows the saved object
        unit.SwitchMap = new SwitchUnitMap { Paths = { SwitchPath.Parse("SRC-LOW", "K1_NC") } };
        buffer.Rebase((live, copy) => throw new InvalidOperationException("nothing to fold"));
        Assert.Single(buffer.Copy.SwitchMap!.Paths);
        Assert.False(buffer.IsDirty);

        // edits pending: the outside change is included, the edit stays, and it is still not saved
        buffer.Copy.TransportUri = "visa://GPIB0::4::INSTR";
        unit.SwitchMap.Paths.Add(SwitchPath.Parse("SRC-HIGH", "K1_NO"));
        buffer.Rebase((live, copy) => copy.SwitchMap = ModelCopy.Clone(live.SwitchMap!));
        Assert.Equal(2, buffer.Copy.SwitchMap!.Paths.Count);
        Assert.Equal("visa://GPIB0::4::INSTR", buffer.Copy.TransportUri);
        Assert.True(buffer.IsDirty);
        Assert.Equal("virtual://tsrsp", unit.TransportUri);
    }

    [Fact]
    public void Into_copies_everything_each_edited_kind_saves()
    {
        var device = new DeviceProfile
        {
            Name = "SML03", Class = DeviceClass.Generator, Mode = DeviceMode.Physical, TransportUri = "visa://GPIB0::30::INSTR",
            Quirks = { ["pulseModulator"] = "true" }, Limits = new SafetyLimits { MaxDriveDbm = 0 }
        };
        var setup = new HardwareSetup
        {
            Name = "Radiated [80-1000 MHz]", GeneratorProfileId = "g", PowerMeterProfileId = "m",
            SwitchPaths = { "SRC-LOW" }, SwitchPathLinks = { ["gen-amp"] = "SRC-LOW" }
        };
        var template = Template();
        template.Margins = new SafetyMargins { ForwardToleranceDb = 0.5 };

        AssertCopied(device, new DeviceProfile());
        AssertCopied(setup, new HardwareSetup());
        AssertCopied(template, new TestTemplate());
    }

    private static void AssertCopied<T>(T source, T target) where T : class
    {
        ModelCopy.Into(source, target);
        Assert.Equal(JsonStore.Serialize(source), JsonStore.Serialize(target));
    }
}
