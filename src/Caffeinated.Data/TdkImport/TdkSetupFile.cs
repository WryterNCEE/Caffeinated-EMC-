using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Caffeinated.Data.TdkImport;

/// <summary>One frequency range of a TDK test set-up as its .set file contains it, with the choices of the receiver as TDK names them.</summary>
/// <param name="Rbw">"120 kHz", "1 MHz", … or "Auto".</param>
/// <param name="Vbw">"1 MHz", "3 MHz", … or "Auto".</param>
/// <param name="SweepTime">The sweep (measurement) time of the prescan: "Auto", "100 s", "50 ms" …</param>
/// <param name="FinalTime">The final measurement time: "5 s", "Auto" …</param>
/// <param name="Sweeps">The number of sweeps (the max hold of TDK at a position).</param>
/// <param name="Detectors">The detector names of TDK: PEAK, AVG, QP, RMS, CISPR AVG, CISPR RMS.</param>
/// <param name="Input">The receiver input choice of TDK: "1, EMI, AC", "2, EMI, AC", "1, EMI, DC" …</param>
/// <param name="StepMethod">The code of TDK for the frequency step method (0 = linear, the step in <paramref name="StepHz"/>).</param>
/// <param name="Antenna">The display name of the transducer ("AR AT4640"); "" if there is none.</param>
/// <param name="Files">The factor files that the range names, as TDK has them (UNC or drive paths): antenna (.trf), cables (.clf), preamps (.pag), filters (.flr) …</param>
public sealed record TdkRangeSetup(double StartHz, double StopHz, double StepHz, int StepMethod, string Rbw, string Vbw, string SweepTime, string FinalTime,
                                   int Sweeps, IReadOnlyList<string> Detectors, string Input, string Antenna, IReadOnlyList<string> Files)
{
    /// <summary>TDK measures this range on the second RF input of the receiver.</summary>
    public bool OnInputTwo => Input.TrimStart().StartsWith("2", StringComparison.Ordinal);
}

/// <summary>The mast as a TDK test set-up contains it.</summary>
/// <param name="Method">"Fixed", "Range" (stepped from low to high), "Continuous" — the tower method of TDK (the first of two ids 0x06E2/E3/E4 after the values; compared with the run reports); "" if not found.</param>
public sealed record TdkTowerSetup(double HighM, double LowHorizontalM, double LowVerticalM, double StepM, double PositionM, string Method = "");

/// <summary>
/// The turntable as a TDK test set-up contains it: its method by the ids of the mast, and its stop, start, step and position —
/// in the sequence of the mast (the highest first, then the lows, the step, the position), each a tagged record ("4b 00 xx 00", 8 bytes, the double).
/// The reports of TDK never record the turntable. Thus the reader reads this by that analogy, and it was not compared with the reports. Every one of
/// the 131 templates of the lab has 0–360°, with a 90° step where the method is range (the example of the manual itself).
/// </summary>
public sealed record TdkTurntableSetup(string Method, double StartDeg, double StopDeg, double StepDeg, double PositionDeg);

/// <summary>A TDK Emissions Lab test set-up (.set): what Caffeinated EMC can read of it.</summary>
public sealed class TdkSetup
{
    public string Version { get; init; } = "";
    public string Notes { get; init; } = "";
    public string TestTitle { get; init; } = "";
    /// <summary>The limit files, in the sequence of TDK (the first is the limit of the prescan).</summary>
    public List<string> LimitFiles { get; } = new();
    public List<TdkRangeSetup> Ranges { get; } = new();
    public TdkTowerSetup? Tower { get; init; }

    /// <summary>The turntable (null if the set-up has none or if its values are not valid as angles). Not compared with the reports of TDK: they never record it.</summary>
    public TdkTurntableSetup? Turntable { get; init; }

    /// <summary>The method of the turntable ("Fixed", "Range", "Continuous"; "" if not found).</summary>
    public string TurntableMethod => Turntable?.Method ?? "";

    /// <summary>The frequency span of the test as the graph of the set-up has it (start, stop, Hz); null if the graph does not give it.</summary>
    public (double StartHz, double StopHz)? Span { get; set; }

    /// <summary>What the reader did that the import should say (ranges outside the span of the test omitted, ranges selected by the span).</summary>
    public List<string> ReadNotes { get; } = new();
}

