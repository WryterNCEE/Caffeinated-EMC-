using System.Security.Cryptography;
using System.Text;

namespace Caffeinated.Data;

/// <summary>
/// Tamper evidence for a session folder (ISO/IEC 17025 7.11.3: records safeguarded against
/// tampering and loss). manifest.sha256 lists every file with its SHA-256 in sha256sum format,
/// and the program writes it last. <see cref="Verify"/> calculates the hashes of the folder again and
/// names what was modified, what is missing and what is new. With the audit log, it also compares the
/// manifest itself with the hash logged when the session closed (or at its last amendment) — thus an
/// edit of a folder AND a new manifest for it still shows. This is evidence, not protection: the
/// verifier is a separate tool (caffeinated-selftest --verify), and the hash of the manifest also
/// belongs in the records of the lab.
/// </summary>
public static class SessionIntegrity
{
    public const string ManifestName = "manifest.sha256";

    public static string WriteManifest(string sessionDir)
    {
        var sb = new StringBuilder();
        foreach (var (rel, hash) in HashAll(sessionDir))
            sb.Append(hash).Append("  ").Append(rel).Append('\n');
        var path = Path.Combine(sessionDir, ManifestName);
        DurableFile.WriteAllText(path, sb.ToString(), new UTF8Encoding(false));
        return path;
    }

    /// <summary>The session id that a folder represents (its name).</summary>
    public static string IdOf(string sessionDir) => Path.GetFileName(Path.TrimEndingDirectorySeparator(sessionDir));

    /// <summary>
    /// The id that the record itself contains (session.json, which is in the
    /// manifest), or the name of the folder if the program cannot read it. The audit log and the anchor
    /// know a record by this id: a folder that was renamed, or archived a second time as "&lt;id&gt;-2",
    /// is still that record, and the program compares it with the chain of that record.
    /// </summary>
    public static string RecordIdOf(string sessionDir)
    {
        if (LabStore.IdOf(Path.Combine(sessionDir, "session.json")) is { Length: > 0 } id) return id;
        return IdOf(sessionDir);
    }

