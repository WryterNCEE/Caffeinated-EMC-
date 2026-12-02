using System.Globalization;

namespace Caffeinated.Data.Emc32Import;

/// <summary>
/// A low-level reader for the file container of EMC32 (docs/emc32-format-notes.md):
/// UTF-16 text, INI-style [Section] + Key=Value, with tab-delimited table rows.
/// It is one-way and read-only: Caffeinated EMC never writes EMC32 files.
/// </summary>
public sealed class Emc32Section
{
    public string Name { get; }
    public Dictionary<string, string> Values { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Tab-delimited lines that have no '=' (the [TableValues] body).</summary>
    public List<string[]> Rows { get; } = new();

    public Emc32Section(string name) => Name = name;

    public string? Get(string key) => Values.TryGetValue(key, out var v) ? v : null;

    /// <summary>A header value that is itself tab-delimited (for example TableHeader "Name").</summary>
    public string[] GetColumns(string key) => Get(key)?.Split('\t') ?? Array.Empty<string>();

    public double? GetEng(string key)
    {
        var raw = Get(key);
        return raw is null ? null : Emc32File.ParseEng(raw);
    }

    public int? GetInt(string key) =>
        int.TryParse(Get(key)?.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;
}

public sealed class Emc32File
{
    public List<Emc32Section> Sections { get; } = new();

    public Emc32Section? Section(string name) =>
        Sections.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The first section with a name that starts with the given prefix (for example "Subrange").</summary>
    public Emc32Section? SectionStarting(string prefix) =>
        Sections.FirstOrDefault(s => s.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<Emc32Section> SectionsStarting(string prefix) =>
        Sections.Where(s => s.Name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));

    public string MeasClass => Section("FileInfo")?.Get("MeasClass") ?? "";

    public static Emc32File Load(string path) => Parse(File.ReadAllText(path)); // ReadAllText detects the UTF-16 BOM

    public static Emc32File Parse(string text)
    {
        var file = new Emc32File();
        Emc32Section? current = null;

        foreach (var rawLine in text.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0) continue;

            var trimmed = line.Trim();
            if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
            {
                current = new Emc32Section(trimmed[1..^1].Trim());
                file.Sections.Add(current);
                continue;
            }

            if (current is null) continue;

            var eq = line.IndexOf('=');
            if (eq >= 0)
            {
                var key = line[..eq].Trim();
                // keep the internal tabs (table headers), remove only the spaces at the two ends
                var value = line[(eq + 1)..].Trim(' ');
                if (key.Length > 0) current.Values[key] = value;
            }
            else
            {
                current.Rows.Add(line.Split('\t'));
            }
        }

        return file;
    }

    /// <summary>Parses EMC32 engineering notation ("80.000000000E+6" ⇒ 80e6).</summary>
    public static double ParseEng(string s)
    {
        var t = s.Trim().Replace(" ", "");
        return double.Parse(t, NumberStyles.Float, CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// A tolerant variant for table cells: older EMC32 versions (found in 2010-era
    /// uniformity cals in a live lab dump) write "---" for cells that were not measured.
    /// Null means "skip this row": never guess a number.
    /// </summary>
    public static double? TryParseEng(string s)
    {
        var t = s.Trim().Replace(" ", "");
        if (t.Length == 0 || t.All(c => c == '-')) return null;
        return double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }
}
