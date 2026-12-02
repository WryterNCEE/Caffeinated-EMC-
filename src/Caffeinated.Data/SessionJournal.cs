using System.Text.Json;
using System.Text.Json.Serialization;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// Crash-safe write-ahead journal (§8.1): during a run, the journal appends every event and
/// point (one JSON line each, flushed) to Results/&lt;id&gt;.journal.jsonl. A clean
/// completion exports the session folder and deletes the journal. After a crash or power cut,
/// the journal stays, and <see cref="Recover"/> makes a session folder from it at the next
/// startup — the record loses at most the point that was in progress.
/// </summary>
public sealed class SessionJournal : IDisposable
{
    private static readonly JsonSerializerOptions LineOptions = new()
    {
        WriteIndented = false, // one record for each line — that is the purpose
        Converters = { new JsonStringEnumConverter() }
    };

    private sealed record Line(string Kind, TestSession? Session = null, SessionEvent? Event = null, PointResult? Point = null,
                               SessionSnapshot? Snapshot = null, ThresholdResult? Threshold = null);

    private readonly object _gate = new();
    private readonly string _path;
    private StreamWriter? _writer;

    /// <param name="snapshot">What the run uses (template, setups, cal tables, …). The journal also contains it, so that a
    /// record built again after a crash has its snapshot/ the same as all other records (R-9).</param>
    public SessionJournal(string resultsRoot, TestSession session, SessionSnapshot? snapshot = null)
    {
        Directory.CreateDirectory(resultsRoot);
        _path = Path.Combine(resultsRoot, $"{session.Id}.journal.jsonl");
        // write-through: every line is on the DISK before the next instrument step, not only in
        // the cache of Windows — a power cut is the exact purpose of this file (R-11)
        _writer = new StreamWriter(new FileStream(_path, FileMode.Create, FileAccess.Write, FileShare.Read, 4096, FileOptions.WriteThrough))
        {
            AutoFlush = true
        };
        Append(new Line("session", Session: session)); // header: identity/meta before any data
        if (snapshot is not null) Append(new Line("snapshot", Snapshot: snapshot));
    }

    /// <summary>
    /// The header as the runner completed it after the instruments answered: start time, setup
    /// hash, the accepted readiness notes, the instrument manifest. Recovery uses these four.
    /// </summary>
    public void OnHeader(TestSession session) => Append(new Line("header", Session: new TestSession
    {
        Id = session.Id,
        StartedAt = session.StartedAt,
        SetupHash = session.SetupHash,
        PlanIssues = session.PlanIssues.ToList(),
        InstrumentManifest = session.InstrumentManifest.ToList()
    }));

    public void OnEvent(SessionEvent e) => Append(new Line("event", Event: e));
    public void OnPoint(PointResult p) => Append(new Line("point", Point: p));

    /// <summary>A threshold that the search found: it is a result itself, so that a recovered record also has its table.</summary>
    public void OnThreshold(ThresholdResult t) => Append(new Line("threshold", Threshold: t));

    /// <summary>
    /// The reason that the journal could not write a line, for the first line that failed (the disk
    /// became full, the share dropped), or null. The journal listens to the run: a write that fails
    /// must not throw into the run — that would cut the exit path of the run between the stop command
    /// and its read-back. The run continues, and the close of the record says that its journal had a gap.
    /// </summary>
    public string? Failure { get; private set; }

    private void Append(Line line)
    {
        lock (_gate)
        {
            try { _writer?.WriteLine(JsonSerializer.Serialize(line, LineOptions)); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ObjectDisposedException)
            {
                Failure ??= $"{ex.GetType().Name}: {ex.Message}";
            }
        }
    }

    /// <summary>Clean completion: the session folder was written, and the journal is not necessary now.</summary>
    public void Complete()
    {
        lock (_gate)
        {
            _writer?.Dispose();
            _writer = null;
            File.Delete(_path);
        }
    }

    public void Dispose()
    {
        lock (_gate) { _writer?.Dispose(); _writer = null; } // the journal file stays — recovery finds it there
    }

    /// <summary>Makes session folders from all journals that remain from earlier runs. Returns the new folders. See <see cref="RecoverAll"/>.</summary>
    public static List<string> Recover(string resultsRoot) => RecoverAll(resultsRoot).Recovered.ToList();

    /// <param name="Recovered">Folders built again from a journal (the run did not complete).</param>
    /// <param name="AlreadyExported">Folders with a record that was already written when the run left the journal — not changed.</param>
    public sealed record Recovery(IReadOnlyList<string> Recovered, IReadOnlyList<string> AlreadyExported)
    {
        /// <summary>Journals that stay where they are because the program could not make a record from them: the file name and the reason.</summary>
        public IReadOnlyList<string> Unreadable { get; init; } = Array.Empty<string>();
    }

    /// <summary>
    /// Makes session folders from all journals that remain from earlier runs (the outcome marks the
    /// recovery). Call at startup, before the program builds the results tree. A journal with a session
    /// folder that already has its manifest belongs to a run that completed and was written: the program
    /// NEVER writes that record again — it deletes the journal and reports the folder as already exported.
    /// </summary>
    /// <summary>The outcome word in the "run.end" detail of the runner ("outcome: completed, points recorded: 12"). Null if it is not there.</summary>
    internal static string? OutcomeOf(string detail)
    {
        const string key = "outcome: ";
        var at = detail.IndexOf(key, StringComparison.Ordinal);
        if (at < 0) return null;
        var rest = detail[(at + key.Length)..];
        var end = rest.IndexOf(", points recorded", StringComparison.Ordinal);
        var word = (end >= 0 ? rest[..end] : rest).Trim();
        return word.Length > 0 ? word : null;
    }

