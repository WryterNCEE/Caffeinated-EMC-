using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// How a run becomes a record, in one place and in one sequence: write the folder (its manifest
/// last), log the manifest hash, complete the journal, copy the hash to the anchor. The sequence
/// is important. The program never makes a second, "recovered" record from a journal that is
/// adjacent to a folder with its manifest (<see cref="SessionJournal.RecoverAll"/>): that journal
/// marks a close that a crash interrupted, and startup writes the audit line if it is missing. Thus
/// the program removes the journal only after the audit line is on the disk. When the program
/// deleted the journal before the audit line, a power cut between the two steps left a record that
/// the audit log never knew, and nothing after that to say so.
/// </summary>
public static class SessionClose
{
    /// <param name="AnchorError">The reason for the failure of the anchor copy, if it failed (the program still writes the record and its audit line).</param>
    public sealed record Result(string Folder, AuditEntry Closed, string? AnchorError);

    /// <summary>Closes a run: export, journal complete, audit, anchor.</summary>
    public static Result Close(TestSession session, SessionSnapshot? snapshot, string resultsRoot, SessionJournal? journal,
                               AuditLog audit, string anchorFolder, string detail)
    {
        var dir = SessionExport.Write(session, resultsRoot, snapshot);
        var entry = audit.Record("session.closed", session.Id, Path.Combine(dir, SessionIntegrity.ManifestName), null, detail);
        journal?.Complete(); // the record exists and is logged: the journal is not necessary now
        return Anchor(dir, session.Id, entry, audit, anchorFolder);
    }

    /// <summary>
    /// Closes a record that a different writer already put on the disk with its manifest (an emissions run). It gets
    /// the same audit line and anchor copy as a radiated close, so that Verify treats it the same as all
    /// other records.
    /// </summary>
    public static Result CloseRecord(string dir, string recordId, AuditLog audit, string anchorFolder, string detail, string action = "session.closed") =>
        LogAndAnchor(dir, recordId, action, audit, anchorFolder, detail);

    private static Result LogAndAnchor(string dir, string sessionId, string action, AuditLog audit, string anchorFolder, string detail) =>
        Anchor(dir, sessionId, audit.Record(action, sessionId, Path.Combine(dir, SessionIntegrity.ManifestName), null, detail), audit, anchorFolder);

    private static Result Anchor(string dir, string sessionId, AuditEntry entry, AuditLog audit, string anchorFolder)
    {
        string? anchorError = null;
        if (anchorFolder.Length > 0)
        {
            try { RecordAnchors.Write(anchorFolder, sessionId, entry.Action, entry.After); }
            catch (Exception ex)
            {
                anchorError = ex.Message;
                audit.Record("session.anchor-failed", sessionId, null, null, ex.Message);
            }
        }
        return new Result(dir, entry, anchorError);
    }

    private static void RemoveJournal(string path)
    {
        // a scanner can hold it for a moment: the program finds it again at the next start, and removes it only then
        try { File.Delete(path); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <summary>What startup found: records built again from journals, and records with a close that a crash interrupted.</summary>
    public sealed record Startup(IReadOnlyList<Result> Recovered, IReadOnlyList<Result> CloseCompleted, IReadOnlyList<string> AnchorErrors)
    {
        /// <summary>Journals from which the program could not make a record and which stay in Results: the file name and the reason.</summary>
        public IReadOnlyList<string> UnreadableJournals { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// At startup, before the program builds the results tree: every journal from a run that did not
    /// complete becomes a record, logged and anchored the same as all other records
    /// ("session.recovered"). If the record of a journal was already written, the program only deletes
    /// the journal — it never writes the record again. If the crash occurred before the audit line of
    /// that record, the program writes the line now ("session.closed", and the line says so).
    /// </summary>
    public static Startup RecoverAtStartup(string resultsRoot, AuditLog audit, string anchorFolder)
    {
        // the journal of a record that is already written stays until its audit line is on the disk (below).
        // When the program removed it first, a start with an audit log that was still not writable left the
        // record permanently without a log line
        var outcome = SessionJournal.RecoverAll(resultsRoot, keepJournalsOfWrittenRecords: true);
        // the journal of a conducted run is a folder of the files of the record (Results\Conducted\<id>.conducted-journal).
        // A journal that never became a record becomes a record now, logged "session.recovered", and the outcome of the
        // run says so
        var conducted = ConductedJournal.RecoverAll(Path.Combine(resultsRoot, ConductedRecords.FolderName), audit, anchorFolder);
        // the program does not log again a record that the audit log already has — closed, recovered at an earlier
        // start, or with a note added after that. A second line "as if new" would break the chain of the record
        var logged = audit.Read().Where(e => SessionIntegrity.RecordActions.Contains(e.Action)).Select(e => e.Subject).ToHashSet(StringComparer.Ordinal);
        var recovered = outcome.Recovered
            .Select(dir => LogAndAnchor(dir, Path.GetFileName(dir), "session.recovered", audit, anchorFolder,
                "rebuilt from its write-ahead journal: the run did not finish cleanly"))
            .ToList();
        var completed = outcome.AlreadyExported
            .Where(dir => !logged.Contains(Path.GetFileName(dir)))
            .Select(dir => LogAndAnchor(dir, Path.GetFileName(dir), "session.closed", audit, anchorFolder,
                "logged at startup: the run's record was written, then Caffeinated EMC stopped before logging it; the record is unchanged"))
            .ToList();
        // logged (now, or before): the journals are not necessary now
        foreach (var dir in outcome.AlreadyExported) RemoveJournal(Path.Combine(resultsRoot, Path.GetFileName(dir) + ".journal.jsonl"));
        recovered.AddRange(conducted.Recovered);
        var errors = recovered.Concat(completed).Where(r => r.AnchorError is not null).Select(r => $"{Path.GetFileName(r.Folder)}: {r.AnchorError}").ToList();
        return new Startup(recovered, completed, errors) { UnreadableJournals = outcome.Unreadable.Concat(conducted.Unreadable).ToList() };
    }
}
