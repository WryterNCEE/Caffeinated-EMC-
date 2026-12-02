using System.Globalization;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// Amendments to a record (ISO/IEC 17025 7.5.2): the program can ADD a note to a session after the
/// run — the program never changes anything that it recorded during the run. notes.log gets one
/// line (UTC, who, text). The program KEEPS the report issued at close (report.html) and writes a
/// new numbered report (report-amendment-NN.html) from the unchanged session.json, snapshot/ and
/// notes.log — it retains the original file and the amended file, as 7.5.2 asks. The program writes
/// the manifest again for the full folder. The audit log records the amendment with the hash of the
/// manifest before and after, and --verify does a check of that.
/// </summary>
public static class SessionAmendments
{
    public const string NotesName = "notes.log";

    public static SessionNote AddNote(string sessionDir, string who, string text, AuditLog? audit = null, string? anchorDir = null)
    {
        text = (text ?? "").Trim();
        if (text.Length == 0) throw new ArgumentException("A note must have text.", nameof(text));
        return Append(sessionDir, new SessionNote(DateTimeOffset.UtcNow, who, text), audit, anchorDir, $"note by {who}: {text}");
    }

    /// <summary>
    /// A person did a check of the record (ISO/IEC 17025 7.5.1: the identity of the person who does
    /// the check of the data and results, and the time). This is an amendment the same as a note — kind
    /// "review". Thus it has a date and a name, it is in the audit log and the anchor, and the report
    /// issued at close stays as it was.
    /// </summary>
    public static SessionNote AddReview(string sessionDir, string reviewer, string comment, AuditLog? audit = null, string? anchorDir = null)
    {
        reviewer = (reviewer ?? "").Trim();
        if (reviewer.Length == 0) throw new ArgumentException("A review must have the name of the reviewer.", nameof(reviewer));
        comment = (comment ?? "").Trim();
        return Append(sessionDir, new SessionNote(DateTimeOffset.UtcNow, reviewer, comment.Length > 0 ? comment : "reviewed", SessionNote.ReviewKind),
            audit, anchorDir, $"reviewed by {reviewer}" + (comment.Length > 0 ? $": {comment}" : ""));
    }

    private static SessionNote Append(string sessionDir, SessionNote note, AuditLog? audit, string? anchorDir, string detail)
    {
        if (!File.Exists(Path.Combine(sessionDir, "session.json"))
            && !EmissionsRecords.IsRecord(sessionDir) && !ConductedRecords.IsRecord(sessionDir))
            throw new ArgumentException($"This folder is not a record folder (it has no session.json, {EmissionsRecords.RunFileName} or {ConductedRecords.RunFileName}): {sessionDir}", nameof(sessionDir));

        // An amendment makes a new list of the folder in its manifest. It is possible that a folder does
        // not agree with its manifest now — a file edited, removed or added after the close. After the
        // amendment, that folder would look verified, and the amendment would say "nothing recorded
        // during the run changed" about data that did change. Thus the program verifies the record first,
        // and adds nothing to a record that fails.
        var state = SessionIntegrity.Verify(sessionDir, audit);
        if (!state.Ok && !state.NoManifest)
            throw new InvalidOperationException(
                $"this record does not verify, thus the program adds nothing to it ({state.Describe()}). Do not change the folder. Find the cause first.");

        var id = SessionIntegrity.RecordIdOf(sessionDir);
        var manifestPath = Path.Combine(sessionDir, SessionIntegrity.ManifestName);
        var before = AuditLog.HashOf(manifestPath);
        // the program makes the report before it writes anything: a record that it cannot read back also
        // gets no note, and not a note and a manifest that does not agree now
        var report = ComposeAmendment(sessionDir, ReadNotes(sessionDir).Append(note).ToList());
        // a record for which the audit log has nothing (from before the log, or from a different PC): its
        // manifest in its current state goes in first. Without that line, the amendment started the chain of
        // the record from a hash that nothing logged — the chain looked broken, and the record could never
        // get a second note
        if (audit is not null && before is not null &&
            !audit.Read().Any(e => e.Subject == id && SessionIntegrity.RecordActions.Contains(e.Action)))
        {
            audit.Record(SessionIntegrity.AdoptedAction, id, manifestPath, null,
                "first seen by this audit log, at its first amendment: the manifest as it stood before the amendment");
            if (!string.IsNullOrWhiteSpace(anchorDir))
            {
                try { RecordAnchors.Write(anchorDir, id, SessionIntegrity.AdoptedAction, before); }
                catch (Exception ex) { audit.Record("session.anchor-failed", id, null, null, ex.Message); }
            }
        }
        DurableFile.Append(Path.Combine(sessionDir, NotesName), note.ToLine() + "\n");
        if (report is { } r) DurableFile.WriteAllText(r.Path, r.Html, Encoding.UTF8);
        SessionIntegrity.WriteManifest(sessionDir);
        audit?.Record("session.amended", id, manifestPath, before, detail);
        // and the new manifest hash goes off this PC, if the lab has an anchor folder. A share that is
        // down does not undo the note: the failure goes in the audit log
        if (!string.IsNullOrWhiteSpace(anchorDir))
        {
            try { RecordAnchors.Write(anchorDir, id, "session.amended", AuditLog.HashOf(manifestPath) ?? "-"); }
            catch (Exception ex) { audit?.Record("session.anchor-failed", id, null, null, ex.Message); }
        }
        return note;
    }