    public static IntegrityResult Verify(string sessionDir, AuditLog? audit = null, string? anchorDir = null)
    {
        var path = Path.Combine(sessionDir, ManifestName);
        var id = RecordIdOf(sessionDir);
        if (!File.Exists(path)) return WithoutManifest(sessionDir, id, audit, anchorDir);

        var listed = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var line in File.ReadAllLines(path))
        {
            var sep = line.IndexOf("  ", StringComparison.Ordinal);
            if (sep <= 0) continue;
            listed[line[(sep + 2)..].Trim()] = line[..sep].Trim();
        }
        var actual = HashAll(sessionDir).ToDictionary(x => x.Rel, x => x.Hash, StringComparer.Ordinal);
        var missing = listed.Keys.Where(k => !actual.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var modified = listed.Where(kv => actual.TryGetValue(kv.Key, out var h) && !h.Equals(kv.Value, StringComparison.OrdinalIgnoreCase))
            .Select(kv => kv.Key).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var unlisted = actual.Keys.Where(k => !listed.ContainsKey(k)).OrderBy(k => k, StringComparer.Ordinal).ToList();
        var filesOk = missing.Count == 0 && modified.Count == 0 && unlisted.Count == 0;

        var manifestNow = AuditLog.HashOf(path) ?? "-";

        // the manifest compared with the audit log: the full chain of logged hashes of the record (R-10)
        bool? auditMatches = null;
        var auditNote = "";
        IReadOnlyList<AuditEntry> chain = Array.Empty<AuditEntry>();
        AuditLog.Contents? log = null;
        if (audit is not null)
        {
            log = audit.ReadChecked();
            chain = log.Entries.Where(e => e.Subject == id && RecordActions.Contains(e.Action)).ToList();
            (auditMatches, auditNote) = CheckAuditChain(id, chain, log, manifestNow);
        }

        // the manifest compared with the anchor kept OFF this PC (RecordAnchors), and the chain of the anchor compared with the chain of the audit log
        bool? anchorMatches = null;
        var anchorNote = "";
        var anchorReachable = !string.IsNullOrWhiteSpace(anchorDir) && Directory.Exists(anchorDir);
        if (!string.IsNullOrWhiteSpace(anchorDir))
        {
            if (!anchorReachable) anchorNote = $"anchor folder not reachable: {anchorDir}";
            else (anchorMatches, anchorNote) = CheckAnchor(id, RecordAnchors.Read(anchorDir, id), audit is null ? null : chain, log, manifestNow);
        }

        // The program identifies the record by the id INSIDE it — a renamed folder is still that record.
        // But the id inside is only as reliable as the file that contains it: if a person wrote it again
        // together with the manifest, it would lead away from every hash logged for this folder. Thus, if
        // the NAME of the folder is a different id, all that the audit log and the anchor have for that
        // name must also be this manifest. (A second archive move as "<id>-2" has nothing logged for its
        // name, and passes.)
        // (Only if the id inside has no chain of its own: "<id>-2" can also be the id of a real record,
        // and its chain is then the chain of that record, not of this folder.)
        var folderId = IdOf(sessionDir);
        var nameOk = true;
        var nameNote = FolderNoteFor(sessionDir, id);
        if (!folderId.Equals(id, StringComparison.Ordinal) && chain.Count == 0)
        {
            var loggedForName = log?.Entries.Where(e => e.Subject == folderId && RecordActions.Contains(e.Action)).ToList();
            if (loggedForName is { Count: > 0 } && !AuditLog.SameHash(loggedForName[^1].After, manifestNow))
            {
                nameOk = false;
                nameNote += $"; AND THE AUDIT LOG HOLDS ANOTHER MANIFEST FOR {folderId} ({Short(loggedForName[^1].After)}, {loggedForName[^1].Action} " +
                            $"{When(loggedForName[^1].At)}): this folder is not the record logged under its name";
            }
            var anchoredForName = anchorReachable ? RecordAnchors.Read(anchorDir!, folderId).Lines : null;
            if (anchoredForName is { Count: > 0 } && !AuditLog.SameHash(anchoredForName[^1].Hash, manifestNow))
            {
                nameOk = false;
                nameNote += $"; AND THE ANCHOR HOLDS ANOTHER MANIFEST FOR {folderId} ({Short(anchoredForName[^1].Hash)})";
            }
        }
        return new IntegrityResult(sessionDir, filesOk && auditMatches != false && anchorMatches != false && nameOk, listed.Count, missing, modified, unlisted)
        {
            AuditMatches = auditMatches,
            AuditNote = auditNote + (chain.Count > 0 && FirstSeenLate(chain)
                ? $"; the audit log knows this record only since {chain[0].Action} {When(chain[0].At)} — it does not vouch for it from its close" : ""),
            AnchorMatches = anchorMatches, AnchorNote = anchorNote,
            // The program read the log, and the log has nothing for this record; or there is no audit log
            // to read; or the chain starts after the record was made (adopted at its first note, first seen
            // when it was archived): the audit log cannot say that the record is as it was at its close, and
            // the program never shows it as plainly verified.
            // (An adoption must not change an altered folder into a green line by means of one note.)
            NotInAuditLog = log is not null && auditMatches != false && (chain.Count == 0 || FirstSeenLate(chain)),
            FolderNote = nameNote
        };
    }

    /// <summary>The first audit line of the record is not its close or its recovery: the log first saw the record later.</summary>
    private static bool FirstSeenLate(IReadOnlyList<AuditEntry> chain) =>
        chain.Count > 0 && chain[0].Action is not ("session.closed" or "session.recovered");

