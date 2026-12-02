using Caffeinated.Core;

namespace Caffeinated.Tests;

/// <summary>The program does not delete a device in use from its setups and their calibrations; a setup delete says which items lose their setup.</summary>
public class DeviceUseTests
{
    private static DeviceProfile Gen(string name) => new() { Name = name, Class = DeviceClass.Generator };
    private static DeviceProfile Amp(string name) => new() { Name = name, Class = DeviceClass.Amplifier };

    [Fact]
    public void A_device_bound_anywhere_in_a_setup_counts_as_used()
    {
        var gen = Gen("SML03");
        var amp = Amp("150W1000M3");
        var spare = Gen("SMB100A");
        var setup = new HardwareSetup { Name = "low band", GeneratorProfileId = gen.Id, Elements = { new PathElement { Name = "amp", Role = PathRole.Amplifier, DeviceProfileId = amp.Id } } };
        Assert.True(DeviceUse.Uses(setup, gen.Id));
        Assert.True(DeviceUse.Uses(setup, amp.Id));
        Assert.False(DeviceUse.Uses(setup, spare.Id));
        Assert.False(DeviceUse.Uses(setup, ""));
    }

    [Fact]
    public void A_used_device_is_refused_with_the_setups_and_what_was_recorded_on_them()
    {
        var gen = Gen("SML03");
        var a = new HardwareSetup { Name = "low band", GeneratorProfileId = gen.Id };
        var b = new HardwareSetup { Name = "high band", GeneratorProfileId = gen.Id };
        var other = new HardwareSetup { Name = "unrelated", GeneratorProfileId = "x" };
        var cals = new[] { new CalTable { Name = "ufc March", SetupHash = a.ContentHash() }, new CalTable { Name = "stray", SetupHash = "nope" } };
        var refs = new[] { new GainReference { Name = "ref 1", SetupHash = b.ContentHash() } };

        var why = DeviceUse.WhyNotDeletable(gen, new[] { a, b, other }, cals, refs)!;
        Assert.Contains("'SML03' is bound in 2 hardware setup(s): high band, low band", why);
        Assert.Contains("1 calibration table(s) and 1 gain reference(s)", why);
        Assert.Contains("Unbind the device", why);

        Assert.Null(DeviceUse.WhyNotDeletable(Gen("spare"), new[] { a, b, other }, cals, refs));
    }

    [Fact]
    public void A_setup_delete_warns_about_the_tables_recorded_on_it_and_is_silent_otherwise()
    {
        var setup = new HardwareSetup { Name = "low band", GeneratorProfileId = "g" };
        var cals = new[] { new CalTable { Name = "ufc March", SetupHash = setup.ContentHash() } };
        var warning = DeviceUse.SetupDeleteWarning(setup, cals, Array.Empty<GainReference>())!;
        Assert.Contains("1 calibration table(s) and 0 gain reference(s)", warning);
        Assert.Contains("ufc March", warning);
        Assert.Null(DeviceUse.SetupDeleteWarning(new HardwareSetup { Name = "fresh", GeneratorProfileId = "h" }, cals, Array.Empty<GainReference>()));
    }
}