/// <summary>
/// A reader for TDK Emissions Lab test set-ups (.set; the file starts with its version, "21.25.00.00", and
/// "TDKSTDEM"). The file is MFC object serialisation, with no published layout. The content that this reader reads was
/// decoded on 2026-10-24 with the run reports of TDK — every run writes an .xml report adjacent to the .set that it ran.
/// It was compared field by field on 88 report/.set pairs from the Data folder of the lab (59 ranges: RBW, VBW, sweeps,
/// sweep time, detectors, final time all agree; the start and stop of the ranges in all 88): see
/// docs/emissions-tdk-import.md and <c>caffeinated-import --tdk-verify</c>, which repeats the check for any folder of runs
/// (also the method of the mast). What it does not read: the attenuation, preamp and reference level of the receiver (TDK
/// keeps them in its analyzer states).
/// </summary>
public static class TdkSetupFile
{
    /// <summary>The word array of the receiver block (the detector resource ids of TDK, the same in every file): its end is the anchor for the choices of the range.</summary>
    private static readonly byte[] ChoiceAnchor = Convert.FromHexString("090029052A052B052C052F0530052D052E053105");

    /// <summary>The detector numbers of TDK, as stored after the choices.</summary>
    public static readonly IReadOnlyList<string> DetectorNames = new[] { "PEAK", "AVG", "QP", "RMS", "CISPR AVG", "CISPR RMS" };

    /// <summary>The file names that Caffeinated EMC knows as factor tables or filters, by extension.</summary>
    private static readonly string[] FactorExtensions = { ".trf", ".clf", ".pag", ".flr", ".fac" };

    public static bool LooksLikeSetup(byte[] b) =>
        b.Length > 24 && b[0] is > 0 and < 32 && Encoding.Latin1.GetString(b, 1, Math.Min(b[0], b.Length - 1)).Count(c => c == '.') == 3 &&
        Encoding.Latin1.GetString(b, 0, Math.Min(b.Length, 64)).Contains("TDKSTDEM", StringComparison.Ordinal);