    public static IReadOnlyList<SessionNote> ReadNotes(string sessionDir)
    {
        var path = Path.Combine(sessionDir, NotesName);
        return File.Exists(path)
            ? File.ReadLines(path).Select(SessionNote.Parse).OfType<SessionNote>().ToList()
            : Array.Empty<SessionNote>();
    }

    /// <summary>
    /// The next numbered amendment of the report, from session.json, snapshot/ and notes.log (none of
    /// these change). report.html and every earlier amendment stay as they were. Returns its path.
    /// </summary>
    public static string? WriteAmendedReport(string sessionDir)
    {
        if (ComposeAmendment(sessionDir, ReadNotes(sessionDir)) is not { } report) return null;
        DurableFile.WriteAllText(report.Path, report.Html, Encoding.UTF8);
        return report.Path;
    }

    /// <summary>The next amendment of the report with these notes, made but not written. Null if the folder has no record.</summary>
    private static (string Path, string Html)? ComposeAmendment(string sessionDir, IReadOnlyList<SessionNote> notes)
    {
        var number = NextAmendmentNumber(sessionDir);
        var path = Path.Combine(sessionDir, SessionReport.AmendmentName(number));
        // a radiated-emissions record: run.json and the CSVs of its scans, made again with the notes
        if (EmissionsRecords.IsRecord(sessionDir))
            return (path, EmissionsReport.Html(EmissionsRecords.Load(sessionDir), notes, number));
        // a conducted-emissions record: conducted.json and the CSVs of its lines, made again with the notes
        if (ConductedRecords.IsRecord(sessionDir))
            return (path, ConductedReport.Html(ConductedRecords.Load(sessionDir), notes, number));
        var sessionPath = Path.Combine(sessionDir, "session.json");
        if (!File.Exists(sessionPath)) return null;
        var session = JsonStore.Load<TestSession>(sessionPath);
        var snapshot = SessionSnapshotFiles.Load(Path.Combine(sessionDir, "snapshot"));
        return (path, SessionReport.Html(session, snapshot, notes, number));
    }

    /// <summary>
    /// One more than the highest amendment in the folder — never a count. If an earlier amendment is
    /// missing, a count would name a file that exists, and the write would replace an issued report.
    /// </summary>
    public static int NextAmendmentNumber(string sessionDir)
    {
        var highest = 0;
        foreach (var file in Directory.EnumerateFiles(sessionDir, "report-amendment-*.html"))
        {
            var digits = Path.GetFileNameWithoutExtension(file)["report-amendment-".Length..];
            if (int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out var n) && n > highest) highest = n;
        }
        return highest + 1;
    }
}

/// <summary>One addition after the run: when (UTC), who, the text, and its kind — a note, or a review (R-9).</summary>
public sealed record SessionNote(DateTimeOffset At, string Who, string Text, string Kind = SessionNote.NoteKind)
{
    public const string NoteKind = "note";
    public const string ReviewKind = "review";

    public bool IsReview => Kind == ReviewKind;

    public string ToLine() => string.Join('\t',
        At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture), Clean(Who), Clean(Text), Clean(Kind));

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    /// <summary>Reads a line. A line from before kinds existed (three fields) is a note.</summary>
    public static SessionNote? Parse(string line)
    {
        var f = line.Split('\t');
        if (f.Length < 3) return null;
        var kind = f.Length > 3 && f[3].Trim().Length > 0 ? f[3].Trim() : NoteKind;
        return DateTimeOffset.TryParse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)
            ? new SessionNote(at, f[1], f[2], kind) : null;
    }
}

/// <summary>Reads back the snapshot/ folder of a session — to make the report again, or to repeat a run from the record.</summary>
public static class SessionSnapshotFiles
{
    public static SessionSnapshot? Load(string snapshotDir)
    {
        var templatePath = Path.Combine(snapshotDir, "template.json");
        if (!File.Exists(templatePath)) return null;
        var s = new SessionSnapshot { Template = JsonStore.Load<TestTemplate>(templatePath) };
        foreach (var f in Files(snapshotDir, "setup-")) s.Setups.Add(JsonStore.Load<HardwareSetup>(f));
        foreach (var f in Files(snapshotDir, "cal-")) s.CalTables.Add(JsonStore.Load<CalTable>(f));
        foreach (var f in Files(snapshotDir, "device-")) s.Profiles.Add(JsonStore.Load<DeviceProfile>(f));
        foreach (var f in Files(snapshotDir, "correction-")) s.Corrections.Add(JsonStore.Load<CorrectionTable>(f));
        foreach (var f in Files(snapshotDir, "gain-")) s.GainReferences.Add(JsonStore.Load<GainReference>(f));
        foreach (var f in Files(snapshotDir, "uncertainty-")) s.UncertaintyBudgets.Add(JsonStore.Load<UncertaintyBudget>(f));
        foreach (var f in Files(snapshotDir, "method-")) s.CalibrationMethods.Add(JsonStore.Load<CalibrationMethod>(f));
        foreach (var f in Directory.EnumerateFiles(snapshotDir, SnapshotAttachments.UniformityPrefix + "*").OrderBy(f => f, StringComparer.Ordinal))
            s.Attachments[Path.GetFileName(f)] = File.ReadAllText(f);
        return s;
    }

    private static IEnumerable<string> Files(string dir, string prefix) =>
        Directory.EnumerateFiles(dir, prefix + "*.json").OrderBy(f => f, StringComparer.Ordinal);
}