    public static Recovery RecoverAll(string resultsRoot, bool keepJournalsOfWrittenRecords = false)
    {
        var recovered = new List<string>();
        var exported = new List<string>();
        var unreadable = new List<string>();
        if (!Directory.Exists(resultsRoot)) return new Recovery(recovered, exported);

        foreach (var journal in Directory.EnumerateFiles(resultsRoot, "*.journal.jsonl"))
        {
            try
            {
                var id = Path.GetFileName(journal)[..^".journal.jsonl".Length];
                var finished = Path.Combine(resultsRoot, id);
                if (File.Exists(Path.Combine(finished, SessionIntegrity.ManifestName)))
                {
                    // the journal tells that it is possible that this record does not have its audit line. The
                    // code that writes that line removes the journal after that (SessionClose.RecoverAtStartup).
                    // Without that caller, this method removes the journal now
                    if (!keepJournalsOfWrittenRecords) File.Delete(journal);
                    exported.Add(finished);
                    continue;
                }

                TestSession? session = null;
                SessionSnapshot? snapshot = null;
                // a torn FINAL line is the write that was in progress when the power went off: this is
                // expected, and the record loses nothing. A line at a different position that the program
                // cannot read is data that the record does not have, and the record says how many
                var unread = 0;
                var lastUnread = false;
                var read = 0;
                foreach (var raw in File.ReadLines(journal))
                {
                    if (string.IsNullOrWhiteSpace(raw)) continue;
                    Line? line;
                    try { line = JsonSerializer.Deserialize<Line>(raw, LineOptions); }
                    catch (JsonException) { unread++; lastUnread = true; continue; }
                    lastUnread = false;
                    read++;
                    switch (line)
                    {
                        case { Kind: "session", Session: not null }: session = line.Session; break;
                        case { Kind: "snapshot", Snapshot: not null }: snapshot = line.Snapshot; break;
                        case { Kind: "header", Session: { } h } when session is not null:
                            session.StartedAt = h.StartedAt;
                            session.SetupHash = h.SetupHash;
                            session.PlanIssues = h.PlanIssues;
                            session.InstrumentManifest = h.InstrumentManifest;
                            break;
                        case { Kind: "event", Event: not null } when session is not null: session.Events.Add(line.Event); break;
                        case { Kind: "point", Point: not null } when session is not null: session.Points.Add(line.Point); break;
                        case { Kind: "threshold", Threshold: not null } when session is not null: session.Thresholds.Add(line.Threshold); break;
                    }
                }
                if (session is null)
                {
                    // only a torn header: the run never got to an instrument. A journal with readable
                    // lines and no header is damage, not an empty run — the program keeps it for a person
                    // to examine and never deletes it (the catch below does not move it)
                    if (read == 0 && unread <= 1) { File.Delete(journal); continue; }
                    throw new InvalidDataException("the program cannot read the header line of the journal");
                }
                var lost = lastUnread ? unread - 1 : unread;

                // a journal that has the "run.end" of the runner as its last entry is a run that FINISHED: the close
                // (the record, its manifest) did not. Its outcome stays — "did not finish cleanly" on a run
                // that did finish would contradict its own event log when an assessor reads it
                var ended = session.Events.LastOrDefault(e => e.Type == "run.end");
                var endedOutcome = ended is null ? null : OutcomeOf(ended.Detail);
                session.Outcome = endedOutcome ?? "recovered from write-ahead journal (run did not finish cleanly)";
                session.EndedAt = File.GetLastWriteTimeUtc(journal);
                session.Log(endedOutcome is null ? "session.recovered" : "session.recovered-close",
                    (endedOutcome is null
                        ? "reconstructed from write-ahead journal"
                        : $"the run finished ('{endedOutcome}'); its close did not — record reconstructed from the write-ahead journal") +
                    $": {session.Points.Count} point(s), {session.Events.Count} prior event(s)" +
                    (lost > 0 ? $"; {lost} journal line(s) could not be read and are NOT in this record" : "") +
                    " — the generator was not read back at this start: check the RF state on the rack before the next run");

                // a close that stopped before its end left files: the code below writes them again. A snapshot
                // that is not complete must not stay adjacent to the new one (its Unique() would name a second copy)
                var partial = Path.Combine(resultsRoot, session.Id, "snapshot");
                if (Directory.Exists(partial)) Directory.Delete(partial, true);

                recovered.Add(SessionExport.Write(session, resultsRoot, snapshot));
                File.Delete(journal);
            }
            catch (Exception ex)
            {
                // a journal that the program cannot read must never block startup. It stays for manual
                // inspection — and the program reports it at every start, until a person examines it: it can
                // contain the only data of a run
                unreadable.Add($"{Path.GetFileName(journal)}: {ex.Message}");
            }
        }
        return new Recovery(recovered, exported) { Unreadable = unreadable };
    }
}
