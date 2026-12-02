using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Caffeinated.Data.TdkImport;

/// <summary>
/// The check behind <see cref="TdkSetupFile"/>: every TDK run writes an .xml report adjacent to the .set that it
/// ran, and the report gives the receiver settings of each range in words. The check decodes the .set and compares
/// the two, range by range and field by field. The result tells if the reader reads that file as TDK does — for
/// any folder of runs (<c>caffeinated-import --tdk-verify</c>).
/// </summary>
public static class TdkSetupVerify
{
    public sealed class Outcome
    {
        /// <summary>(field, agreed) → how many ranges.</summary>
        public Dictionary<(string Field, bool Agreed), int> Counts { get; } = new();
        public List<string> Differences { get; } = new();
        public int Pairs { get; set; }
        public int Unreadable { get; set; }
        public int RangesChecked { get; set; }
        public int RangesNotFound { get; set; }

        public bool AllAgree => Differences.Count == 0 && Unreadable == 0 && RangesNotFound == 0;

        internal void Count(string field, bool agreed) => Counts[(field, agreed)] = Counts.GetValueOrDefault((field, agreed)) + 1;
    }

    /// <summary>The compared fields, as the report names them.</summary>
    public static readonly IReadOnlyList<string> Fields = new[] { "NumberOfSweeps", "RBW", "VBW", "SweepMeasurementTime", "Detectors", "FinalMeasTime", "TowerMethod" };

    /// <summary>Every .set below <paramref name="folder"/> that has a report with the same name adjacent to it.</summary>
    public static Outcome Folder(string folder, int maxDifferences = 50)
    {
        var outcome = new Outcome();
        foreach (var xml in Directory.EnumerateFiles(folder, "*.xml", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true }))
        {
            var set = Path.ChangeExtension(xml, ".set");
            if (!File.Exists(set)) continue;
            string report;
            try { report = File.ReadAllText(xml); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { continue; }
            // emissions runs only: a prescan or a final (the cable calibrations and site attenuation runs of TDK are different tests)
            if (!report.Contains("<TestType>Preliminary Scan</TestType>", StringComparison.Ordinal) &&
                !report.Contains("<TestType>Final Measurements</TestType>", StringComparison.Ordinal)) continue;
            outcome.Pairs++;
            Pair(set, report, outcome, maxDifferences);
        }
        return outcome;
    }

    /// <summary>One .set compared with the text of its report.</summary>
    public static void Pair(string setFile, string report, Outcome outcome, int maxDifferences = 50)
    {
        TdkSetup setup;
        XDocument doc;
        try
        {
            setup = TdkSetupFile.Read(File.ReadAllBytes(setFile));
            doc = XDocument.Parse(report);
        }
        catch (Exception ex) when (ex is FormatException or IOException or UnauthorizedAccessException or System.Xml.XmlException or ArgumentException or IndexOutOfRangeException)
        {
            outcome.Unreadable++;
            if (outcome.Differences.Count < maxDifferences) outcome.Differences.Add($"{Path.GetFileName(setFile)}: the program could not read the file — {ex.Message}");
            return;
        }
        foreach (var range in doc.Descendants("Range"))
        {
            var start = TdkSetupFile.Hz((string?)range.Element("StartFrequency") ?? "");
            var stop = TdkSetupFile.Hz((string?)range.Element("StopFrequency") ?? "");
            var receiver = range.Descendants("Device").FirstOrDefault(d => (string?)d.Element("DeviceType") == "Receiver");
            if (start is null || stop is null || receiver is null) continue;
            var decoded = setup.Ranges.FirstOrDefault(r => Math.Abs(r.StartHz - start.Value) < 1 && Math.Abs(r.StopHz - stop.Value) < 1);
            if (decoded is null)
            {
                outcome.RangesNotFound++;
                if (outcome.Differences.Count < maxDifferences) outcome.Differences.Add($"{Path.GetFileName(setFile)}: the report's range {start / 1e6:G9}–{stop / 1e6:G9} MHz is not in the decoded range table");
                continue;
            }
            outcome.RangesChecked++;
            // the method of the mast, if the report has a tower in this range (the method of the set-up is the method of the test)
            var tower = range.Descendants("Device").FirstOrDefault(d => (string?)d.Element("DeviceType") == "Tower");
            if (tower is not null && setup.Tower is { } t)
            {
                var wantMethod = Normal((string?)tower.Element("Method") ?? "");
                var agreedMethod = wantMethod == t.Method;
                outcome.Count("TowerMethod", agreedMethod);
                if (!agreedMethod && outcome.Differences.Count < maxDifferences)
                    outcome.Differences.Add($"{Path.GetFileName(setFile)} {start / 1e6:G9}–{stop / 1e6:G9} MHz: TowerMethod is '{t.Method}' in the set-up, but '{wantMethod}' in the report");
            }
            foreach (var field in Fields.Where(f => f != "TowerMethod"))
            {
                var want = Normal((string?)receiver.Element(field) ?? "");
                var got = Normal(field switch
                {
                    "NumberOfSweeps" => decoded.Sweeps.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    "RBW" => decoded.Rbw,
                    "VBW" => decoded.Vbw,
                    "SweepMeasurementTime" => decoded.SweepTime,
                    "Detectors" => string.Join(", ", decoded.Detectors),
                    _ => decoded.FinalTime,
                });
                var agreed = want == got;
                outcome.Count(field, agreed);
                if (!agreed && outcome.Differences.Count < maxDifferences)
                    outcome.Differences.Add($"{Path.GetFileName(setFile)} {start / 1e6:G9}–{stop / 1e6:G9} MHz: {field} is '{got}' in the set-up, but '{want}' in the report");
            }
        }
    }

    private static string Normal(string s) => Regex.Replace(s.Trim(), @"\s+", " ");
}