    /// <summary>Reads a set-up. Throws <see cref="FormatException"/> with the reason if Caffeinated EMC cannot read the file.</summary>
    public static TdkSetup Read(byte[] b)
    {
        if (!LooksLikeSetup(b)) throw new FormatException("the file is not a TDK Emissions Lab test set-up (it has no \"TDKSTDEM\" header)");
        var (version, _) = CString(b, 0);
        var head = IndexOf(b, Encoding.ASCII.GetBytes("CSequence"), 0);
        if (head < 0) throw new FormatException("the file contains no test sequence");

        // the strings of the header: the notes (the last string before the "Notes:" label), the custom entries, the limit files
        var strings = HeaderStrings(b, head);
        var notes = "";
        var title = "";
        for (var i = 0; i < strings.Count; i++)
            if (strings[i] == "Test title:" && i + 1 < strings.Count && !strings[i + 1].EndsWith(':')) title = strings[i + 1];
        notes = HeaderNotes(b);
        var setup = new TdkSetup { Version = version, Notes = notes.Replace("\r\n", "\n").Trim(), TestTitle = title, Tower = Tower(b), Turntable = Turntable(b) };
        foreach (var s in strings)
            if (s.EndsWith(".lim", StringComparison.OrdinalIgnoreCase) && (s.Contains('\\') || s.Contains('/')) && !setup.LimitFiles.Contains(s))
                setup.LimitFiles.Add(s);

        var anchors = AllIndexesOf(b, ChoiceAnchor).Select(i => i + ChoiceAnchor.Length).ToList();
        if (anchors.Count == 0) throw new FormatException("the file contains no receiver set-up — it is not an emissions test (for example, it is a calibration, a site attenuation or an antenna pattern)");
        var table = RangeTable(b) ?? throw new FormatException("the program found no frequency-range table");
        var options = AllIndexesOf(b, Encoding.ASCII.GetBytes("Range Options"));
        // the span of the test, if the graph gives it: the range list of TDK can contain ranges outside the span (a
        // 30 MHz–1 GHz test with a list that still has 150 kHz–30 MHz and 1–18 GHz), with one set-up for each range of the test
        setup.Span = GraphSpan(b, table);
        var rows = Enumerable.Range(0, table.Count).ToList();
        if (setup.Span is { } span)
        {
            var inside = rows.Where(k => table[k].Start >= span.StartHz - 1 && table[k].Stop <= span.StopHz + 1).ToList();
            // only if the list has more ranges than set-ups: if every range has its own set-up, the reader keeps all (a
            // graph can show a part of a test — 9 of 211 checked runs measured a range outside the span of their graph)
            if (anchors.Count < table.Count && inside.Count == anchors.Count)
            {
                setup.ReadNotes.Add($"TDK's range list also has {table.Count - inside.Count} range(s) without a set-up, outside the test's span ({span.StartHz / 1e6:G9}–{span.StopHz / 1e6:G9} MHz, as its graph has it): left out");
                rows = inside;
            }
        }
        if (anchors.Count != rows.Count)
            throw new FormatException($"TDK's range list ({table.Count} range(s){(setup.Span is null ? "" : ", " + rows.Count + " in the test's span")}) and its range set-ups ({anchors.Count}) " +
                                      "do not pair one to one — Caffeinated EMC cannot identify the settings of each range (make this test again in the editor)");

        var previous = 0;
        for (var k = 0; k < rows.Count; k++)
        {
            var a = anchors[k];
            if (a + 53 > b.Length) throw new FormatException($"range {k + 1}: the file ends inside its receiver set-up (truncated)");
            var lists = StringLists(b, Math.Max(previous, a - ChoiceAnchor.Length - 3000), a - ChoiceAnchor.Length);
            previous = a;
            var rbw = lists.FirstOrDefault(l => l.Contains("120 kHz") && l.Contains("9 kHz"));
            var vbw = lists.FirstOrDefault(l => !ReferenceEquals(l, rbw) && l.Any(x => x.EndsWith("Hz", StringComparison.Ordinal)));
            var times = lists.FirstOrDefault(l => l.Any(x => x.EndsWith(" s", StringComparison.Ordinal)) && l.Any(x => x.EndsWith(" ms", StringComparison.Ordinal)));
            var inputs = lists.FirstOrDefault(l => l.Any(x => x.Contains("EMI", StringComparison.Ordinal)));
            if (rbw is null || vbw is null || times is null)
                throw new FormatException($"range {k + 1}: the receiver's choice lists were not found");
            string Pick(List<string>? list, int i) => list is not null && i < list.Count ? list[i] : $"#{i}";
            var count = b[a + 14];
            if (count is 0 or > 6) throw new FormatException($"range {k + 1}: {count} detectors — Caffeinated EMC was not tested with this number of detectors");
            var detectors = Enumerable.Range(0, count).Select(i => b[a + 47 + i] < DetectorNames.Count ? DetectorNames[b[a + 47 + i]] : $"#{b[a + 47 + i]}").ToList();

            // the devices of the range: between its "Range Options" and the "Range Options" of the next range
            var from = options.Count > 0 ? options.LastOrDefault(o => o < a, 0) : k > 0 ? anchors[k - 1] : 0;
            var to = options.Count > 0 ? options.FirstOrDefault(o => o > a, b.Length) : k + 1 < anchors.Count ? anchors[k + 1] - ChoiceAnchor.Length : b.Length;
            var (start, stop, step, method) = table[rows[k]];
            // the sweeps are 16-bit (a run of 1000 sweeps read 232 from only its low byte)
            setup.Ranges.Add(new TdkRangeSetup(start, stop, step, method, Pick(rbw, b[a + 5]), Pick(vbw, b[a + 6]), Pick(times, b[a + 8]), Pick(times, b[a + 9]),
                BitConverter.ToUInt16(b, a + 15), detectors, Pick(inputs, b[a + 4]), Antenna(b, from, to), Files(b, from, to)));
        }
        return setup;
    }

    // ---- the pieces ----

