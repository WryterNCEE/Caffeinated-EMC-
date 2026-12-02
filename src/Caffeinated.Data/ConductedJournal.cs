using System.Text.RegularExpressions;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// The write-ahead journal of a conducted run. It contains the record's own files (conducted.json, a CSV per line,
/// finals.csv — no report, no manifest). The run writes them again into
/// <c>Results\Conducted\&lt;run id&gt;.conducted-journal\</c> at the start, after the scan of each line and after
/// each final. Thus, after a crash or a power cut during the run, the measured data is on the disk. At
/// the next start, <see cref="RecoverAll"/> makes a record from a journal if its record was never written. It closes that
/// record with "session.recovered", and the outcome of the run says that the run did not complete. A journal beside a
/// record that was written (the close got as far as the manifest) is only removed: the record is never written again.
/// This is the same idea as the radiated journal (<see cref="SessionJournal"/>). It is a folder because the traces
/// are large and already have their own file form.
/// </summary>
public static class ConductedJournal
{
    public const string Suffix = ".conducted-journal";

    public static string Folder(string conductedRoot, ConductedRun run) => Path.Combine(conductedRoot, run.Id + Suffix);

    /// <summary>Writes the full run in its current state (every file is atomic). The run calls this on its own thread, so nothing is written in a half-changed state.</summary>
    public static void Write(string conductedRoot, ConductedRun run)
    {
        var dir = Folder(conductedRoot, run);
        Directory.CreateDirectory(dir);
        ConductedRecords.WriteFiles(dir, run, report: false);
    }

    /// <summary>The journal is not necessary now: the record is written and logged. If something holds the folder for a moment, the next start finds the folder again and only removes it.</summary>
    public static void Remove(string conductedRoot, ConductedRun run)
    {
        try { Directory.Delete(Folder(conductedRoot, run), recursive: true); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    /// <param name="Recovered">The records that were rebuilt from a journal (the run did not complete) and closed with "session.recovered".</param>
    /// <param name="Unreadable">The journals that stay in their location because a record could not be made from them: the folder name and the reason.</param>
    public sealed record Recovery(IReadOnlyList<SessionClose.Result> Recovered, IReadOnlyList<string> Unreadable);

    /// <summary>
    /// At startup: every journal under <paramref name="conductedRoot"/> becomes a record, logged and anchored the same
    /// as any other record. The exception is a journal for which a record with the same run id is already there (then
    /// the journal is removed). A run that never ended gets the outcome "recovered" and a warning. The warning tells
    /// which settings the run possibly left on the receiver.
    /// </summary>
    public static Recovery RecoverAll(string conductedRoot, AuditLog audit, string anchorFolder)
    {
        var recovered = new List<SessionClose.Result>();
        var unreadable = new List<string>();
        if (!Directory.Exists(conductedRoot)) return new Recovery(recovered, unreadable);
        foreach (var journal in Directory.EnumerateDirectories(conductedRoot, "*" + Suffix))
        {
            var name = Path.GetFileName(journal);
            try
            {
                var id = name[..^Suffix.Length];
                if (RecordExists(conductedRoot, id))
                {
                    try { Directory.Delete(journal, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
                    continue;
                }
                var run = ConductedRecords.Load(journal);
                var lastWrite = File.GetLastWriteTime(Path.Combine(journal, ConductedRecords.RunFileName));
                if (run.Outcome.Length == 0 || run.EndedAt is null)
                {
                    run.Outcome = "recovered";
                    run.OutcomeDetail = $"Caffeinated EMC stopped before the run ended ({run.Lines.Count} line(s) scanned, {run.Finals.Count} final(s) measured); rebuilt from its journal, last written {lastWrite:yyyy-MM-dd HH:mm:ss}";
                    run.EndedAt ??= new DateTimeOffset(lastWrite);
                }
                run.Warnings.Add("This record was rebuilt from the run's journal at Caffeinated EMC's next start: the run did not finish and its close never ran, " +
                                 "so the receiver's own corrections, RF input, coupling, External Gain, auto align and final detectors were NOT put back by it — check them at the MXE before the next measurement.");
                var dir = ConductedRecords.SaveTo(conductedRoot, run);
                recovered.Add(SessionClose.CloseRecord(dir, SessionIntegrity.IdOf(dir), audit, anchorFolder,
                    ConductedRecords.CloseDetail(run) + " — rebuilt from its write-ahead journal: the run did not finish cleanly", "session.recovered"));
                try { Directory.Delete(journal, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Text.Json.JsonException or InvalidDataException or FormatException)
            {
                unreadable.Add($"{name}: {ex.Message}");
            }
        }
        return new Recovery(recovered, unreadable);
    }

    /// <summary>A record under <paramref name="conductedRoot"/> that has <paramref name="runId"/> in its conducted.json: the close got as far as the write of that record.</summary>
    private static bool RecordExists(string conductedRoot, string runId)
    {
        var idLine = new Regex("\"Id\"\\s*:\\s*\"" + Regex.Escape(runId) + "\"");
        foreach (var dir in Directory.EnumerateDirectories(conductedRoot))
        {
            if (dir.EndsWith(Suffix, StringComparison.Ordinal)) continue;
            var json = Path.Combine(dir, ConductedRecords.RunFileName);
            if (!File.Exists(json) || !File.Exists(Path.Combine(dir, SessionIntegrity.ManifestName))) continue;
            string text;
            try { text = File.ReadAllText(json); } catch (IOException) { continue; }
            if (idLine.IsMatch(text)) return true;
        }
        return false;
    }
}
