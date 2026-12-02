using System.Security.Cryptography;
using Caffeinated.Core;

namespace Caffeinated.Data.TdkImport;

/// <summary>What a TDK import found: the factors and limit lines, and a log that names every file that it did not import and the reason.</summary>
public sealed class TdkImportResult
{
    public List<EmissionsFactor> Factors { get; } = new();
    public List<LimitLine> Limits { get; } = new();

    /// <summary>TDK test set-ups (.set) read as emissions templates (<see cref="TdkTemplateImport"/>): review each template in the editor before a run.</summary>
    public List<EmissionsTemplate> Templates { get; } = new();

    /// <summary>Set-ups that the program could not read (the log gives the reason).</summary>
    public int TemplatesRefused { get; internal set; }

    /// <summary>A log that a person can read. Every file that was not imported is here with its reason.</summary>
    public List<string> Log { get; } = new();

    /// <summary>Files that were TDK tables of a kind that Caffeinated EMC reads, but that it could not read (the log gives the reason).</summary>
    public int Refused { get; internal set; }

    public void Note(string message) => Log.Add(message);

    public int Written { get; private set; }
    public int Kept { get; private set; }

    /// <summary>
    /// Writes the factors (*.factor.json) and limit lines (*.limit.json) into CaffeinatedData\Tables and returns the
    /// path of the import log. The program never replaces a file that is already there (R-12): it is possible
    /// that a person reviewed or bound it after the last import. Every written file is in the audit log.
    /// </summary>
    public string SaveTo(CaffeinatedDataLayout data, AuditLog? audit = null)
    {
        int written = 0, kept = 0;
        void Put<T>(string file, T value, string kind, string name)
        {
            if (File.Exists(file))
            {
                kept++;
                Note($"{name}: a {kind} of this name is already in CaffeinatedData — kept as it is; the imported copy was NOT written. Rename or remove the existing one to import it again.");
                return;
            }
            if (audit is null) JsonStore.Save(file, value);
            else audit.Write(file, kind, name, () => JsonStore.Save(file, value), "imported from TDK Emissions Lab");
            written++;
        }

        foreach (var f in Factors)
            Put(Path.Combine(data.Tables, $"{CaffeinatedDataLayout.SafeFile(f.Name)}.factor.json"), f, "emissions-factor", f.Name);
        foreach (var l in Limits)
            Put(Path.Combine(data.Tables, $"{CaffeinatedDataLayout.SafeFile(l.Name)}.limit.json"), l, "limit-line", l.Name);
        if (Templates.Count > 0) Directory.CreateDirectory(data.Templates);
        foreach (var t in Templates)
            Put(Path.Combine(data.Templates, $"{CaffeinatedDataLayout.SafeFile(t.Name)}.emissions.json"), t, "emissions-template", t.Name);

        Note($"Written: {written} new file(s); kept: {kept} already in CaffeinatedData (not overwritten)");
        var logPath = Path.Combine(data.Root, $"import-tdk-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        DurableFile.WriteAllText(logPath, string.Join(Environment.NewLine, Log) + Environment.NewLine);
        audit?.Record("tdk.imported", Path.GetFileName(logPath), logPath, null,
                      $"{written} written, {kept} kept as they were, {Refused} refused; the import log lists each");
        Written = written;
        Kept = kept;
        return logPath;
    }
}

/// <summary>
/// One-way TDK Emissions Lab → Caffeinated EMC import of the radiated-emissions tables: antenna factors (.trf),
/// cable losses (.clf), preamplifier gains (.pag) and limit lines (.lim). Read-only toward TDK. See
/// docs/emissions-tdk-import.md for the meaning of each file and how its sign was pinned.
/// </summary>
public static class TdkImporter
{
    public const string Program = "TDK Emissions Lab";

    /// <summary>The factor files that Caffeinated EMC reads, and what each contains.</summary>
    public static readonly IReadOnlyDictionary<string, EmissionsFactorKind> FactorExtensions =
        new Dictionary<string, EmissionsFactorKind>(StringComparer.OrdinalIgnoreCase)
        {
            [".trf"] = EmissionsFactorKind.AntennaFactor,
            [".clf"] = EmissionsFactorKind.CableLoss,
            [".pag"] = EmissionsFactorKind.PreampGain,
            [".flr"] = EmissionsFactorKind.FilterLoss, // the insertion loss of a filter, positive = loss (pinned 2026-10-24: EmissionsFactorKind.FilterLoss)
        };

    public const string LimitExtension = ".lim";

    /// <summary>A TDK test set-up: imported as an emissions template (<see cref="TdkTemplateImport"/>).</summary>
    public const string SetupExtension = ".set";