    /// <summary>An MFC CString at <paramref name="i"/>: a length byte (0xFF: a 16-bit length follows), then the bytes.</summary>
    /// <summary>
    /// The notes of the set-up, read in the sequence of the header: the version, "TDKSTDEM", two bytes, then three strings
    /// — a date, a time (the two are empty in a set-up that never ran) and the notes — and the "Notes:" label. Each string
    /// has a length prefix, and an empty string is a single 0. Thus empty notes are "" (not the time or "TDKSTDEM" before
    /// them, which a search for the readable text before the label took as the notes). A header with a different layout
    /// gives "".
    /// </summary>
    private static string HeaderNotes(byte[] b)
    {
        try
        {
            var (_, i) = CString(b, 0);
            var (magic, next) = CString(b, i);
            if (magic != "TDKSTDEM") return "";
            i = next + 2;
            var said = new List<string>();
            for (var k = 0; k < 4 && i < b.Length; k++)
            {
                var (s, after) = CString(b, i);
                if (s == "Notes:") return said.Count == 3 ? said[2] : "";
                said.Add(s);
                i = after;
            }
        }
        catch (FormatException) { }
        return "";
    }

    private static (string Text, int Next) CString(byte[] b, int i)
    {
        int n = b[i++];
        if (n == 0xFF)
        {
            n = BitConverter.ToUInt16(b, i);
            i += 2;
        }
        if (i + n > b.Length) throw new FormatException("a string continues after the end of the file");
        return (Encoding.Latin1.GetString(b, i, n), i + n);
    }

    /// <summary>The readable strings of the header, in sequence (each a full CString: its length byte agrees with its text).</summary>
    private static List<string> HeaderStrings(byte[] b, int end)
    {
        var list = new List<string>();
        var i = 1;
        while (i < end)
        {
            var n = b[i];
            var len = n == 0xFF && i + 2 < end ? BitConverter.ToUInt16(b, i + 1) : n;
            var at = n == 0xFF ? i + 3 : i + 1;
            if (len >= 2 && at + len <= end && Printable(b, at, len, latin: true))
            {
                list.Add(Encoding.Latin1.GetString(b, at, len));
                i = at + len;
                continue;
            }
            i++;
        }
        return list;
    }

    /// <param name="latin">Text that a user typed (notes, titles): µ, °, ± and equivalent characters (0xA0–0xFF) are also permitted.</param>
    private static bool Printable(byte[] b, int at, int len, bool latin = false)
    {
        for (var k = at; k < at + len; k++)
            if (b[k] is < 0x20 and not (0x0D or 0x0A or 0x09) || (b[k] > 0x7E && !(latin && b[k] >= 0xA0))) return false;
        return true;
    }

    /// <summary>
    /// The ranges: near the end of the file, a 32-bit count and then, for each range, start, stop and step (doubles, Hz)
    /// and the step method (int32). The reader uses the longest table of this type in the last 64 kB (it is possible to
    /// read a shorter table inside it).
    /// </summary>
    private static List<(double Start, double Stop, double Step, int Method)>? RangeTable(byte[] b)
    {
        List<(double, double, double, int)>? best = null;
        for (var i = b.Length - 32; i >= Math.Max(0, b.Length - 65536); i--)
        {
            var n = BitConverter.ToInt32(b, i);
            if (n is < 1 or > 40 || i + 4 + n * 28 > b.Length) continue;
            var rows = new List<(double, double, double, int)>(n);
            for (var k = 0; k < n; k++)
            {
                var o = i + 4 + k * 28;
                double start = BitConverter.ToDouble(b, o), stop = BitConverter.ToDouble(b, o + 8), step = BitConverter.ToDouble(b, o + 16);
                var method = BitConverter.ToInt32(b, o + 24);
                if (!(start >= 1e3 && start < stop && stop <= 1.1e11 && step >= 0 && step <= stop - start && method is >= 0 and <= 10)) { rows = null; break; }
                rows.Add((start, stop, step, method));
            }
            if (rows is not null && (best is null || rows.Count > best.Count)) best = rows;
        }
        return best;
    }

    /// <summary>
    /// The span of the test from its first graph: after "CGraphView", the first pair of doubles that are the start of a
    /// range and the stop of a range in MHz (the frequency axis). Null if the graph does not contain one.
    /// </summary>
    private static (double StartHz, double StopHz)? GraphSpan(byte[] b, List<(double Start, double Stop, double Step, int Method)> table)
    {
        var g = IndexOf(b, Encoding.ASCII.GetBytes("CGraphView"), 0);
        if (g < 0) return null;
        var starts = table.Select(t => t.Start / 1e6).ToHashSet();
        var stops = table.Select(t => t.Stop / 1e6).ToHashSet();
        for (var i = g; i < Math.Min(b.Length - 16, g + 4000); i++)
        {
            double a = BitConverter.ToDouble(b, i), z = BitConverter.ToDouble(b, i + 8);
            if (a < z && starts.Contains(a) && stops.Contains(z)) return (a * 1e6, z * 1e6);
        }
        return null;
    }

