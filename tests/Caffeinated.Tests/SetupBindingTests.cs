using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

public class SetupBindingTests
{
    [Fact]
    public void DeviceProfile_round_trips_with_limits_and_quirks()
    {
        var p = new DeviceProfile
        {
            Name = "SIM-GEN", Class = DeviceClass.Generator, Mode = DeviceMode.Physical,
            TransportUri = "visa://GPIB0::30::INSTR",
            Limits = new SafetyLimits { MaxDriveDbm = 15, MinFrequencyHz = 9e3, MaxFrequencyHz = 3.3e9 },
            Quirks = { ["settleMs"] = "5", ["drainErrorQueueOnConnect"] = "true" }
        };
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-rt", Guid.NewGuid().ToString("n"));
        try
        {
            var path = Path.Combine(dir, "p.device.json");
            JsonStore.Save(path, p);
            var loaded = JsonStore.Load<DeviceProfile>(path);

            Assert.Equal("visa://GPIB0::30::INSTR", loaded.TransportUri);
            Assert.Equal(DeviceMode.Physical, loaded.Mode);
            Assert.Equal(15, loaded.Limits.MaxDriveDbm);
            Assert.True(loaded.DrainErrorQueueOnConnect);
            Assert.Equal(5, loaded.SettleMs);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void HardwareSetup_round_trips_and_preserves_hash()
    {
        var s = new HardwareSetup
        {
            Name = "SIM", GeneratorProfileId = "g1", PowerMeterProfileId = "m1",
            Elements = { new PathElement { Name = "AMP", Role = PathRole.Amplifier, MaxPowerW = 500 } }
        };
        var hash = s.ContentHash();
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-rt", Guid.NewGuid().ToString("n"));
        try
        {
            var path = Path.Combine(dir, "s.setup.json");
            JsonStore.Save(path, s);
            var loaded = JsonStore.Load<HardwareSetup>(path);
            Assert.Equal(hash, loaded.ContentHash()); // the hash is stable through a save and a load (the cal binding depends on this)
            Assert.Equal(500, loaded.Elements[0].MaxPowerW);
        }
        finally { Directory.Delete(dir, true); }
    }

    private static DeviceProfile Dev(DeviceClass cls, string id) =>
        new() { Id = id, Name = id, Class = cls };

    [Fact]
    public void Fully_bound_setup_reports_no_issues()
    {
        var devices = new[] { Dev(DeviceClass.Generator, "g1"), Dev(DeviceClass.PowerMeter, "m1") };
        var setup = new HardwareSetup
        {
            GeneratorProfileId = "g1",
            PowerMeterProfileId = "m1",
            ForwardChannel = 1,
            ReflectedChannel = 2
        };
        Assert.True(setup.IsBound(devices));
        Assert.Empty(setup.BindingIssues(devices));
    }

    [Fact]
    public void Imported_setup_with_only_role_names_is_unbound()
    {
        // what the EMC32 importer produces: role hints, no device IDs
        var setup = new HardwareSetup
        {
            Elements = { new PathElement { Name = "Generator", Role = PathRole.Source } }
        };
        var issues = setup.BindingIssues(Array.Empty<DeviceProfile>());
        Assert.Contains("No generator bound", issues);
        Assert.Contains("No power meter bound", issues);
        Assert.False(setup.IsBound(Array.Empty<DeviceProfile>()));
    }

    [Fact]
    public void Wrong_device_class_does_not_satisfy_a_role()
    {
        var devices = new[] { Dev(DeviceClass.Amplifier, "g1"), Dev(DeviceClass.PowerMeter, "m1") };
        var setup = new HardwareSetup { GeneratorProfileId = "g1", PowerMeterProfileId = "m1" };
        Assert.Contains("No generator bound", setup.BindingIssues(devices)); // g1 is an amp, not a generator
    }

    [Fact]
    public void Identical_forward_and_reflected_channels_flagged()
    {
        var devices = new[] { Dev(DeviceClass.Generator, "g1"), Dev(DeviceClass.PowerMeter, "m1") };
        var setup = new HardwareSetup
        {
            GeneratorProfileId = "g1",
            PowerMeterProfileId = "m1",
            ForwardChannel = 1,
            ReflectedChannel = 1
        };
        Assert.Contains("Forward and reflected channels are the same", setup.BindingIssues(devices));
    }
}