    /// <summary>
    /// TDK tables that Caffeinated EMC does not import at this time, and the reason — the log says so, so that it is
    /// clear where they went.
    /// </summary>
    public static readonly IReadOnlyDictionary<string, string> NotYet =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            [".fac"] = "amplitude response: the lab uses it for attenuators, the manual for a gain — sign not pinned",
            [".lsn"] = "LISN factor (conducted emissions)",
            [".tri"] = "transfer impedance (conducted emissions)",
            [".acl"] = "absorbing clamp factor (conducted emissions)",
            [".nsa"] = "site attenuation (NSA test)",
            [".mcp"] = "mutual coupling (NSA test)",
            [".uct"] = "uncertainty budget",
            [".rpf"] = "chamber response (ERP)",
            [".plf"] = "path loss",
            [".trg"] = "reference transducer gain",
            [".mgd"] = "signal generator maximum amplitude",
        };

    /// <summary>Folders that the lab marks "do not use": the program imports nothing from them (and the log says so).</summary>
    public static bool IsDoNotUse(string folderName) =>
        folderName.Equals("dnu", StringComparison.OrdinalIgnoreCase) ||
        folderName.StartsWith("do not use", StringComparison.OrdinalIgnoreCase) ||
        folderName.StartsWith("dont use", StringComparison.OrdinalIgnoreCase) ||
        folderName.StartsWith("don't use", StringComparison.OrdinalIgnoreCase);

    public static TdkImportResult ImportFolder(string root)
    {
        var result = new TdkImportResult();
        if (!Directory.Exists(root))
        {
            result.Note($"{root}: no such folder — nothing imported");
            return result;
        }
        result.Note($"TDK import from {root} at {DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss zzz}");

        var others = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var setups = new List<string>();
        foreach (var file in Enumerate(root, result).OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
        {
            var ext = Path.GetExtension(file);
            var relative = Path.GetRelativePath(root, file);
            if (FactorExtensions.TryGetValue(ext, out var kind)) Import(file, relative, result, kind);
            else if (ext.Equals(LimitExtension, StringComparison.OrdinalIgnoreCase)) Import(file, relative, result, null);
            else if (ext.Equals(SetupExtension, StringComparison.OrdinalIgnoreCase)) setups.Add(file);
            else others[ext.Length == 0 ? "(no extension)" : ext.ToLowerInvariant()] = others.GetValueOrDefault(ext.Length == 0 ? "(no extension)" : ext.ToLowerInvariant()) + 1;
        }

        ResolveNameClashes(result.Factors, f => f.Name, f => f.Source, "factor", result);
        ResolveNameClashes(result.Limits, l => l.Name, l => l.Source, "limit line", result);
        // the test set-ups, as templates: after the tables, so that the log shows the tables first
        if (setups.Count > 0) TdkTemplateImport.ImportAll(root, setups, result);

        foreach (var (ext, count) in others.OrderBy(kv => kv.Key, StringComparer.Ordinal))
            result.Note($"not imported: {count} {ext} file(s) — {(NotYet.TryGetValue(ext, out var why) ? why : "not a TDK radiated-emissions table")}");
        result.Note($"Imported {result.Factors.Count} factor(s) and {result.Limits.Count} limit line(s); {result.Refused} file(s) refused" +
                    (setups.Count > 0 ? $"; {result.Templates.Count} template(s) from {setups.Count} test set-up(s), {result.TemplatesRefused} refused" : ""));
        return result;
    }

    private static IEnumerable<string> Enumerate(string folder, TdkImportResult result)
    {
        foreach (var file in Directory.EnumerateFiles(folder)) yield return file;
        foreach (var dir in Directory.EnumerateDirectories(folder))
        {
            if (IsDoNotUse(Path.GetFileName(dir)))
            {
                result.Note($"skipped folder {dir}: marked do-not-use");
                continue;
            }
            foreach (var file in Enumerate(dir, result)) yield return file;
        }
    }

    private static void Import(string file, string relative, TdkImportResult result, EmissionsFactorKind? kind)
    {
        byte[] bytes;
        try { bytes = File.ReadAllBytes(file); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Refused++;
            result.Note($"REFUSED {relative}: cannot be read ({ex.Message})");
            return;
        }

        var source = new TableSource(Program, relative, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), DateTimeOffset.UtcNow);
        var baseName = Path.GetFileNameWithoutExtension(file).Trim();
        try
        {
            var columns = TdkFactorFile.Parse(TdkFactorFile.Decode(bytes), Path.GetFileName(file));
            if (kind is { } k)
            {
                // all the columns of a file or none of them
                var factors = columns.Select(column => Factor(column, k, baseName, source, Path.GetFileName(file))).ToList();
                result.Factors.AddRange(factors);
                foreach (var f in factors)
                    if (DescribeSteps(f.Points) is { Length: > 0 } steps)
                        result.Note($"{relative}{(f.Column.Length > 0 ? $" [{f.Column}]" : "")}: {steps} — two sweeps joined; at the joint Caffeinated EMC uses the value that reads worse");
            }
            else
            {
                if (columns.Count != 1)
                    throw new TdkFormatException($"{Path.GetFileName(file)}: a limit line has one level for each frequency, but this file has {columns.Count} columns");
                result.Limits.Add(Limit(columns[0], baseName, source, Path.GetFileName(file)));
            }
        }
        catch (TdkFormatException ex)
        {
            result.Refused++;
            // the reader names the file for callers that have only the message; the log line already has the path
            var name = Path.GetFileName(file);
            var why = ex.Message.StartsWith(name, StringComparison.Ordinal) ? ex.Message[name.Length..].TrimStart(':', ',', ' ') : ex.Message;
            result.Note($"REFUSED {relative}: {why}");
        }
    }

