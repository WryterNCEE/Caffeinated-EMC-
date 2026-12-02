using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>Each change to the data of the lab writes a line: who, when, what, and the hash of the file before and after.</summary>
public class AuditLogTests
{
    [Fact]
    public void Changes_are_appended_with_who_when_and_the_hash_before_and_after()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var log = new AuditLog(Path.Combine(root, AuditLog.FileName));
            var file = Path.Combine(root, "X.template.json");

            var before = AuditLog.HashOf(file);
            Assert.Null(before);                                     // the file did not exist at this time
            File.WriteAllText(file, "{\"Name\":\"X\",\"Dwell\":1}");
            var created = log.Record("template.created", "X", file, before);
            Assert.Equal("-", created.Before);
            Assert.Equal(64, created.After.Length); // the full SHA-256 (R-10)

            File.WriteAllText(file, "{\"Name\":\"X\",\"Dwell\":2}");
            var saved = log.Record("template.saved", "X\tedited", file, created.After, "MARGINS LOOSENED: trip +6 dB");
            Assert.Equal(created.After, saved.Before);               // the chain links
            Assert.NotEqual(saved.Before, saved.After);

            File.Delete(file);
            var deleted = log.Record("template.deleted", "X", file, saved.After);
            Assert.Equal("-", deleted.After);

            var entries = log.Read();
            Assert.Equal(3, entries.Count);
            Assert.All(entries, e => Assert.Contains(Environment.UserName, e.Who));
            Assert.Equal("X edited", entries[1].Subject);            // a tab in a name cannot break the line
            Assert.Equal("MARGINS LOOSENED: trip +6 dB", entries[1].Detail);
            Assert.True(entries[0].At <= entries[1].At && entries[1].At <= entries[2].At);
            Assert.Equal(7, File.ReadLines(log.FilePath).First().Split('\t').Length);

            // append-only in practice: a second log object on the same file continues the file
            new AuditLog(log.FilePath).Record("device.saved", "SML03");
            Assert.Equal(4, log.Read().Count);
        }
        finally { Directory.Delete(root, true); }
    }
}
