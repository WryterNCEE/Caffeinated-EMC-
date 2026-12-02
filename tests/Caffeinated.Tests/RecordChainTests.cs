using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The record chained into the audit log, and amendments that add and do not change
/// (ISO/IEC 17025 7.5.2, 7.11.3).
/// </summary>
public class RecordChainTests
{
    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));

    private static async Task<(TestWorld World, SweepPlan Plan, TestSession Session)> RunOne()
    {
        var world = new TestWorld();
        var plan = world.BuildPlan();
        var session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20))
            .RunAsync(plan, new TestSession { Operator = "AB", WindowsAccount = "labtech@BENCH-PC" });
        return (world, plan, session);
    }

    [Fact]
    public async Task Closing_a_record_logs_its_manifest_and_verify_cross_checks_it()
    {
        var (_, plan, session) = await RunOne();
        var root = TempRoot();
        try
        {
            var audit = new AuditLog(Path.Combine(root, AuditLog.FileName));
            var dir = SessionExport.Write(session, root, plan.Snapshot);
            audit.Record("session.closed", session.Id, Path.Combine(dir, SessionIntegrity.ManifestName));

            var ok = SessionIntegrity.Verify(dir, audit);
            Assert.True(ok.Ok, ok.Describe());
            Assert.True(ok.AuditMatches);
            Assert.Contains("matches the audit log", ok.Describe());

            // A person edits a file AND writes the manifest again: the folder verifies by itself, but the audit log disagrees.
            File.AppendAllText(Path.Combine(dir, "points.csv"), "80000001,V,seg,-10,1,1,0,Pass,NotMonitored,\n");
            SessionIntegrity.WriteManifest(dir);
            Assert.True(SessionIntegrity.Verify(dir).Ok);
            var chained = SessionIntegrity.Verify(dir, audit);
            Assert.False(chained.Ok);
            Assert.False(chained.AuditMatches);
            Assert.Contains("DIFFERS FROM THE AUDIT LOG", chained.Describe());

            // a record that the audit log never saw: verified by itself, and the result tells this
            var other = SessionExport.Write(new TestSession { Id = "S-OTHER", Operator = "t" }, root);
            var r = SessionIntegrity.Verify(other, audit);
            Assert.True(r.Ok, r.Describe());
            Assert.Null(r.AuditMatches);
            Assert.Contains("no audit-log entry", r.Describe());
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task A_note_is_appended_never_edited_and_the_record_stays_verifiable()
    {
        var (world, plan, session) = await RunOne();
        var root = TempRoot();
        try
        {
            var audit = new AuditLog(Path.Combine(root, AuditLog.FileName));
            var dir = SessionExport.Write(session, root, plan.Snapshot);
            var closed = audit.Record("session.closed", session.Id, Path.Combine(dir, SessionIntegrity.ManifestName));
            var pointsBefore = AuditLog.HashOf(Path.Combine(dir, "points.csv"));
            var sessionBefore = AuditLog.HashOf(Path.Combine(dir, "session.json"));
            var reportBefore = AuditLog.HashOf(Path.Combine(dir, "report.html"));

            SessionAmendments.AddNote(dir, "AB", "Cable to the EUT was reseated before the 88 MHz point", audit);

            Assert.Equal(pointsBefore, AuditLog.HashOf(Path.Combine(dir, "points.csv")));     // the original data is not changed
            Assert.Equal(sessionBefore, AuditLog.HashOf(Path.Combine(dir, "session.json")));
            var notes = SessionAmendments.ReadNotes(dir);
            Assert.Single(notes);
            Assert.Equal("AB", notes[0].Who);
            // the report issued at close is kept as it was (17025 7.5.2); the note is in a numbered amendment (R-8)
            Assert.Equal(reportBefore, AuditLog.HashOf(Path.Combine(dir, "report.html")));
            Assert.Equal(Path.Combine(dir, SessionReport.AmendmentName(1)), SessionReport.LatestIn(dir));
            var report = File.ReadAllText(SessionReport.LatestIn(dir));
            Assert.Contains("amendment 1", report);
            Assert.Contains("Notes added after the run", report);
            Assert.Contains("Cable to the EUT was reseated", report);
            Assert.Contains("AB (Windows account labtech@BENCH-PC)", report);                // the operator and the account

            var v = SessionIntegrity.Verify(dir, audit);
            Assert.True(v.Ok, v.Describe());
            Assert.True(v.AuditMatches);
            var entries = audit.Read();
            Assert.Equal("session.amended", entries[^1].Action);
            Assert.Equal(closed.After, entries[^1].Before);                                // the manifest hashes chain
            Assert.Contains("Cable to the EUT", entries[^1].Detail);

            // the snapshot reads back — the record can be repeated from itself
            var snap = SessionSnapshotFiles.Load(Path.Combine(dir, "snapshot"));
            Assert.NotNull(snap);
            Assert.Equal(world.Template.Name, snap!.Template.Name);
            Assert.Single(snap.CalTables);
            Assert.Equal(world.Cal.Points.Count, snap.CalTables[0].Points.Count);

            Assert.Throws<ArgumentException>(() => SessionAmendments.AddNote(dir, "AB", "   "));
        }
        finally { Directory.Delete(root, true); }
    }
}