    /// <summary>
    /// A folder without a manifest is a record from before manifests — unless the audit log or the
    /// anchor has a manifest hash for it. Then it had a manifest, and the missing manifest is a finding:
    /// a record that a person edited and left without its manifest must not show as an old record.
    /// </summary>
    private static IntegrityResult WithoutManifest(string sessionDir, string id, AuditLog? audit, string? anchorDir)
    {
        var none = Array.Empty<string>();
        // by the id inside, and by the name of the folder: an id edited in session.json must not lead away from what was logged for this folder
        var ids = new[] { id, IdOf(sessionDir) }.Distinct(StringComparer.Ordinal).ToList();
        // only lines that contain a manifest hash: the archive move of a record from before manifests logs
        // "-" → "-", and that line is not evidence that the record ever had a manifest
        var logged = audit?.ReadChecked().Entries
            .Where(e => ids.Contains(e.Subject) && RecordActions.Contains(e.Action) && (e.After != "-" || e.Before != "-")).ToList();
        var anchored = !string.IsNullOrWhiteSpace(anchorDir) && Directory.Exists(anchorDir)
            ? ids.SelectMany(i => RecordAnchors.Read(anchorDir, i).Lines).OrderBy(l => l.At).ToList() : null;
        var wasLogged = logged is { Count: > 0 };
        var wasAnchored = anchored is { Count: > 0 };
        if (!wasLogged && !wasAnchored) return new IntegrityResult(sessionDir, false, 0, none, none, none) { NoManifest = true };

        return new IntegrityResult(sessionDir, false, 0, new[] { ManifestName }, none, none)
        {
            AuditMatches = wasLogged ? false : null,
            AuditNote = wasLogged
                ? $"THE RECORD HAD A MANIFEST: the audit log holds {logged!.Count} logged event(s) for it, last {logged[^1].Action} {When(logged[^1].At)}"
                : "",
            AnchorMatches = wasAnchored ? false : null,
            AnchorNote = wasAnchored
                ? $"THE RECORD HAD A MANIFEST: the anchor holds {anchored!.Count} hash(es) for it, last {anchored[^1].Action} {When(anchored[^1].At)}"
                : "",
            FolderNote = FolderNoteFor(sessionDir, id)
        };
    }

    private static string FolderNoteFor(string sessionDir, string id) =>
        IdOf(sessionDir).Equals(id, StringComparison.Ordinal) ? "" : $"the folder is named {IdOf(sessionDir)}; the record inside is {id}, and is checked as that";

    /// <summary>The audit actions that log the manifest hash of a record.</summary>
    public static readonly IReadOnlySet<string> RecordActions =
        new HashSet<string>(StringComparer.Ordinal) { "session.closed", "session.amended", "session.recovered", "session.archived", AdoptedAction };

    /// <summary>
    /// A record that the audit log never knew — made before the log existed, or brought from a different
    /// PC — goes into the log at its first amendment: the manifest in its state at that time, with a
    /// start from nothing. Thus the amendment after it has a line to start from, and the record has a
    /// chain that is not broken.
    /// </summary>
    public const string AdoptedAction = "session.adopted";

    /// <summary>The actions that also write the hash to the anchor (an archive move moves a folder; its hash does not change).</summary>
    public static readonly IReadOnlySet<string> AnchoredActions =
        new HashSet<string>(StringComparer.Ordinal) { "session.closed", "session.amended", "session.recovered", AdoptedAction };

    private static string When(DateTimeOffset t) => $"{t.ToUniversalTime():yyyy-MM-dd HH:mm}Z";

