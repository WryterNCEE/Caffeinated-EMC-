using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>Roadmap R-3 and A-1: ids bind, names display, a rename never leaves two files, and one bad file never stops the load.</summary>
public class IdentityTests
{
    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "caffeinated-identity-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_rename_replaces_the_old_file_logs_it_and_the_next_start_loads_one_profile()
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var p = new DeviceProfile { Name = "SML03", Class = DeviceClass.Generator };
            LabStore.SaveNamed(data.Devices, ".device.json", "device", p.Id, p.Name, p, audit);

            p.Name = "SML03 bench";
            LabStore.SaveNamed(data.Devices, ".device.json", "device", p.Id, p.Name, p, audit);

            Assert.Equal(new[] { "SML03 bench.device.json" }, Directory.GetFiles(data.Devices).Select(Path.GetFileName));
            Assert.Contains(audit.Read(), e => e.Action == "device.renamed" && e.Detail.Contains("SML03.device.json"));
            var loaded = LabStore.Load(data);
            Assert.Equal(p.Id, Assert.Single(loaded.Devices).Id);
            Assert.Empty(loaded.Problems);
        }
        finally { Directory.Delete(root, true); }
    }

    [Theory]
    [InlineData("NRVD", "NRVD")]
    [InlineData("NRVD", "nrvd")]        // one file on a case-insensitive disk
    [InlineData("Amp A/B", "Amp A_B")]  // one file after the name is made safe
    public void A_name_another_object_uses_is_refused_and_nothing_is_overwritten(string first, string second)
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var a = new DeviceProfile { Name = first };
            var path = LabStore.SaveNamed(data.Devices, ".device.json", "device", a.Id, a.Name, a, audit);
            var before = AuditLog.HashOf(path);

            var b = new DeviceProfile { Name = second };
            var ex = Assert.Throws<LabStore.NameTakenException>(() =>
                LabStore.SaveNamed(data.Devices, ".device.json", "device", b.Id, b.Name, b, audit));
            Assert.Contains("already called", ex.Message);
            Assert.Equal(before, AuditLog.HashOf(path));
            Assert.Equal(a.Id, Assert.Single(LabStore.Load(data).Devices).Id);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void An_unreadable_file_or_a_second_file_for_one_id_is_reported_and_the_rest_loads()
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var gen = new DeviceProfile { Name = "Gen" };
            // An older Caffeinated EMC left this after a rename: the same id with two names, and the file with
            // the new name is newer.
            JsonStore.Save(Path.Combine(data.Devices, "Gen old.device.json"), new DeviceProfile { Id = gen.Id, Name = "Gen old" });
            File.SetLastWriteTimeUtc(Path.Combine(data.Devices, "Gen old.device.json"), DateTime.UtcNow.AddHours(-1));
            JsonStore.Save(Path.Combine(data.Devices, "Gen.device.json"), gen);
            File.WriteAllText(Path.Combine(data.Devices, "broken.device.json"), "{ this is not json");
            JsonStore.Save(Path.Combine(data.Devices, "Meter.device.json"), new DeviceProfile { Name = "Meter" });
            File.WriteAllText(Path.Combine(data.Templates, "half.template.json"), "");

            var loaded = LabStore.Load(data);

            Assert.Equal(new[] { "Gen", "Meter" }, loaded.Devices.Select(d => d.Name).OrderBy(n => n));
            Assert.Contains(loaded.Problems, p => p.File.EndsWith("Gen old.device.json") && p.Reason.Contains("same id"));
            Assert.Contains(loaded.Problems, p => p.File.EndsWith("broken.device.json") && p.Reason.Contains("cannot be read"));
            Assert.Contains(loaded.Problems, p => p.File.EndsWith("half.template.json"));
            Assert.True(File.Exists(Path.Combine(data.Devices, "Gen old.device.json"))); // not changed, never deleted
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Two_cal_tables_claiming_one_name_load_as_one_with_the_other_reported()
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            JsonStore.Save(Path.Combine(data.Tables, "a.cal.json"), new CalTable { Name = "LIVE" });
            File.SetLastWriteTimeUtc(Path.Combine(data.Tables, "a.cal.json"), DateTime.UtcNow.AddHours(-1));
            JsonStore.Save(Path.Combine(data.Tables, "b.cal.json"), new CalTable { Name = "LIVE", ProbeSerial = "newer" });
            var loaded = LabStore.Load(data);
            Assert.Equal("newer", Assert.Single(loaded.Cals).ProbeSerial);
            Assert.Single(loaded.Problems);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Unique_names_number_upwards_and_respect_safe_file_names()
    {
        Assert.Equal("New setup", LabStore.UniqueName("New setup", Array.Empty<string>()));
        Assert.Equal("New setup 3", LabStore.UniqueName("New setup", new[] { "New setup", "new setup 2" }));
        Assert.Equal("A/B 2", LabStore.UniqueName("A/B", new[] { "A_B" }));
    }
}

/// <summary>Roadmap R-5: the program refuses a file from a newer Caffeinated EMC and does not change it; every file tells who wrote it.</summary>
public class SchemaPolicyTests
{
    [Fact]
    public void A_file_from_a_newer_CaffeinatedEMC_is_refused_left_untouched_and_older_files_load()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-schema").FullName;
        try
        {
            var data = new CaffeinatedDataLayout(dir);
            var newer = Path.Combine(data.Devices, "Future.device.json");
            File.WriteAllText(newer, """{ "Schema": 99, "SavedBy": "9.0.0", "Id": "f", "Name": "Future" }""");
            var before = File.ReadAllText(newer);
            File.WriteAllText(Path.Combine(data.Devices, "Old.device.json"), """{ "Id": "o", "Name": "Old" }"""); // no schema: the first version

            var loaded = LabStore.Load(data);

            Assert.Equal("Old", Assert.Single(loaded.Devices).Name);
            var problem = Assert.Single(loaded.Problems);
            Assert.Contains("schema 99", problem.Reason);
            Assert.Contains("saved by Caffeinated EMC 9.0.0", problem.Reason);
            Assert.Equal(before, File.ReadAllText(newer));
            Assert.Throws<SchemaTooNewException>(() => JsonStore.Load<DeviceProfile>(newer));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Every_saved_file_records_the_version_that_wrote_it_and_still_loads()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-schema").FullName;
        try
        {
            var path = Path.Combine(dir, "t.template.json");
            JsonStore.Save(path, new TestTemplate { Name = "T" });
            using (var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(path)))
                Assert.Equal(SoftwareIdentity.Version, doc.RootElement.GetProperty(JsonStore.SavedByField).GetString());
            Assert.Equal("T", JsonStore.Load<TestTemplate>(path).Name);
        }
        finally { Directory.Delete(dir, true); }
    }
}
