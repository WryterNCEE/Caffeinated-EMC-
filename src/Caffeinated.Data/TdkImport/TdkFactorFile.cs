using System.Globalization;
using System.Text;

namespace Caffeinated.Data.TdkImport;

/// <summary>A TDK factor or limit file that Caffeinated EMC refuses to read, and the reason — with the line, so that a person can correct it.</summary>
public sealed class TdkFormatException : Exception
{
    public TdkFormatException(string message) : base(message) { }
}

/// <summary>
/// One column of a TDK factor file: its label ("" in a two-column file) and its (MHz, dB) rows in the sequence of the file.
/// </summary>
public sealed record TdkColumn(string Label, IReadOnlyList<(double Mhz, double Db)> Rows);

/// <summary>
/// Reader for the text tables of TDK Emissions Lab (.trf, .clf, .pag, .lim and related types): one frequency
/// in MHz and one value in dB for each line, tab-separated, as its user manual specifies. Seen in the files of
/// the lab (2026-10-16, 840 of them) and accepted here: spaces as an alternative to tabs, a mix of the two, and
/// a header line that names one value column for each polarisation or axis ("Freq H V", "Freq X Y Z").
///
/// Refused, never guessed: a decimal comma ("13,4" — a list separator or a decimal point?), more than one
/// value column with no header that identifies each column, rows of different widths, a frequency that is not a
/// positive number, an empty file. One-way and read-only: Caffeinated EMC never writes TDK files.
/// </summary>
public static class TdkFactorFile
{
    public static IReadOnlyList<TdkColumn> Load(string path) => Parse(Decode(File.ReadAllBytes(path)), Path.GetFileName(path));

    /// <summary>The text of a TDK file: UTF-16 or UTF-8 if a byte-order mark says so; if not, Latin-1 (the ANSI of Notepad on these PCs).</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        return Encoding.Latin1.GetString(bytes);
    }

    public static IReadOnlyList<TdkColumn> Parse(string text, string fileName)
    {
        string[]? labels = null;
        var rows = new List<(int Line, double[] Cells)>();
        var lines = text.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            var line = lines[i].Trim();
            if (line.Length == 0) continue;
            var tokens = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            var lineNo = i + 1;

            // a header is the first line, and only if it does not start with a number
            if (rows.Count == 0 && labels is null && !IsNumber(tokens[0]))
            {
                if (!tokens[0].StartsWith("Freq", StringComparison.OrdinalIgnoreCase) || tokens.Length < 2)
                    throw new TdkFormatException($"{fileName}, line {lineNo}: '{Short(line)}' is not a header (Freq <column> …) and is not a row of numbers");
                labels = tokens;
                continue;
            }

            var cells = new double[tokens.Length];
            for (var c = 0; c < tokens.Length; c++)
            {
                if (tokens[c].Contains(','))
                    throw new TdkFormatException($"{fileName}, line {lineNo}: '{tokens[c]}' has a comma — the program cannot tell if it is a decimal comma or a separator. TDK files use a decimal point and tabs");
                if (!IsNumber(tokens[c]))
                    throw new TdkFormatException($"{fileName}, line {lineNo}: '{tokens[c]}' is not a number");
                cells[c] = double.Parse(tokens[c], NumberStyles.Float, CultureInfo.InvariantCulture);
                if (!double.IsFinite(cells[c]))
                    throw new TdkFormatException($"{fileName}, line {lineNo}: '{tokens[c]}' is not a finite number");
            }
            if (!(cells[0] > 0))
                throw new TdkFormatException($"{fileName}, line {lineNo}: frequency {tokens[0]} MHz is not a positive number");

            var width = labels?.Length ?? rows.FirstOrDefault().Cells?.Length ?? cells.Length;
            if (cells.Length != width)
                throw new TdkFormatException($"{fileName}, line {lineNo}: this row has {cells.Length} column(s), but the file has {width}");
            rows.Add((lineNo, cells));
        }

        if (rows.Count == 0) throw new TdkFormatException($"{fileName}: no rows — the file is empty");
        var columns = rows[0].Cells.Length;
        if (columns < 2) throw new TdkFormatException($"{fileName}: each row has a frequency but no value");
        if (labels is null && columns > 2)
            throw new TdkFormatException($"{fileName}: the file has {columns - 1} value columns and no header line that identifies them (H, V…) — add a 'Freq<TAB>H<TAB>V' line, then import the file again");

        var result = new List<TdkColumn>();
        for (var c = 1; c < columns; c++)
            result.Add(new TdkColumn(labels is null ? "" : labels[c], rows.Select(r => (r.Cells[0], r.Cells[c])).ToList()));
        return result;
    }

    private static bool IsNumber(string token) =>
        double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out _);

    private static string Short(string s) => s.Length <= 60 ? s : s[..60] + "…";
}