    /// <summary>
    /// The audit lines of the record, oldest first: each change must start from the hash that the change
    /// before it left (a folder altered between two logged events shows as a break — the archive move of
    /// an altered folder does not make the altered hash "the logged one" now), and the last must be the
    /// manifest now. A damaged line that names the record fails the record. The program reports a damaged
    /// line about other items, but that line does not fail the record.
    /// </summary>
    private static (bool?, string) CheckAuditChain(string id, IReadOnlyList<AuditEntry> chain, AuditLog.Contents log, string manifestNow)
    {
        var damagedHere = log.Damaged.Where(d => d.Text.Contains(id, StringComparison.Ordinal)).ToList();
        var elsewhere = log.Damaged.Count - damagedHere.Count;
        string Lines(IEnumerable<AuditLog.DamagedLine> d) => string.Join(", ", d.Select(x => x.Number));
        var tail = elsewhere > 0 ? $" (the audit log also has {elsewhere} unreadable line(s) about other items: line {Lines(log.Damaged.Except(damagedHere))})" : "";

        if (damagedHere.Count > 0)
            return (false, $"AUDIT LOG DAMAGED: line {Lines(damagedHere)} names this record and cannot be read");
        if (chain.Count == 0)
        {
            if (!log.Exists) return (null, "no audit log");
            return log.Damaged.Count > 0
                ? (false, $"NO READABLE AUDIT ENTRY for this record, and the audit log has {log.Damaged.Count} damaged line(s) (line {Lines(log.Damaged)}) — one may have been it")
                : (null, "no audit-log entry for this record");
        }

        // only the first event of a record (its close or recovery) starts from nothing; every later event
        // (an amendment, an archive) found the manifest that the event before it left. One exception: a
        // record that the log never saw closed — from before the log, or from a different PC — with its
        // archive move as its first line. An archive move changes nothing (before = after), thus that line
        // is where its chain starts. The program then marks the record as not vouched for from its close
        // (FirstSeenLate), and never fails it for that.
        var firstSeenAtArchiving = chain[0].Action == "session.archived" && chain[0].Before != "-" && AuditLog.SameHash(chain[0].Before, chain[0].After);
        if (chain[0].Before != "-" && !firstSeenAtArchiving)
            return (false, $"AUDIT CHAIN BROKEN: the record's first logged event, {chain[0].Action} {When(chain[0].At)}, starts from an " +
                           $"earlier manifest ({Short(chain[0].Before)}) — the audit log lacks the event that wrote it{tail}");
        for (var i = 1; i < chain.Count; i++)
        {
            var prev = chain[i - 1];
            var e = chain[i];
            if (!AuditLog.SameHash(e.Before, prev.After))
                return (false, e.Before == "-"
                    ? $"AUDIT CHAIN BROKEN: {e.Action} {When(e.At)} is logged as if the record were new, after {prev.Action} {When(prev.At)}{tail}"
                    : $"AUDIT CHAIN BROKEN: {e.Action} {When(e.At)} found the manifest at {Short(e.Before)}, " +
                      $"but {prev.Action} {When(prev.At)} had left it at {Short(prev.After)} — the folder changed in between{tail}");
        }
        var last = chain[^1];
        return AuditLog.SameHash(last.After, manifestNow)
            ? (true, $"manifest matches the audit log ({chain.Count} logged event(s), last {last.Action} {When(last.At)}){tail}")
            : (false, $"MANIFEST DIFFERS FROM THE AUDIT LOG: {Short(last.After)} logged at {last.Action} {When(last.At)}, now {Short(manifestNow)}{tail}");
    }

