using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>Roadmap R-2: no change to the lab's data is silent, and a record is archived, never deleted.</summary>
public class RecordKeepingTests
{
    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "caffeinated-records-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void An_audited_write_logs_created_then_saved_with_the_hashes_and_a_delete_logs_what_it_removed()
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var path = Path.Combine(root, "thing.json");

            var created = audit.Write(path, "thing", "T", () => File.WriteAllText(path, "one"));
            Assert.Equal("thing.created", created.Action);
            Assert.Equal("-", created.Before);
            var saved = audit.Write(path, "thing", "T", () => File.WriteAllText(path, "two"));
            Assert.Equal("thing.saved", saved.Action);
            Assert.Equal(created.After, saved.Before);
            Assert.NotEqual(saved.Before, saved.After);

            var deleted = audit.Delete(path, "thing", "T");
            Assert.NotNull(deleted);
            Assert.Equal(saved.After, deleted!.Before);
            Assert.False(File.Exists(path));
            Assert.Null(audit.Delete(path, "thing", "T")); // nothing there, nothing logged
            Assert.Equal(3, audit.Read().Count);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Method_and_budget_saves_are_logged()
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var method = new CalibrationMethod { Id = "lab-grid", Name = "Lab grid", Positions = CalibrationLayouts.Single("centre") };
            CalMethodLibrary.Save(data, method);
            CalMethodLibrary.Delete(data, method);
            UncertaintyLibrary.Save(data, new UncertaintyBudget { Id = "lab", Name = "Lab budget" });
            var actions = new AuditLog(data).Read().Select(e => e.Action).ToList();
            Assert.Equal(new[] { "calmethod.created", "calmethod.deleted", "uncertainty-budget.created" }, actions);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Archiving_a_session_moves_it_whole_logs_the_move_and_it_still_verifies()
    {
        var root = TempRoot();
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var session = new TestSession { Id = "S-ARCHIVE-1", Operator = "tester", Outcome = "completed" };
            var close = SessionClose.Close(session, null, data.Results, null, audit, "", "completed");
            var manifest = AuditLog.HashOf(Path.Combine(close.Folder, SessionIntegrity.ManifestName));

            var moved = SessionArchive.Archive(data, close.Folder, audit);

            Assert.False(Directory.Exists(close.Folder));
            Assert.Equal(Path.Combine(root, "Archive", "S-ARCHIVE-1"), moved);
            Assert.Equal(manifest, AuditLog.HashOf(Path.Combine(moved, SessionIntegrity.ManifestName))); // not changed
            var line = audit.Read().Last();
            Assert.Equal("session.archived", line.Action);
            Assert.Equal(manifest, line.Before);
            Assert.Equal(manifest, line.After);
            var check = SessionIntegrity.Verify(moved, audit);
            Assert.True(check.Ok, check.Describe());

            // the same id archived again keeps both: nothing is merged or replaced
            var again = SessionClose.Close(new TestSession { Id = "S-ARCHIVE-1", Operator = "tester", Outcome = "completed" }, null, data.Results, null, audit, "", "x");
            Assert.EndsWith("S-ARCHIVE-1-2", SessionArchive.Archive(data, again.Folder, audit));
        }
        finally { Directory.Delete(root, true); }
    }
}

/// <summary>Roadmap R-11: a write is complete or does not occur, it is on the disk when the call returns, and there is no shared temporary name.</summary>
public class DurableFileTests
{
    [Fact]
    public void A_write_replaces_the_file_whole_and_leaves_nothing_behind()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-durable").FullName;
        try
        {
            var path = Path.Combine(dir, "gen.device.json");
            DurableFile.WriteAllText(path, "{ \"v\": 1 }");
            DurableFile.WriteAllText(path, "{ \"v\": 2 }");
            Assert.Equal("{ \"v\": 2 }", File.ReadAllText(path));
            Assert.Equal(new[] { path }, Directory.GetFiles(dir)); // no temporary file stays
            Assert.Equal((byte)'{', File.ReadAllBytes(path)[0]);    // UTF-8 without a byte-order mark
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Two_writers_to_one_file_never_collide_on_a_temporary_name()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-durable").FullName;
        try
        {
            var path = Path.Combine(dir, "shared.json");
            var errors = new System.Collections.Concurrent.ConcurrentBag<Exception>();
            Parallel.For(0, 40, i =>
            {
                try { JsonStore.Save(path, new { i }); }
                catch (UnauthorizedAccessException) { /* Windows refuses a replace while a different replace holds the target: this is a retry, not corruption */ }
                catch (IOException ex) when (ex.HResult == unchecked((int)0x80070020)) { /* a sharing violation on the target, the same case */ }
                catch (Exception ex) { errors.Add(ex); }
            });
            Assert.Empty(errors);
            Assert.Contains("\"i\"", File.ReadAllText(path)); // one complete write won
            Assert.Equal(new[] { path }, Directory.GetFiles(dir));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_stray_temporary_file_from_a_crash_is_not_loaded_as_data()
    {
        var dir = Directory.CreateTempSubdirectory("caffeinated-durable").FullName;
        try
        {
            var data = new CaffeinatedDataLayout(dir);
            File.WriteAllText(Path.Combine(data.Devices, ".SML03.device.json.0123456789abcdef.tmp"), "{ half a file");
            Assert.Empty(LabStore.Load(data).Problems);
        }
        finally { Directory.Delete(dir, true); }
    }
}
