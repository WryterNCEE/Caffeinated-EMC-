using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;
using Caffeinated.SelfTest;

namespace Caffeinated.Tests;

/// <summary>
/// The record chain, from the 2026-10-05 review (ISO/IEC 17025 7.5.2, 7.11.3). An amendment must not
/// make an altered folder look verified. A missing manifest is not an old record if the audit log
/// knows more. A record is the id inside it and not the name of its folder. A close that a crash
/// interrupts never stays unlogged.
/// </summary>
public class RecordReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-review-" + Guid.NewGuid().ToString("N"));
    private readonly string _results;
    private readonly AuditLog _audit;

    public RecordReviewTests()
    {
        _results = Path.Combine(_root, "Results");
        _audit = new AuditLog(Path.Combine(_root, AuditLog.FileName));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Closed(string id)
    {
        var dir = SessionExport.Write(new TestSession { Id = id, Operator = "t" }, _results);
        _audit.Record("session.closed", id, Path.Combine(dir, SessionIntegrity.ManifestName));
        return dir;
    }

    private static string Manifest(string dir) => Path.Combine(dir, SessionIntegrity.ManifestName);

    // ── amendments ──

    [Fact]
    public void A_note_is_refused_on_a_record_altered_since_it_closed()
    {
        var dir = Closed("S-ALTERED");
        var manifestBefore = AuditLog.HashOf(Manifest(dir));
        // something edited a file after the close and did not change the manifest: verification shows it today
        File.AppendAllText(Path.Combine(dir, "points.csv"), "80000001,V,seg,-10,1,1,0,Pass,NotMonitored,\n");
        Assert.Contains("MODIFIED: points.csv", SessionIntegrity.Verify(dir, _audit).Describe());

        // and a note must not list the folder again and make it verify
        var ex = Assert.Throws<InvalidOperationException>(() => SessionAmendments.AddNote(dir, "t", "an innocent note", _audit));
        Assert.Contains("does not verify", ex.Message);
        Assert.Contains("points.csv", ex.Message);

        Assert.False(File.Exists(Path.Combine(dir, SessionAmendments.NotesName)));   // the program added nothing
        Assert.Equal(manifestBefore, AuditLog.HashOf(Manifest(dir)));                // the manifest is the one from the close
        Assert.DoesNotContain(_audit.Read(), e => e.Action == "session.amended");
        Assert.False(SessionIntegrity.Verify(dir, _audit).Ok);                       // and verification continues to show it
    }

    [Fact]
    public void A_note_is_refused_when_a_file_went_missing_or_was_added()
    {
        var gone = Closed("S-GONE");
        File.Delete(Path.Combine(gone, "events.log"));
        Assert.Throws<InvalidOperationException>(() => SessionAmendments.AddReview(gone, "lee", "checked", _audit));

        var added = Closed("S-ADDED");
        File.WriteAllText(Path.Combine(added, "extra.txt"), "slipped in");
        Assert.Throws<InvalidOperationException>(() => SessionAmendments.AddNote(added, "t", "note", _audit));
    }

    [Fact]
    public void The_next_amendment_is_one_past_the_highest_never_a_count()
    {
        var dir = Path.Combine(_root, "numbers");
        Directory.CreateDirectory(dir);
        Assert.Equal(1, SessionAmendments.NextAmendmentNumber(dir));
        // amendment 1 is not there (lost or moved): a count would say "2" and write over the amendment that is there
        File.WriteAllText(Path.Combine(dir, SessionReport.AmendmentName(2)), "issued");
        Assert.Equal(3, SessionAmendments.NextAmendmentNumber(dir));
    }

    // ── verification ──

    [Fact]
    public void A_deleted_manifest_fails_a_record_the_audit_log_knows()
    {
        var dir = Closed("S-NOMANIFEST");
        File.AppendAllText(Path.Combine(dir, "points.csv"), "edited\n");
        File.Delete(Manifest(dir));

        // alone, the folder cannot say more than "no manifest"
        Assert.True(SessionIntegrity.Verify(dir).NoManifest);

        // the audit log holds the manifest hash of this record: the record had a manifest
        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.False(r.Ok);
        Assert.False(r.NoManifest);
        Assert.False(r.AuditMatches);
        Assert.Contains(SessionIntegrity.ManifestName, r.Missing);
        Assert.Contains("HAD A MANIFEST", r.Describe());
    }

    [Fact]
    public void A_deleted_manifest_fails_a_record_the_anchor_knows()
    {
        var share = Path.Combine(_root, "share");
        var dir = SessionExport.Write(new TestSession { Id = "S-ANCHORED", Operator = "t" }, _results);
        RecordAnchors.Write(share, "S-ANCHORED", "session.closed", AuditLog.HashOf(Manifest(dir))!);
        File.Delete(Manifest(dir));

        var r = SessionIntegrity.Verify(dir, null, share);
        Assert.False(r.Ok);
        Assert.False(r.NoManifest);
        Assert.False(r.AnchorMatches);
        Assert.Contains("the anchor holds 1 hash(es)", r.AnchorNote);
    }

    [Fact]
    public void A_folder_with_no_manifest_and_no_history_is_still_an_older_record()
    {
        var dir = Path.Combine(_results, "S-OLD");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "session.json"), "{ \"Id\": \"S-OLD\" }");
        Closed("S-SOMETHING-ELSE");                                // the audit log exists, and knows other records

        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.True(r.NoManifest);
        Assert.Contains("from before integrity manifests", r.Describe());
    }

    [Fact]
    public void A_renamed_folder_is_checked_as_the_record_inside_it()
    {
        var dir = Closed("S-REAL");
        // the record is altered, its manifest is written again, and the folder has a new name, so that no audit line contains its name
        File.AppendAllText(Path.Combine(dir, "points.csv"), "tampered\n");
        SessionIntegrity.WriteManifest(dir);
        var renamed = Path.Combine(_results, "S-RENAMED");
        Directory.Move(dir, renamed);

        Assert.Equal("S-REAL", SessionIntegrity.RecordIdOf(renamed));
        var r = SessionIntegrity.Verify(renamed, _audit);
        Assert.False(r.Ok);
        Assert.Contains("DIFFERS FROM THE AUDIT LOG", r.AuditNote);
        Assert.Contains("the folder is named S-RENAMED; the record inside is S-REAL", r.Describe());
    }

    [Fact]
    public void A_record_the_audit_log_never_saw_is_marked_as_such()
    {
        Closed("S-KNOWN");
        var stranger = SessionExport.Write(new TestSession { Id = "S-STRANGER", Operator = "t" }, _results);

        var r = SessionIntegrity.Verify(stranger, _audit);
        Assert.True(r.Ok, r.Describe());                           // its files match its manifest
        Assert.True(r.NotInAuditLog);                              // and Verify checked only that
        Assert.False(SessionIntegrity.Verify(Path.Combine(_results, "S-KNOWN"), _audit).NotInAuditLog);
        Assert.False(SessionIntegrity.Verify(stranger).NotInAuditLog);   // Verify read no audit log: it claims nothing
    }

    [Fact]
    public void A_record_the_anchor_never_received_fails_and_names_the_logged_failure()
    {
        var share = Path.Combine(_root, "share");
        Directory.CreateDirectory(share);
        var dir = Closed("S-UNANCHORED");
        // the share was not available when the run closed: Caffeinated EMC logged that, and nothing got to the share
        _audit.Record("session.anchor-failed", "S-UNANCHORED", null, null, "the network path was not found");

        var r = SessionIntegrity.Verify(dir, _audit, share);
        Assert.False(r.Ok);
        Assert.False(r.AnchorMatches);
        Assert.Contains("NOT ANCHORED", r.AnchorNote);
        Assert.Contains("failed anchoring attempt", r.AnchorNote);
        Assert.Contains("the network path was not found", r.AnchorNote);

        // a record that closed before the lab had an anchor folder has no such line, and it does not fail because of that
        var before = Closed("S-BEFORE-ANCHORS");
        var ok = SessionIntegrity.Verify(before, _audit, share);
        Assert.True(ok.Ok, ok.Describe());
        Assert.Null(ok.AnchorMatches);
    }

    [Fact]
    public void Verify_checks_the_archive_and_fails_on_settings_it_could_not_read()
    {
        var data = new CaffeinatedDataLayout(_root);
        var kept = Closed("S-KEPT");
        var archived = SessionArchive.Archive(data, Closed("S-ARCHIVED"), _audit);
        var roots = new[] { data.Results, SessionArchive.ArchiveRoot(data) };
        Assert.Equal(0, SessionVerifyCommand.Run(data.Results, _audit, null, roots));

        // a record is altered in a location that the list does not show now
        File.AppendAllText(Path.Combine(archived, "points.csv"), "tampered\n");
        Assert.Equal(1, SessionVerifyCommand.Run(data.Results, _audit, null, roots));

        // one record alone is still one record
        Assert.Equal(0, SessionVerifyCommand.Run(kept, _audit));
        // an anchor folder with a name that nobody could read is not "no anchor folder"
        Assert.Equal(1, SessionVerifyCommand.Run(kept, _audit, null, null, "the file is not JSON"));
    }

    // ── closing and recovery ──

    private static async Task<(TestWorld World, SweepPlan Plan, TestSession Session, SessionJournal Journal)> RunJournalled(
        string results, string id, Action<TestWorld>? arrange = null, IMonitorChannel[]? monitors = null)
    {
        var world = new TestWorld();
        arrange?.Invoke(world);
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, string.Join(" | ", plan.Issues.Select(i => i.Message)));
        var session = new TestSession { Id = id, Operator = "t" };
        var journal = new SessionJournal(results, session, plan.Snapshot);
        var runner = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            EventSink = journal.OnEvent,
            PointSink = journal.OnPoint,
            ThresholdSink = journal.OnThreshold,
            HeaderSink = journal.OnHeader,
            Monitors = monitors ?? Array.Empty<IMonitorChannel>()
        });
        session = await runner.RunAsync(plan, session);
        return (world, plan, session, journal);
    }

    [Fact]
    public async Task A_close_that_could_not_be_logged_keeps_its_journal_and_is_logged_at_the_next_start()
    {
        var (_, plan, session, journal) = await RunJournalled(_results, "S-UNLOGGED");
        var journalPath = Path.Combine(_results, "S-UNLOGGED.journal.jsonl");

        // the program cannot write the audit log (its folder is a file): the close fails after the record is on the disk
        var blocker = Path.Combine(_root, "blocked");
        File.WriteAllText(blocker, "not a folder");
        var broken = new AuditLog(Path.Combine(blocker, AuditLog.FileName));
        Assert.ThrowsAny<IOException>(() => SessionClose.Close(session, plan.Snapshot, _results, journal, broken, "", "completed"));
        journal.Dispose();

        // the journal tells the next start that this record does not have its audit line yet
        Assert.True(File.Exists(journalPath));
        var dir = Path.Combine(_results, "S-UNLOGGED");
        Assert.True(File.Exists(Manifest(dir)));

        var startup = SessionClose.RecoverAtStartup(_results, _audit, "");
        Assert.Empty(startup.Recovered);                           // the program never writes a rebuilt record over this record
        Assert.Equal(dir, Assert.Single(startup.CloseCompleted).Folder);
        Assert.False(File.Exists(journalPath));
        var v = SessionIntegrity.Verify(dir, _audit);
        Assert.True(v.Ok, v.Describe());
        Assert.True(v.AuditMatches);
    }

    [Fact]
    public async Task A_recovered_record_whose_journal_outlived_it_is_not_logged_as_new_a_second_time()
    {
        var (_, _, _, journal) = await RunJournalled(_results, "S-TWICE");
        journal.Dispose();                                         // the crash: the journal stays
        var journalPath = Path.Combine(_results, "S-TWICE.journal.jsonl");
        var journalText = File.ReadAllText(journalPath);

        var first = SessionClose.RecoverAtStartup(_results, _audit, "");
        var dir = Assert.Single(first.Recovered).Folder;

        // the program could not delete the journal that time (a scanner held it): the next start finds it again
        File.WriteAllText(journalPath, journalText);
        var second = SessionClose.RecoverAtStartup(_results, _audit, "");
        Assert.Empty(second.Recovered);
        Assert.Empty(second.CloseCompleted);                       // the audit log already has it, as "session.recovered"
        Assert.False(File.Exists(journalPath));

        Assert.Single(_audit.Read(), e => e.Subject == "S-TWICE");
        var v = SessionIntegrity.Verify(dir, _audit);
        Assert.True(v.Ok, v.Describe());
    }

    /// <summary>An EUT that fails each time the simulated field is more than its trip level.</summary>
    private sealed class FieldTrip(VirtualBench bench, double tripVm) : IMonitorChannel
    {
        public string Name => "eut";
        public MonitorPolicy Policy => MonitorPolicy.FailPoint;
        public void Start() { }
        public ChannelSample Sample() => bench.FieldVm > tripVm
            ? new ChannelSample(EutVerdict.Fail, "upset")
            : new ChannelSample(EutVerdict.Ok, "fine");
        public void Dispose() { }
    }

    private static void WithThresholdSearch(TestWorld world)
    {
        world.Template.ThresholdSearchEnabled = true;
        world.Template.ThresholdStepDb = 1.0;
        world.Template.ThresholdFloorDb = 10.0;
    }

    [Fact]
    public async Task Thresholds_found_before_a_crash_are_in_the_recovered_record()
    {
        var world = new TestWorld();
        WithThresholdSearch(world);
        var plan = world.BuildPlan();
        var session = new TestSession { Id = "S-THRESH", Operator = "t" };
        var journal = new SessionJournal(_results, session, plan.Snapshot);
        session = await new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20), new PlaybackOptions
        {
            EventSink = journal.OnEvent, PointSink = journal.OnPoint, ThresholdSink = journal.OnThreshold, HeaderSink = journal.OnHeader,
            Monitors = new IMonitorChannel[] { new FieldTrip(world.Bench, 8.0) }
        }).RunAsync(plan, session);
        Assert.NotEmpty(session.Thresholds);
        journal.Dispose();                                         // the crash

        var dir = Assert.Single(SessionJournal.Recover(_results));
        var rebuilt = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
        Assert.Equal(session.Thresholds.Count, rebuilt.Thresholds.Count);
        Assert.Equal(session.Thresholds[0].EstimatedValue, rebuilt.Thresholds[0].EstimatedValue, 6);
        Assert.Contains("Susceptibility thresholds", File.ReadAllText(Path.Combine(dir, "report.html")));
    }

    [Fact]
    public async Task Journal_lines_that_cannot_be_read_are_counted_in_the_recovered_record()
    {
        var (_, _, session, journal) = await RunJournalled(_results, "S-TORN");
        journal.Dispose();
        var journalPath = Path.Combine(_results, "S-TORN.journal.jsonl");
        var lines = File.ReadAllLines(journalPath).ToList();
        var points = lines.Count(l => l.Contains("\"Kind\":\"point\""));
        Assert.True(points >= 2);
        // one point line is damaged in the middle, and the last line is torn (the write was in progress when the power went off)
        var victim = lines.FindIndex(l => l.Contains("\"Kind\":\"point\""));
        lines[victim] = lines[victim][..(lines[victim].Length / 2)];
        lines.Add("{\"Kind\":\"point\",\"Point\":{\"Frequ");
        File.WriteAllLines(journalPath, lines);

        var dir = Assert.Single(SessionJournal.Recover(_results));
        var rebuilt = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
        Assert.Equal(session.Points.Count - 1, rebuilt.Points.Count);
        var recovered = Assert.Single(rebuilt.Events, e => e.Type == "session.recovered-close"); // the run was complete; its close was not
        // the record tells about the damaged line; the torn last line is the expected one and the record does not count it
        Assert.Contains("1 journal line(s) could not be read and are NOT in this record", recovered.Detail);
    }

    [Fact]
    public async Task A_cleanly_torn_journal_says_nothing_about_lost_lines()
    {
        var (_, _, _, journal) = await RunJournalled(_results, "S-TAIL");
        journal.Dispose();
        var journalPath = Path.Combine(_results, "S-TAIL.journal.jsonl");
        File.AppendAllText(journalPath, "{\"Kind\":\"point\",\"Point\":{\"Frequ");

        var dir = Assert.Single(SessionJournal.Recover(_results));
        var recovered = Assert.Single(JsonStore.Load<TestSession>(Path.Combine(dir, "session.json")).Events, e => e.Type == "session.recovered-close");
        Assert.DoesNotContain("could not be read", recovered.Detail);
    }

    [Fact]
    public async Task A_journal_with_data_but_no_readable_header_is_kept_not_deleted()
    {
        var (_, _, _, journal) = await RunJournalled(_results, "S-HEADLESS");
        journal.Dispose();
        var journalPath = Path.Combine(_results, "S-HEADLESS.journal.jsonl");
        var lines = File.ReadAllLines(journalPath);
        lines[0] = lines[0][..20];                                 // the header line is damaged; all the points are there
        File.WriteAllLines(journalPath, lines);

        Assert.Empty(SessionJournal.Recover(_results));
        Assert.True(File.Exists(journalPath));                     // for a person to look at

        // a journal that never had more than a torn header is an empty run, and the recovery deletes it
        var empty = Path.Combine(_results, "S-EMPTY.journal.jsonl");
        File.WriteAllText(empty, "{\"Kind\":\"sess");
        Assert.Empty(SessionJournal.Recover(_results));
        Assert.False(File.Exists(empty));
    }

    [Fact]
    public void An_id_rewritten_inside_the_record_does_not_lead_away_from_what_was_logged_for_the_folder()
    {
        var dir = Closed("S-GENUINE");
        // the record is altered, the id inside is changed to one that the audit log never saw, and the manifest is written again to agree
        File.AppendAllText(Path.Combine(dir, "points.csv"), "tampered\n");
        var json = Path.Combine(dir, "session.json");
        File.WriteAllText(json, File.ReadAllText(json).Replace("S-GENUINE", "S-INVENTED"));
        SessionIntegrity.WriteManifest(dir);
        Assert.Equal("S-INVENTED", SessionIntegrity.RecordIdOf(dir));
        Assert.True(SessionIntegrity.Verify(dir).Ok);               // alone, the folder is consistent

        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.False(r.Ok);                                        // the audit log holds another manifest for the name of this folder
        Assert.Contains("THE AUDIT LOG HOLDS ANOTHER MANIFEST FOR S-GENUINE", r.Describe());
        Assert.Throws<InvalidOperationException>(() => SessionAmendments.AddNote(dir, "t", "note", _audit));

        // the same with the manifest deleted: not "an older record" — the log knows the name of the folder
        File.Delete(Manifest(dir));
        var gone = SessionIntegrity.Verify(dir, _audit);
        Assert.False(gone.Ok);
        Assert.False(gone.NoManifest);
        Assert.Throws<InvalidOperationException>(() => SessionAmendments.AddNote(dir, "t", "note", _audit));
        Assert.False(File.Exists(Manifest(dir)));                  // and no note wrote a new manifest for it
    }

    [Fact]
    public void A_record_the_audit_log_never_saw_is_adopted_at_its_first_note_and_takes_a_second()
    {
        Closed("S-KNOWN");
        // the record was made before the audit log, or it came from another PC
        var dir = SessionExport.Write(new TestSession { Id = "S-BROUGHT", Operator = "t" }, _results);

        SessionAmendments.AddNote(dir, "t", "first note", _audit);
        SessionAmendments.AddReview(dir, "lee", "checked", _audit);   // the program refused this before: the chain started at an amendment

        var actions = _audit.Read().Where(e => e.Subject == "S-BROUGHT").Select(e => e.Action).ToList();
        Assert.Equal(new[] { SessionIntegrity.AdoptedAction, "session.amended", "session.amended" }, actions);
        var v = SessionIntegrity.Verify(dir, _audit);
        Assert.True(v.Ok, v.Describe());
        Assert.True(v.AuditMatches);                               // its chain is correct from the adoption and after
        // and not before that: a note must never change a record that the log cannot vouch for into a plainly verified record
        Assert.True(v.NotInAuditLog);
        Assert.Contains("only since session.adopted", v.AuditNote);
        Assert.Equal(2, SessionAmendments.ReadNotes(dir).Count);
        // the log vouches for a record that it saw close, and for its notes
        var known = Path.Combine(_results, "S-KNOWN");
        SessionAmendments.AddNote(known, "t", "note", _audit);
        Assert.False(SessionIntegrity.Verify(known, _audit).NotInAuditLog);
    }

    [Fact]
    public void Records_from_before_the_audit_log_still_verify_once_archived()
    {
        var data = new CaffeinatedDataLayout(_root);
        Closed("S-KNOWN");                                         // the audit log exists

        // a record from before manifests: the archive step logs "-" → "-", and that is no evidence that the record had a manifest at any time
        var old = Path.Combine(data.Results, "S-ANCIENT");
        Directory.CreateDirectory(old);
        File.WriteAllText(Path.Combine(old, "session.json"), "{ \"Id\": \"S-ANCIENT\" }");
        var oldArchived = SessionArchive.Archive(data, old, _audit);
        var ancient = SessionIntegrity.Verify(oldArchived, _audit);
        Assert.True(ancient.NoManifest);                           // an older record, as before — not a failure

        // a record with a manifest, never logged at its close, then archived: its chain starts at the archive step
        var brought = SessionExport.Write(new TestSession { Id = "S-BROUGHT", Operator = "t" }, data.Results);
        var broughtArchived = SessionArchive.Archive(data, brought, _audit);
        var r = SessionIntegrity.Verify(broughtArchived, _audit);
        Assert.True(r.Ok, r.Describe());
        Assert.True(r.NotInAuditLog);                              // it agrees with its own manifest; the log does not vouch for it from its close
        Assert.Contains("only since session.archived", r.AuditNote);

        // and the full sweep, with Archive, does not fail on them
        Assert.Equal(0, SessionVerifyCommand.Run(data.Results, _audit, null, new[] { data.Results, SessionArchive.ArchiveRoot(data) }));

        // if it is altered after the archive step, it fails the same as any other record
        File.AppendAllText(Path.Combine(broughtArchived, "points.csv"), "tampered\n");
        SessionIntegrity.WriteManifest(broughtArchived);
        Assert.False(SessionIntegrity.Verify(broughtArchived, _audit).Ok);
    }

    [Fact]
    public void With_no_audit_log_at_all_a_record_is_not_shown_as_plainly_verified()
    {
        var dir = SessionExport.Write(new TestSession { Id = "S-NOLOG", Operator = "t" }, _results);
        var noLog = new AuditLog(Path.Combine(_root, "nowhere", AuditLog.FileName));

        var r = SessionIntegrity.Verify(dir, noLog);
        Assert.True(r.Ok, r.Describe());
        Assert.True(r.NotInAuditLog);                              // Verify compared it with its own manifest only
    }

    [Fact]
    public void A_folder_given_by_hand_is_verified_on_its_own()
    {
        var data = new CaffeinatedDataLayout(_root);
        var live = Closed("S-LIVE");
        File.AppendAllText(Path.Combine(live, "points.csv"), "tampered\n");
        var roots = new[] { data.Results, SessionArchive.ArchiveRoot(data) };
        Assert.Equal(1, SessionVerifyCommand.Run(data.Results, _audit, null, roots));

        // a copy of some records is in a different location: its verification does not include the live Results (and their failure)
        var elsewhere = Path.Combine(_root, "backup", "Results");
        SessionExport.Write(new TestSession { Id = "S-COPY", Operator = "t" }, elsewhere);
        Assert.Equal(0, SessionVerifyCommand.Run(elsewhere, _audit, null, roots));
        // and the program continues to take the root of the data folder as itself when it has a trailing separator
        Assert.Equal(1, SessionVerifyCommand.Run(data.Results + Path.DirectorySeparatorChar, _audit, null, roots));
    }

    // ── settings and files ──

    [Fact]
    public void Records_settings_that_cannot_be_read_say_so_and_are_not_written_over_unseen()
    {
        var data = new CaffeinatedDataLayout(_root);
        Assert.Null(RecordSettings.Load(data).LoadError);          // no file: the defaults, and nothing to report

        new RecordSettings { AnchorFolder = @"\\server\anchors" }.Save(data);
        var loaded = RecordSettings.Load(data);
        Assert.Null(loaded.LoadError);
        Assert.Equal(@"\\server\anchors", loaded.AnchorFolder);
        Assert.DoesNotContain("LoadError", File.ReadAllText(RecordSettings.PathIn(data)));

        // a manual edit with single backslashes: the file is not JSON now
        File.WriteAllText(RecordSettings.PathIn(data), "{ \"Schema\": 1, \"AnchorFolder\": \"\\\\server\\anchors\" }");
        var unreadable = RecordSettings.Load(data);
        Assert.NotNull(unreadable.LoadError);
        Assert.Equal("", unreadable.AnchorFolder);

        // a save on top of it keeps the old content, next to the new file
        unreadable.AnchorFolder = @"\\server\anchors2";
        unreadable.Save(data);
        Assert.Null(unreadable.LoadError);
        var kept = Assert.Single(Directory.GetFiles(_root, "records.settings.unreadable-*.json"));
        Assert.Contains("server", File.ReadAllText(kept));
        Assert.Equal(@"\\server\anchors2", RecordSettings.Load(data).AnchorFolder);
    }

    [Fact]
    public void Events_log_keeps_one_event_to_a_line()
    {
        var session = new TestSession { Id = "S-LINES", Operator = "t" };
        session.Log("gen.error", "-222,\"Data out of range\"\r\n2026-01-01T00:00:00.000+00:00\trf.off.verified\tforged");
        session.Log("note", "tab\there");

        var lines = SessionExport.EventsLog(session).Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);                             // the header and the two events
        Assert.All(lines.Skip(1), l => Assert.Equal(3, l.TrimEnd('\r').Split('\t').Length));
        Assert.Contains("forged", lines[1]);                       // the log dropped nothing, it only made the text flat
    }
}