    /// <summary>
    /// The anchor: its last hash must be the manifest now, and — if the program also reads the audit
    /// log — its hashes must be the hashes of the audit log, in sequence, from the first anchored hash
    /// on. Audit events before that hash are older than the anchor folder and are only counted. An audit
    /// hash that the anchor does not have (the share was down: the audit log says
    /// "session.anchor-failed") fails the check and says why. The anchor cannot vouch for a hash that it
    /// never received.
    /// </summary>
    private static (bool?, string) CheckAnchor(string id, RecordAnchors.Chain anchor, IReadOnlyList<AuditEntry>? chain,
                                               AuditLog.Contents? log, string manifestNow)
    {
        if (anchor.Damaged.Count > 0)
            return (false, $"ANCHOR FILE DAMAGED: line {string.Join(", ", anchor.Damaged)} of {id}.anchor cannot be read");
        if (anchor.Lines.Count == 0)
        {
            // nothing got to the share for this record. If the audit log says that an attempt failed,
            // the anchor cannot vouch for it, and verification says so and does not ignore it
            var failures = AnchorFailures(id, log);
            return failures.Length > 0
                ? (false, "NOT ANCHORED: the anchor folder holds nothing for this record" + failures)
                : (null, anchor.Exists ? "the anchor file for this record is empty" : "no anchor for this record");
        }

        var lastAnchored = anchor.Lines[^1];
        if (!AuditLog.SameHash(lastAnchored.Hash, manifestNow))
            return (false, $"MANIFEST DIFFERS FROM THE ANCHOR: anchored {Short(lastAnchored.Hash)} ({lastAnchored.Action} {When(lastAnchored.At)}), now {Short(manifestNow)}" +
                           AnchorFailures(id, log));
        if (chain is null) return (true, "matches the anchor");

        // the two chains with repeats collapsed (a close that was logged again has the same hash)
        var audited = Collapse(chain.Where(e => AnchoredActions.Contains(e.Action)).Select(e => (e.After, e.Action, e.At)));
        var anchored = Collapse(anchor.Lines.Select(l => (l.Hash, l.Action, l.At)));
        var start = audited.FindIndex(a => AuditLog.SameHash(a.Hash, anchored[0].Hash));
        if (start < 0)
            return (false, $"ANCHOR NOT IN THE AUDIT LOG: the anchor's first hash ({anchored[0].Action} {When(anchored[0].At)}) is not among this record's audit entries");
        for (var i = 0; i < Math.Max(anchored.Count, audited.Count - start); i++)
        {
            if (i >= anchored.Count)
                return (false, $"NOT ANCHORED: the audit log has {audited.Count - start - i} hash(es) for this record that the anchor does not, " +
                               $"from {audited[start + i].Action} {When(audited[start + i].At)}" + AnchorFailures(id, log));
            if (start + i >= audited.Count)
                return (false, $"AUDIT LOG MISSING ENTRIES: the anchor has {anchored.Count - i} hash(es) for this record that the audit log does not, " +
                               $"from {anchored[i].Action} {When(anchored[i].At)}");
            if (!AuditLog.SameHash(audited[start + i].Hash, anchored[i].Hash))
                return (false, $"AUDIT LOG AND ANCHOR DISAGREE at {anchored[i].Action} {When(anchored[i].At)}: " +
                               $"anchored {Short(anchored[i].Hash)}, audit log {Short(audited[start + i].Hash)}");
        }
        return (true, $"matches the anchor ({anchored.Count} anchored hash(es), the same chain as the audit log" +
                      (start > 0 ? $"; {start} earlier audit event(s) predate the anchor)" : ")"));
    }

    private static string AnchorFailures(string id, AuditLog.Contents? log)
    {
        var failed = log?.Entries.Where(e => e.Subject == id && e.Action == "session.anchor-failed").ToList();
        return failed is { Count: > 0 }
            ? $" — the audit log records {failed.Count} failed anchoring attempt(s), last {When(failed[^1].At)}: {failed[^1].Detail}"
            : "";
    }

    private static List<(string Hash, string Action, DateTimeOffset At)> Collapse(IEnumerable<(string Hash, string Action, DateTimeOffset At)> items)
    {
        var list = new List<(string Hash, string Action, DateTimeOffset At)>();
        foreach (var item in items)
            if (list.Count == 0 || !AuditLog.SameHash(list[^1].Hash, item.Hash)) list.Add(item);
        return list;
    }

    /// <summary>A hash as a person reads it in a message: the first 16 digits (the full value is in the files).</summary>
    private static string Short(string hash) => hash.Length > AuditLog.LegacyHashLength ? hash[..AuditLog.LegacyHashLength] + "…" : hash;

    /// <summary>
    /// Records for which the anchor folder has a hash but that are in none of <paramref name="roots"/>
    /// (Results, Archive): a record folder that was deleted or moved away shows here, because the share keeps its anchor.
    /// </summary>
    /// <summary>
    /// The record folders in a records root (Results, the Archive): every folder in it. One exception: an Emissions
    /// or a Conducted folder without its own manifest represents the radiated-emissions or conducted-emissions
    /// records inside it.
    /// </summary>
    public static IEnumerable<string> RecordFoldersIn(string root) =>
        !Directory.Exists(root) ? Enumerable.Empty<string>()
        : Directory.EnumerateDirectories(root).OrderBy(d => d, StringComparer.Ordinal)
            .SelectMany(d => IsRecordLevel(d) && !File.Exists(Path.Combine(d, ManifestName))
                // the journal folder of a conducted run (<id>.conducted-journal) is a run in progress, not a record: the program recovers it at the next start
                ? Directory.EnumerateDirectories(d).Where(e => !e.EndsWith(ConductedJournal.Suffix, StringComparison.Ordinal)).OrderBy(e => e, StringComparer.Ordinal)
                : (IEnumerable<string>)new[] { d });