    /// <summary>The choice lists before the choices of a range: a 16-bit count, then that number of short printable CStrings.</summary>
    private static List<List<string>> StringLists(byte[] b, int from, int to)
    {
        var found = new List<List<string>>();
        var i = Math.Max(0, from);
        while (i < to - 3)
        {
            int c = BitConverter.ToUInt16(b, i);
            if (c is >= 2 and <= 64)
            {
                var j = i + 2;
                var items = new List<string>();
                var ok = true;
                for (var k = 0; k < c && ok; k++)
                {
                    if (j >= to || b[j] == 0 || b[j] > 40 || j + 1 + b[j] > to || !Printable(b, j + 1, b[j])) { ok = false; break; }
                    items.Add(Encoding.Latin1.GetString(b, j + 1, b[j]));
                    j += 1 + b[j];
                }
                if (ok)
                {
                    found.Add(items);
                    i = j;
                    continue;
                }
            }
            i++;
        }
        return found;
    }

    /// <summary>
    /// The display name of the transducer: TDK writes the model of a device as "none" and then its name ("\x04none\x09AR AT4640"),
    /// a few bytes before the "Transducer" label — the last pair of this type before the label is the pair of the antenna.
    /// </summary>
    private static string Antenna(byte[] b, int from, int to)
    {
        var label = IndexOf(b, Encoding.ASCII.GetBytes("\nTransducer"), from);
        if (label < 0 || label >= to) return "";
        var none = -1;
        for (var i = IndexOf(b, Encoding.ASCII.GetBytes("\u0004none"), from); i >= 0 && i < label; i = IndexOf(b, Encoding.ASCII.GetBytes("\u0004none"), i + 1)) none = i;
        if (none < 0 || none + 5 >= label) return "";
        var at = none + 5;
        int len = b[at];
        return len is > 0 and <= 80 && at + 1 + len <= label && Printable(b, at + 1, len) ? Encoding.Latin1.GetString(b, at + 1, len).Trim() : "";
    }

    /// <summary>
    /// The factor files that a range names: each is a CString (its length byte, then printable text, 0xFF + a 16-bit length for a
    /// long string) that is a path — "\\server\…" or "X:\…" — with a factor extension at its end.
    /// </summary>
    private static List<string> Files(byte[] b, int from, int to)
    {
        var files = new List<string>();
        for (var i = Math.Max(0, from); i < to - 4; i++)
        {
            int len = b[i], at = i + 1;
            if (len == 0xFF) { len = BitConverter.ToUInt16(b, i + 1); at = i + 3; }
            if (len < 8 || at + len > to) continue;
            var starts = (b[at] == '\\' && b[at + 1] == '\\') || (b[at + 1] == ':' && b[at + 2] == '\\' && char.IsAsciiLetter((char)b[at]));
            if (!starts || !Printable(b, at, len, latin: true)) continue;
            var path = Encoding.Latin1.GetString(b, at, len);
            if (FactorExtensions.Any(e => path.EndsWith(e, StringComparison.OrdinalIgnoreCase)) && !files.Contains(path)) files.Add(path);
            i = at + len - 1;
        }
        return files;
    }

    /// <summary>The mast of the test: after the first "Tower" device name, the highest position, then (20 bytes apart) the horizontal and vertical lows, the step and the fixed position, m.</summary>
    private static TdkTowerSetup? Tower(byte[] b)
    {
        var name = IndexOf(b, Encoding.ASCII.GetBytes("\u0005Tower"), 0);
        if (name < 0 || name + 6 + 88 > b.Length) return null;
        var o = name + 6;
        double At(int k) => BitConverter.ToDouble(b, o + k);
        var t = new TdkTowerSetup(At(0), At(20), At(40), At(60), At(80), Method(b, o + 88, 700, second: false));
        return new[] { t.HighM, t.LowHorizontalM, t.LowVerticalM, t.PositionM }.All(v => v is >= 0.5 and <= 10) && t.StepM is >= 0 and <= 10 ? t : null;
    }

