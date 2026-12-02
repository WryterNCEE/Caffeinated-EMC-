using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class JournalTests
{
    private static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), "caffeinated-journal-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public async Task Crash_mid_run_recovers_everything_journaled()
    {
        var root = TempRoot();
        try
        {
            var world = new TestWorld();
            var plan = world.BuildPlan();
            var session = new TestSession { Id = "S-CRASH-01", Operator = "tester" };

            var journal = new SessionJournal(root, session);
            var runner = new PlaybackRunner(
                world.NewGenerator(), world.NewMeter(), world.Setup,
                new Watchdog(maxReflectedW: 20),
                new PlaybackOptions
                {
                    EventSink = journal.OnEvent,
                    PointSink = journal.OnPoint
                });
            session = await runner.RunAsync(plan, session);

            // Simulate the crash: the writer closes WITHOUT Complete — the journal file remains.
            journal.Dispose();
            Assert.True(File.Exists(Path.Combine(root, "S-CRASH-01.journal.jsonl")));

            var recovered = SessionJournal.Recover(root);

            var dir = Assert.Single(recovered);
            var rebuilt = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
            Assert.Equal("S-CRASH-01", rebuilt.Id);
            Assert.Equal(session.Points.Count, rebuilt.Points.Count);   // no point lost
            // The runner wrote run.end: the run completed, and only its close did not. The record keeps the outcome
            // of the run and tells what was rebuilt (fifth pass, 2026-11-02).
            Assert.Equal(session.Outcome, rebuilt.Outcome);
            Assert.Contains(rebuilt.Events, e => e.Type == "session.recovered-close" && e.Detail.Contains("its close did not"));
            Assert.Contains(rebuilt.Events, e => e.Type == "run.start"); // the recovery kept the journaled events
            Assert.True(File.Exists(Path.Combine(dir, "report.html")));  // full export, report included
            Assert.False(File.Exists(Path.Combine(root, "S-CRASH-01.journal.jsonl"))); // consumed
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Clean_finish_leaves_no_journal_and_recovery_finds_nothing()
    {
        var root = TempRoot();
        try
        {
            var session = new TestSession { Id = "S-CLEAN-01" };
            var journal = new SessionJournal(root, session);
            journal.OnEvent(new SessionEvent(DateTimeOffset.UtcNow, "run.start", "x"));
            journal.Complete();

            Assert.False(File.Exists(Path.Combine(root, "S-CLEAN-01.journal.jsonl")));
            Assert.Empty(SessionJournal.Recover(root));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Torn_final_line_is_tolerated()
    {
        var root = TempRoot();
        try
        {
            var session = new TestSession { Id = "S-TORN-01" };
            var journal = new SessionJournal(root, session);
            journal.OnPoint(new PointResult(80e6, "V", "seg", -10, 35, 34.9, 0.4, PointVerdict.Pass));
            journal.Dispose();

            // a power failure during a write leaves a truncated last line
            var path = Path.Combine(root, "S-TORN-01.journal.jsonl");
            File.AppendAllText(path, "{\"Kind\":\"point\",\"Point\":{\"Frequen");

            var dir = Assert.Single(SessionJournal.Recover(root));
            var rebuilt = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
            Assert.Single(rebuilt.Points); // the recovery kept the complete point and dropped the torn point
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    // ── roadmap R-1: a finished record is never rewritten by recovery ──

    [Fact]
    public void A_crash_after_the_record_is_written_leaves_it_untouched_and_logs_the_close()
    {
        var root = TempRoot();
        try
        {
            var results = Path.Combine(root, "Results");
            var audit = new AuditLog(Path.Combine(root, "audit.log"));
            var session = new TestSession { Id = "S-AFTER-EXPORT", Operator = "tester", Outcome = "completed" };
            var journal = new SessionJournal(results, session);
            journal.OnPoint(new PointResult(80e6, "V", "seg", -10, 35, 34.9, 0.4, PointVerdict.Pass));
            session.Points.Add(new PointResult(80e6, "V", "seg", -10, 35, 34.9, 0.4, PointVerdict.Pass));
            // The old sequence: the program writes the record, then Caffeinated EMC crashes before it completes the journal.
            var dir = SessionExport.Write(session, results);
            journal.Dispose();
            var manifestBefore = AuditLog.HashOf(Path.Combine(dir, SessionIntegrity.ManifestName));

            var startup = SessionClose.RecoverAtStartup(results, audit, "");

            Assert.Empty(startup.Recovered);                                   // nothing rebuilt
            Assert.Equal(dir, Assert.Single(startup.CloseCompleted).Folder);   // the missing audit line is written now
            Assert.Equal(manifestBefore, AuditLog.HashOf(Path.Combine(dir, SessionIntegrity.ManifestName))); // record unchanged
            Assert.Equal("completed", JsonStore.Load<TestSession>(Path.Combine(dir, "session.json")).Outcome);
            Assert.False(File.Exists(Path.Combine(results, "S-AFTER-EXPORT.journal.jsonl")));
            var line = Assert.Single(audit.Read(), e => e.Action == "session.closed");
            Assert.Equal(manifestBefore, line.After);
            Assert.True(SessionIntegrity.Verify(dir, audit).Ok, SessionIntegrity.Verify(dir, audit).Describe());

            // A second start finds no more work, and never logs the close two times.
            var again = SessionClose.RecoverAtStartup(results, audit, "");
            Assert.Empty(again.Recovered);
            Assert.Empty(again.CloseCompleted);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void The_close_sequence_completes_the_journal_before_it_logs_and_a_crash_mid_run_is_logged_as_recovered()
    {
        var root = TempRoot();
        try
        {
            var results = Path.Combine(root, "Results");
            var audit = new AuditLog(Path.Combine(root, "audit.log"));
            var anchor = Path.Combine(root, "anchor");
            Directory.CreateDirectory(anchor);

            var done = new TestSession { Id = "S-DONE", Operator = "tester", Outcome = "completed" };
            var journal = new SessionJournal(results, done);
            var close = SessionClose.Close(done, null, results, journal, audit, anchor, "completed, 0 points");
            Assert.False(File.Exists(Path.Combine(results, "S-DONE.journal.jsonl")));
            Assert.Null(close.AnchorError);
            Assert.Equal(close.Closed.After, RecordAnchors.LastHash(anchor, "S-DONE"));

            var crashed = new TestSession { Id = "S-CRASHED", Operator = "tester" };
            var j2 = new SessionJournal(results, crashed);
            j2.OnEvent(new SessionEvent(DateTimeOffset.UtcNow, "run.start", "x"));
            j2.Dispose();
            var startup = SessionClose.RecoverAtStartup(results, audit, anchor);
            var rebuilt = Assert.Single(startup.Recovered);
            Assert.Equal("session.recovered", rebuilt.Closed.Action);
            Assert.Equal(rebuilt.Closed.After, RecordAnchors.LastHash(anchor, "S-CRASHED"));
            Assert.Empty(startup.CloseCompleted); // its close logged S-DONE
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