    /// <summary>A folder in a records root that has records one level down: Emissions, Conducted.</summary>
    private static bool IsRecordLevel(string dir) =>
        Path.GetFileName(dir).Equals(EmissionsRecords.FolderName, StringComparison.OrdinalIgnoreCase) ||
        Path.GetFileName(dir).Equals(ConductedRecords.FolderName, StringComparison.OrdinalIgnoreCase);

    public static IReadOnlyList<string> AnchoredButMissing(string anchorDir, params string[] roots) =>
        RecordAnchors.AnchoredIds(anchorDir)
            // radiated- and conducted-emissions records are one level down (Results\Emissions\<id>, Results\Conducted\<id>, and the same in the Archive)
            .Where(id => !roots.Any(r => Directory.Exists(Path.Combine(r, id))
                                         || Directory.Exists(Path.Combine(r, EmissionsRecords.FolderName, id))
                                         || Directory.Exists(Path.Combine(r, ConductedRecords.FolderName, id))))
            .ToList();

    /// <summary>Every file below the folder, but not the manifest itself: relative path with '/' separators, sorted, SHA-256 lower-case hex.</summary>
    public static IEnumerable<(string Rel, string Hash)> HashAll(string sessionDir)
    {
        var files = Directory.EnumerateFiles(sessionDir, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(sessionDir, f).Replace('\\', '/'))
            .Where(rel => !rel.Equals(ManifestName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(rel => rel, StringComparer.Ordinal)
            .ToList();
        foreach (var rel in files)
        {
            using var stream = File.OpenRead(Path.Combine(sessionDir, rel));
            yield return (rel, Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant());
        }
    }
}

public sealed record IntegrityResult(
    string SessionDir, bool Ok, int Listed,
    IReadOnlyList<string> Missing, IReadOnlyList<string> Modified, IReadOnlyList<string> Unlisted)
{
    /// <summary>The folder has no manifest: a record from before manifests, or not written by Caffeinated EMC.</summary>
    public bool NoManifest { get; init; }

    /// <summary>The manifest hash compared with the audit log: true = matches, false = differs, null = not checked or no entry.</summary>
    public bool? AuditMatches { get; init; }
    public string AuditNote { get; init; } = "";

    /// <summary>The manifest hash compared with the anchor folder: true = matches, false = differs, null = no anchor folder, not reachable, or no anchor.</summary>
    public bool? AnchorMatches { get; init; }
    public string AnchorNote { get; init; } = "";

    /// <summary>
    /// The program read the audit log, and the log has nothing for this record: the files of the record
    /// agree with its manifest, and the program could do no other check (a record from before the audit
    /// log, or brought from a different PC — or a record with a folder and a manifest that a person wrote
    /// again together with a new id).
    /// </summary>
    public bool NotInAuditLog { get; init; }

    /// <summary>The program says this if the name of the folder is not the id of the record inside it.</summary>
    public string FolderNote { get; init; } = "";

    public string Describe()
    {
        if (NoManifest) return "no manifest.sha256 — a record from before integrity manifests, or not written by Caffeinated EMC";
        var parts = new List<string>();
        if (Modified.Count > 0) parts.Add($"MODIFIED: {string.Join(", ", Modified)}");
        if (Missing.Count > 0) parts.Add($"MISSING: {string.Join(", ", Missing)}");
        if (Unlisted.Count > 0) parts.Add($"ADDED LATER: {string.Join(", ", Unlisted)}");
        if (parts.Count == 0) parts.Add($"{Listed} file(s) verified");
        if (AuditNote.Length > 0) parts.Add(AuditNote);
        if (AnchorNote.Length > 0) parts.Add(AnchorNote);
        if (FolderNote.Length > 0) parts.Add(FolderNote);
        return string.Join("; ", parts);
    }
}