    /// <summary>The positioner method ids of TDK (decoded 2026-10-24 with the tower Method of the reports): 0x06E2 fixed, 0x06E3 range, 0x06E4 continuous.</summary>
    private static string MethodName(int id) => id switch { 0x06E2 => "Fixed", 0x06E3 => "Range", 0x06E4 => "Continuous", _ => "" };

    /// <summary>
    /// The method id not more than <paramref name="window"/> bytes from <paramref name="from"/>: the id of the mast is the first
    /// of two ids, the id of the turntable is the second of a pair; "" if there is none.
    /// </summary>
    private static string Method(byte[] b, int from, int window, bool second)
    {
        for (var i = from; i < Math.Min(b.Length - 8, from + window); i++)
        {
            int a = BitConverter.ToInt32(b, i), c = BitConverter.ToInt32(b, i + 4);
            // the mast: two ids, the method first ("e2 06 00 00 e3 06 00 00": fixed); the turntable: an id after a different number ("fd 05 00 00 e4 06 00 00")
            if (!second && MethodName(a) is { Length: > 0 } mast && MethodName(c).Length > 0) return mast;
            if (second && a is > 0x0500 and < 0x0800 && MethodName(a).Length == 0 && MethodName(c) is { Length: > 0 } table) return table;
        }
        return "";
    }

    /// <summary>
    /// The turntable: after its device name, its value records (a 4-byte tag "4b 00 xx 00", 8 bytes, the double) — stop,
    /// start, a second start, step, position — and its method, the second of a pair of ids ("fd 05 00 00 e4 06 00 00").
    /// </summary>
    private static TdkTurntableSetup? Turntable(byte[] b)
    {
        var name = IndexOf(b, Encoding.ASCII.GetBytes("\tTurntable"), 0);
        if (name < 0) return null;
        var o = name + 10;
        var values = new List<double>();
        for (var i = o; i < Math.Min(b.Length - 20, o + 420) && values.Count < 5; i++)
            if (b[i] == 0x4b && b[i + 1] == 0 && b[i + 3] == 0)
            {
                values.Add(BitConverter.ToDouble(b, i + 12));
                i += 19;
            }
        var method = Method(b, o, 400, second: true);
        if (values.Count < 5 || values.Any(v => !double.IsFinite(v) || v < -720 || v > 720)) return method.Length > 0 ? new TdkTurntableSetup(method, 0, 0, 0, 0) : null;
        return new TdkTurntableSetup(method, values[1], values[0], values[3], values[4]);
    }

    private static int IndexOf(byte[] b, byte[] pattern, int from) => b.AsSpan(Math.Max(0, from)).IndexOf(pattern) is var i and >= 0 ? i + Math.Max(0, from) : -1;

    private static List<int> AllIndexesOf(byte[] b, byte[] pattern)
    {
        var list = new List<int>();
        for (var i = IndexOf(b, pattern, 0); i >= 0; i = IndexOf(b, pattern, i + 1)) list.Add(i);
        return list;
    }

    // ---- TDK's value texts ----

    /// <summary>"120 kHz" → 120000; null for "Auto" or anything else.</summary>
    public static double? Hz(string text)
    {
        var m = Regex.Match(text.Trim(), @"^([\d.]+)\s*(Hz|kHz|MHz|GHz)$", RegexOptions.IgnoreCase);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        return v * m.Groups[2].Value.ToLowerInvariant() switch { "khz" => 1e3, "mhz" => 1e6, "ghz" => 1e9, _ => 1 };
    }

    /// <summary>"100 s", "50 ms", "100 us" → seconds; null for "Auto" or anything else.</summary>
    public static double? Seconds(string text)
    {
        var m = Regex.Match(text.Trim(), @"^([\d.]+)\s*(us|ms|s)$", RegexOptions.IgnoreCase);
        if (!m.Success || !double.TryParse(m.Groups[1].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var v)) return null;
        return v * m.Groups[2].Value.ToLowerInvariant() switch { "us" => 1e-6, "ms" => 1e-3, _ => 1 };
    }
}