    /// <summary>
    /// Tables are bound by name. Thus the program cannot import two files that would make one name.
    /// Byte-for-byte copies (the same SHA-256) are one table: the program keeps the first. It refuses all
    /// files that have different contents with one name — the lab decides which of them is current (the copy
    /// in an "Old" folder, a newer cal). A selection by folder sequence would bind the incorrect one without
    /// a message.
    /// </summary>
    private static void ResolveNameClashes<T>(List<T> items, Func<T, string> name, Func<T, TableSource?> source, string what, TdkImportResult result)
    {
        foreach (var group in items.GroupBy(name, StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1).ToList())
        {
            var list = group.ToList();
            var files = string.Join("; ", list.Select(i => source(i)?.File));
            if (list.Select(i => source(i)?.Sha256).Distinct().Count() == 1)
            {
                foreach (var copy in list.Skip(1)) items.Remove(copy);
                result.Note($"{what} '{group.Key}': {list.Count} identical copies ({files}) — imported once");
                continue;
            }
            foreach (var item in list) items.Remove(item);
            result.Refused += list.Count;
            result.Note($"REFUSED {what} '{group.Key}': {list.Count} files with different contents would share this name ({files}) — rename or remove all but the current one, then import again");
        }
    }

    /// <summary>
    /// A factor. Frequencies never decrease. A frequency that is written two times is a step — the cable and preamp
    /// files of the lab join two calibration sweeps in that way (the two values at 30 MHz) — and keeps its sequence
    /// (see <see cref="EmissionsFactor"/>).
    /// </summary>
    public static EmissionsFactor Factor(TdkColumn column, EmissionsFactorKind kind, string baseName, TableSource? source, string fileName) => new()
    {
        Name = column.Label.Length == 0 ? baseName : $"{baseName} ({column.Label})",
        Kind = kind,
        Column = column.Label,
        Source = source,
        Points = Points(column, fileName, "a factor")
    };

    /// <summary>A limit line: frequencies never decrease. A repeated frequency is a step and keeps its sequence.</summary>
    public static LimitLine Limit(TdkColumn column, string baseName, TableSource? source, string fileName) =>
        new() { Name = baseName, Source = source, Points = Points(column, fileName, "a limit line") };

    private static List<CorrectionPoint> Points(TdkColumn column, string fileName, string what)
    {
        var points = new List<CorrectionPoint>();
        foreach (var (mhz, db) in column.Rows)
        {
            var hz = mhz * 1e6;
            // a decrease is not a step: two sweeps put one after the other, or a typing error — it would be a guess which value belongs where
            if (points.Count > 0 && hz < points[^1].FrequencyHz * (1 - CalTable.SamePointTolerance))
                throw new TdkFormatException(
                    $"{fileName}: {Fmt(mhz)} MHz comes after {Fmt(points[^1].FrequencyHz / 1e6)} MHz — the frequencies of {what} must not decrease (possible causes: a typing error, or two sweeps in sequence in one file)");
            // the second point of a step is written at exactly the frequency of the first point
            if (points.Count > 0 && Math.Abs(hz - points[^1].FrequencyHz) <= hz * CalTable.SamePointTolerance) hz = points[^1].FrequencyHz;
            points.Add(new CorrectionPoint(hz, db));
        }
        return points;
    }

    /// <summary>"steps at 30 MHz (24.26 / 24.18 dB)" for the log, so that a reviewer sees every join; "" if there are none.</summary>
    public static string DescribeSteps(IReadOnlyList<CorrectionPoint> points)
    {
        var steps = SteppedTable.Steps(points);
        if (steps.Count == 0) return "";
        var ci = System.Globalization.CultureInfo.InvariantCulture;
        return $"step(s) at {string.Join(", ", steps.Take(6).Select(s => $"{Fmt(s.Hz / 1e6)} MHz ({string.Join(" / ", s.Values.Select(v => v.ToString("0.###", ci)))} dB)"))}" +
               (steps.Count > 6 ? $" and {steps.Count - 6} more" : "");
    }

    private static string Fmt(double mhz) => mhz.ToString("G9", System.Globalization.CultureInfo.InvariantCulture);
}
