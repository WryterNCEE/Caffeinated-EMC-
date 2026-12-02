using System.Globalization;
using System.Security.Cryptography;
using System.Text;

namespace Caffeinated.Data;

/// <summary>
/// An append-only record of the changes to the lab's data. It shows who changed which template, setup,
/// device profile, cal table or gain reference, the time, and the hash of the file before and after (ISO/IEC
/// 17025 7.5.2: amendments traceable to the person and the time; 7.11.3: integrity). CaffeinatedData/audit.log
/// has one tab-separated line for each change. Caffeinated EMC only appends to it. A session
/// folder has its own manifest. Its hash is logged when the record closes or when the record is amended,
/// recovered or archived.
/// </summary>
public sealed class AuditLog
{
    public const string FileName = "audit.log";

    public string FilePath { get; }

    public AuditLog(CaffeinatedDataLayout data) : this(Path.Combine(data.Root, FileName)) { }
    public AuditLog(string filePath) { FilePath = filePath; }

    /// <summary>
    /// The SHA-256 of a file, all 64 hex digits (roadmap R-10), or null if the file does not exist. This is
    /// the "before" of a change. Lines that earlier versions wrote contain only the first 16 digits.
    /// <see cref="SameHash"/> reads the two forms.
    /// </summary>
    public static string? HashOf(string path)
    {
        if (!File.Exists(path)) return null;
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream)).ToLowerInvariant();
    }

    /// <summary>The length of the shortened hash that earlier versions logged.</summary>
    public const int LegacyHashLength = 16;

    /// <summary>
    /// Two logged hashes identify the same content: they are equal, or one is a 16-digit hash from before
    /// R-10 and the other, full, hash starts with it. "-" (no file) matches only "-".
    /// </summary>
    public static bool SameHash(string? a, string? b)
    {
        a = (a ?? "-").Trim();
        b = (b ?? "-").Trim();
        if (a == "-" || b == "-") return a == b;
        if (a.Length == b.Length) return a.Equals(b, StringComparison.OrdinalIgnoreCase);
        var (shorter, longer) = a.Length < b.Length ? (a, b) : (b, a);
        return shorter.Length == LegacyHashLength && longer.StartsWith(shorter, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A hash field in the form that Caffeinated EMC writes: "-", or 16 or 64 hex digits.</summary>
    public static bool IsHashField(string s) =>
        s == "-" || ((s.Length == 64 || s.Length == LegacyHashLength) && s.All(Uri.IsHexDigit));

    /// <summary>
    /// Append one change. <paramref name="before"/> is the hash of the file before the change (null =
    /// the file did not exist). This method calculates the hash after the change now, so call it after the write.
    /// </summary>
    public AuditEntry Record(string action, string subject, string? path = null, string? before = null, string detail = "")
    {
        var after = path is not null ? HashOf(path) : null;
        var entry = new AuditEntry(DateTimeOffset.UtcNow, $"{Environment.UserName}@{Environment.MachineName}",
            action, subject, before ?? "-", after ?? "-", detail);
        Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
        DurableFile.Append(FilePath, entry.ToLine() + "\n");
        return entry;
    }

    /// <summary>
    /// Writes a file through <paramref name="write"/> and logs it: "&lt;kind&gt;.created" or
    /// "&lt;kind&gt;.saved", with the hash before and after. Every writer of lab data uses this method
    /// (or <see cref="Record"/>). Thus no change to CaffeinatedData is silent.
    /// </summary>
    public AuditEntry Write(string path, string kind, string name, Action write, string detail = "")
    {
        var before = HashOf(path);
        write();
        return Record(before is null ? $"{kind}.created" : $"{kind}.saved", name, path, before, detail);
    }

    /// <summary>Deletes a file and logs the deletion with the hash that the file had. If there was no file, it logs nothing.</summary>
    public AuditEntry? Delete(string path, string kind, string name, string detail = "")
    {
        var before = HashOf(path);
        if (before is null) return null;
        File.Delete(path);
        return Record($"{kind}.deleted", name, path, before, detail);
    }

    /// <summary>The readable entries, oldest first (a damaged line is not included: see <see cref="ReadChecked"/>).</summary>
    public IReadOnlyList<AuditEntry> Read() => ReadChecked().Entries;

    /// <summary>
    /// Every entry, and every non-blank line that could not be read, with its line number. A damaged
    /// line is a finding by itself (a crash in the middle of an append, or an edit). Verification
    /// reports it. Verification does not conclude that the related record has no entry (R-10).
    /// </summary>
    public Contents ReadChecked()
    {
        if (!File.Exists(FilePath)) return new Contents(Array.Empty<AuditEntry>(), Array.Empty<DamagedLine>(), Exists: false);
        var entries = new List<AuditEntry>();
        var damaged = new List<DamagedLine>();
        var number = 0;
        foreach (var line in ReadLinesShared(FilePath))
        {
            number++;
            if (line.Trim().Length == 0) continue;
            if (AuditEntry.Parse(line) is { } entry) entries.Add(entry);
            else damaged.Add(new DamagedLine(number, line));
        }
        return new Contents(entries, damaged, Exists: true);
    }

    /// <summary>Reads a log that a different process can append to at the same time.</summary>
    internal static IEnumerable<string> ReadLinesShared(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream, new UTF8Encoding(false));
        while (reader.ReadLine() is { } line) yield return line;
    }

    public sealed record Contents(IReadOnlyList<AuditEntry> Entries, IReadOnlyList<DamagedLine> Damaged, bool Exists);

    public sealed record DamagedLine(int Number, string Text);
}

/// <summary>One audit line: the time (UTC), the person, the action, the item, the hash of the file before → after, a note.</summary>
public sealed record AuditEntry(DateTimeOffset At, string Who, string Action, string Subject, string Before, string After, string Detail)
{
    public string ToLine() => string.Join('\t',
        At.ToUniversalTime().ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
        Clean(Who), Clean(Action), Clean(Subject), Before, After, Clean(Detail));

    private static string Clean(string s) => s.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ');

    public static AuditEntry? Parse(string line)
    {
        var f = line.Split('\t');
        if (f.Length < 6) return null;
        if (!DateTimeOffset.TryParse(f[0], CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var at)) return null;
        // a line that has no action, or has hashes that are not hashes, is damaged and is not an entry
        if (f[2].Trim().Length == 0 || !AuditLog.IsHashField(f[4]) || !AuditLog.IsHashField(f[5])) return null;
        return new AuditEntry(at, f[1], f[2], f[3], f[4], f[5], f.Length > 6 ? f[6] : "");
    }
}
