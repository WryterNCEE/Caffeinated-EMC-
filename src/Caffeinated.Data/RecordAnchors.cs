using System.Globalization;
using System.Text;
using Caffeinated.Core;

namespace Caffeinated.Data;

/// <summary>
/// An anchor is a copy of the manifest hash of a record that is kept OUTSIDE the PC that holds the record:
/// a network share that the lab controls (write-once or append-only for the bench account). There is one
/// small file per session, and one line is appended each time the session closes or is amended.
/// Verification compares the manifest of the folder with the last anchored hash. A change to a record
/// then makes a change to the share necessary also, under a different account, in a different location.
/// The audit log does the same on the PC itself; the anchor is the copy that is not on the PC.
/// Verification also examines the full chain (R-10): every hash that the audit log has for the record,
/// from the first anchored hash on, must be in the anchor, in the same order, and nothing else.
/// What this protects against and does not protect against: docs/records-and-auditability.md.
/// </summary>
public static class RecordAnchors
{
    public static string AnchorPath(string anchorDir, string sessionId) =>
        Path.Combine(anchorDir, CaffeinatedDataLayout.SafeFile(sessionId) + ".anchor");

    /// <summary>Append one line: UTC, action, manifest hash, software version, who@machine.</summary>
    public static string Write(string anchorDir, string sessionId, string action, string manifestHash)
    {
        Directory.CreateDirectory(anchorDir);
        var path = AnchorPath(anchorDir, sessionId);
        var line = string.Join('\t',
            DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
            action, manifestHash, SoftwareIdentity.Version, $"{Environment.UserName}@{Environment.MachineName}");
        DurableFile.Append(path, line + "\n");
        return path;
    }

    /// <summary>The last anchored manifest hash for a session, or null if the share has none.</summary>
    public static string? LastHash(string anchorDir, string sessionId) => Read(anchorDir, sessionId).Lines.LastOrDefault()?.Hash;

    /// <summary>One anchored hash: the time, the event, the SHA-256 of the manifest, the version, the person.</summary>
    public sealed record Line(DateTimeOffset At, string Action, string Hash, string Version, string Who);

    /// <summary>The anchor file of a session: its readable lines in order, and the numbers of the lines that could not be read.</summary>
    public sealed record Chain(IReadOnlyList<Line> Lines, IReadOnlyList<int> Damaged, bool Exists);

    public static Chain Read(string anchorDir, string sessionId)
    {
        var path = AnchorPath(anchorDir, sessionId);
        if (!File.Exists(path)) return new Chain(Array.Empty<Line>(), Array.Empty<int>(), Exists: false);
        var lines = new List<Line>();
        var damaged = new List<int>();
        var number = 0;
        foreach (var text in AuditLog.ReadLinesShared(path))
        {
            number++;
            if (text.Trim().Length == 0) continue;
            var f = text.Split('\t');
            if (f.Length >= 3 && AuditLog.IsHashField(f[2].Trim()) && f[2].Trim() != "-" &&
                DateTimeOffset.TryParse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at))
                lines.Add(new Line(at, f[1].Trim(), f[2].Trim(), f.Length > 3 ? f[3].Trim() : "", f.Length > 4 ? f[4].Trim() : ""));
            else damaged.Add(number);
        }
        return new Chain(lines, damaged, Exists: true);
    }

    /// <summary>The session ids for which the anchor folder has a file.</summary>
    public static IReadOnlyList<string> AnchoredIds(string anchorDir) =>
        Directory.Exists(anchorDir)
            ? Directory.EnumerateFiles(anchorDir, "*.anchor").Select(Path.GetFileNameWithoutExtension).OfType<string>()
                .OrderBy(s => s, StringComparer.Ordinal).ToList()
            : Array.Empty<string>();
}
