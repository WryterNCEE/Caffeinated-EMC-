using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-10: the audit lines and the anchor lines contain the full SHA-256. The verification checks
/// the full chain of the logged hashes of a record (the continuity in the audit log, and the anchor
/// that holds the same chain). It reports a damaged audit log and does not read it as "no entry".
/// It also reports anchored records that are missing.
/// </summary>
public class AnchorChainTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-chain-" + Guid.NewGuid().ToString("N"));
    private readonly string _share;
    private readonly AuditLog _audit;

    public AnchorChainTests()
    {
        _share = Path.Combine(_root, "share");
        _audit = new AuditLog(Path.Combine(_root, AuditLog.FileName));
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string Closed(string id, bool anchor = true)
    {
        var dir = SessionExport.Write(new TestSession { Id = id, Operator = "t" }, Path.Combine(_root, "Results"));
        var entry = _audit.Record("session.closed", id, Path.Combine(dir, SessionIntegrity.ManifestName));
        if (anchor) RecordAnchors.Write(_share, id, "session.closed", entry.After);
        return dir;
    }

    private static string Manifest(string dir) => Path.Combine(dir, SessionIntegrity.ManifestName);

    private static void Tamper(string dir)
    {
        File.AppendAllText(Path.Combine(dir, "points.csv"), "tampered\n");
        SessionIntegrity.WriteManifest(dir);
    }

    [Fact]
    public void Audit_and_anchor_lines_carry_the_full_sha256()
    {
        var dir = Closed("S-FULL");
        var hash = AuditLog.HashOf(Manifest(dir))!;
        Assert.Equal(64, hash.Length);
        Assert.Equal(hash, _audit.Read().Single().After);
        Assert.Equal(hash, RecordAnchors.LastHash(_share, "S-FULL"));
    }

    [Fact]
    public void A_short_hash_from_an_earlier_version_still_verifies()
    {
        var dir = SessionExport.Write(new TestSession { Id = "S-OLD", Operator = "t" }, Path.Combine(_root, "Results"));
        var full = AuditLog.HashOf(Manifest(dir))!;
        // an audit line and an anchor line in the form that 0.x wrote: the first 16 digits
        File.AppendAllText(_audit.FilePath, new AuditEntry(DateTimeOffset.UtcNow, "t@pc", "session.closed", "S-OLD", "-", full[..16], "").ToLine() + "\n");
        RecordAnchors.Write(_share, "S-OLD", "session.closed", full[..16]);

        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.True(r.Ok, r.Describe());
        Assert.True(r.AuditMatches);
        Assert.True(r.AnchorMatches);

        Assert.True(AuditLog.SameHash(full, full[..16]));
        Assert.False(AuditLog.SameHash(full, full[..15]));       // only the 16-digit form is valid
        Assert.False(AuditLog.SameHash(full, "-"));
        Assert.True(AuditLog.SameHash("-", "-"));
    }

    [Fact]
    public void Archiving_an_altered_folder_breaks_the_audit_chain()
    {
        var data = new CaffeinatedDataLayout(_root);
        var dir = Closed("S-ARCH", anchor: false);
        Tamper(dir);                                              // changed after the close, and the manifest written again
        var archived = SessionArchive.Archive(data, dir, _audit); // the archive line logs the changed hash as "after"

        // the last logged hash now IS the changed manifest; the chain still shows the break
        var r = SessionIntegrity.Verify(archived, _audit);
        Assert.False(r.Ok);
        Assert.Contains("AUDIT CHAIN BROKEN", r.AuditNote);
        Assert.Contains("the folder changed in between", r.AuditNote);
    }

    [Fact]
    public void A_later_event_logged_as_if_the_record_were_new_breaks_the_chain()
    {
        var dir = Closed("S-FORGE", anchor: false);
        Tamper(dir);
        _audit.Record("session.amended", "S-FORGE", Manifest(dir), null, "forged, with no hash before");

        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.False(r.Ok);
        Assert.Contains("as if the record were new", r.AuditNote);
    }

    [Fact]
    public void An_amended_record_verifies_along_its_whole_chain()
    {
        var dir = Closed("S-AMEND");
        SessionAmendments.AddNote(dir, "t", "one", _audit, _share);
        SessionAmendments.AddNote(dir, "t", "two", _audit, _share);

        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.True(r.Ok, r.Describe());
        Assert.Contains("3 logged event(s)", r.AuditNote);
        Assert.Contains("3 anchored hash(es)", r.AnchorNote);
    }

    [Fact]
    public void An_audit_hash_the_anchor_never_received_fails_and_names_the_logged_failure()
    {
        var dir = Closed("S-GAP");
        // the share is "down" for the amendment: the anchor path is a file, thus the anchor write
        // fails. The program still writes the note, and the audit log records the failed anchoring
        var down = Path.Combine(_root, "share-down");
        File.WriteAllText(down, "not a folder");
        SessionAmendments.AddNote(dir, "t", "while the share was down", _audit, down);
        Assert.Contains(_audit.Read(), e => e.Subject == "S-GAP" && e.Action == "session.anchor-failed");

        // the anchor on the real share has only the close
        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.False(r.Ok);
        Assert.False(r.AnchorMatches);
        Assert.Contains("DIFFERS FROM THE ANCHOR", r.AnchorNote);
        Assert.Contains("failed anchoring attempt", r.AnchorNote);
    }

    [Fact]
    public void A_rewritten_audit_history_shows_against_the_anchor()
    {
        var dir = Closed("S-HIST");
        SessionAmendments.AddNote(dir, "t", "genuine note", _audit, _share);

        // a person writes the audit log again without the close line: the anchor still has it
        var lines = File.ReadAllLines(_audit.FilePath).Where(l => !l.Contains("session.closed")).ToArray();
        File.WriteAllLines(_audit.FilePath, lines);
        // the amendment now starts the chain of the record from a manifest that no event logged: the
        // audit log alone shows the gap, and the anchor shows which event is missing
        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.False(r.Ok);
        Assert.Contains("lacks the event that wrote it", r.AuditNote);
        Assert.Contains("ANCHOR NOT IN THE AUDIT LOG", r.AnchorNote);
    }

    [Fact]
    public void An_anchor_line_the_audit_log_lacks_is_reported()
    {
        var dir = Closed("S-EXTRA");
        var close = _audit.Read().Single().After;
        // the anchor has an extra hash between the close and now (an amendment whose audit line was removed)
        RecordAnchors.Write(_share, "S-EXTRA", "session.amended", new string('a', 64));
        RecordAnchors.Write(_share, "S-EXTRA", "session.amended", close);

        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.False(r.Ok);
        Assert.Contains("AUDIT LOG MISSING ENTRIES", r.AnchorNote);
    }

    [Fact]
    public void Audit_events_before_the_anchor_folder_existed_are_counted_not_failed()
    {
        var dir = Closed("S-LATE", anchor: false);                 // closed before the lab set an anchor folder
        SessionAmendments.AddNote(dir, "t", "after the anchor folder was set", _audit, _share);

        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.True(r.Ok, r.Describe());
        Assert.Contains("1 earlier audit event(s) predate the anchor", r.AnchorNote);
    }

    [Fact]
    public void A_damaged_audit_line_for_the_record_fails_it_rather_than_reading_as_no_entry()
    {
        var dir = Closed("S-DMG", anchor: false);
        // the only line for the record, cut short (a crash during the append, or an edit)
        var line = File.ReadAllLines(_audit.FilePath).Single();
        File.WriteAllText(_audit.FilePath, line[..(line.IndexOf("session.closed", StringComparison.Ordinal) + 24)] + "\n");

        var contents = _audit.ReadChecked();
        Assert.Empty(contents.Entries);
        Assert.Single(contents.Damaged);
        Assert.Equal(1, contents.Damaged[0].Number);

        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.False(r.Ok);
        Assert.Contains("AUDIT LOG DAMAGED: line 1", r.AuditNote);
    }

    [Fact]
    public void A_damaged_line_about_something_else_is_reported_but_does_not_fail_the_record()
    {
        var dir = Closed("S-FINE", anchor: false);
        File.AppendAllText(_audit.FilePath, "2026-09-23T10:00:00Z\tt@pc\ttemplate.saved\tX\tnot-a-hash\n");

        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.True(r.Ok, r.Describe());
        Assert.Contains("1 unreadable line(s) about other items: line 2", r.AuditNote);
    }

    [Fact]
    public void No_readable_entry_with_damage_in_the_log_is_not_read_as_no_entry()
    {
        var dir = SessionExport.Write(new TestSession { Id = "S-UNK", Operator = "t" }, Path.Combine(_root, "Results"));
        File.WriteAllText(_audit.FilePath, "garbage that was once a line\n");

        var r = SessionIntegrity.Verify(dir, _audit);
        Assert.False(r.Ok);
        Assert.Contains("NO READABLE AUDIT ENTRY", r.AuditNote);
    }

    [Fact]
    public void A_damaged_anchor_file_fails_the_record()
    {
        var dir = Closed("S-ADMG");
        File.AppendAllText(RecordAnchors.AnchorPath(_share, "S-ADMG"), "half a line\n");

        var r = SessionIntegrity.Verify(dir, _audit, _share);
        Assert.False(r.Ok);
        Assert.Contains("ANCHOR FILE DAMAGED: line 2", r.AnchorNote);
    }

    [Fact]
    public void Anchored_records_in_neither_Results_nor_Archive_are_listed()
    {
        var kept = Closed("S-KEPT");
        var gone = Closed("S-GONE");
        Directory.Delete(gone, true);

        var missing = SessionIntegrity.AnchoredButMissing(_share, Path.Combine(_root, "Results"), Path.Combine(_root, "Archive"));
        Assert.Equal(new[] { "S-GONE" }, missing);
        Assert.True(Directory.Exists(kept));
    }

    [Fact]
    public void The_audit_log_can_be_read_while_it_is_being_appended()
    {
        Closed("S-READ", anchor: false);
        using var writer = new FileStream(_audit.FilePath, FileMode.Append, FileAccess.Write, FileShare.Read);
        Assert.Single(_audit.Read()); // the read opens the file while the writer still holds it
    }
}
