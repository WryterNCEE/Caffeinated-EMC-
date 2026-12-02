using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.Emc32Import;

// caffeinated-import: headless EMC32 → CaffeinatedData import, the same code path as File → Import in the
// app. It is there so that a script, and not a person by hand, can build (or build again) a bench data
// folder the same way each time. It is also there so that a person can examine a cal table BEFORE
// something plays it back.
//
//   caffeinated-import <emc32-folder> <data-folder>          import everything into the store
//   caffeinated-import --report <data-folder> [name-filter]  drive/power summary of cal tables
//   caffeinated-import --tdk <tdk-factors-folder> <data-folder>
//                                                       TDK Emissions Lab antenna factors, cable
//                                                       losses, preamp gains and limit lines, and test
//                                                       set-ups (.set) as emissions templates
//   caffeinated-import --tdk-verify <tdk-data-folder>         decode every .set that has TDK's .xml report beside it
//                                                       and compare each range's receiver settings with it
//
// Read-only for EMC32 and TDK (the program never writes their files). The program never talks to an instrument.

static int Usage()
{
    Console.Error.WriteLine("usage: caffeinated-import <emc32-folder> <data-folder>");
    Console.Error.WriteLine("       caffeinated-import --report <data-folder> [name-filter]");
    Console.Error.WriteLine("       caffeinated-import --tdk <tdk-factors-folder> <data-folder>");
    Console.Error.WriteLine("       caffeinated-import --tdk-verify <tdk-data-folder>");
    return 2;
}

// the program reads and writes numbers the same with the region settings of each PC (roadmap R-4)
Invariant.PinProcess();

if (args.Length >= 2 && args[0] == "--report")
{
    // a report reads: the program reports a folder name with a typing error. It never creates that folder as an empty data folder and then gives a "report" on it
    if (!Directory.Exists(args[1])) { Console.Error.WriteLine($"the program did not find the folder: {Path.GetFullPath(args[1])}"); return 2; }
    return Report(args[1], args.Length > 2 ? args[2] : "");
}
if (args.Length == 2 && args[0] == "--tdk-verify")
{
    // reads only: the program compares TDK's runs (.set + its .xml report) and writes nothing
    if (!Directory.Exists(args[1])) { Console.Error.WriteLine($"the program did not find the folder: {Path.GetFullPath(args[1])}"); return 2; }
    var check = Caffeinated.Data.TdkImport.TdkSetupVerify.Folder(Path.GetFullPath(args[1]));
    Console.WriteLine($"{check.Pairs} run(s) with a report; {check.RangesChecked} range(s) compared; {check.RangesNotFound} report range(s) not found; {check.Unreadable} not read");
    foreach (var field in Caffeinated.Data.TdkImport.TdkSetupVerify.Fields)
        Console.WriteLine($"  {field,-22} {check.Counts.GetValueOrDefault((field, true)),6} agree  {check.Counts.GetValueOrDefault((field, false)),6} differ");
    foreach (var d in check.Differences) Console.WriteLine("  " + d);
    Console.WriteLine(check.AllAgree ? "each range agrees with the TDK report" : "NOT all ranges agree: the reader reads some files differently from TDK (refer to the lines above)");
    return check.AllAgree ? 0 : 1;
}
var tdk = args.Length > 0 && args[0] == "--tdk";
if (tdk) args = args[1..];
if (args.Length != 2) return Usage();

var source = Path.GetFullPath(args[0]);
if (!Directory.Exists(source)) { Console.Error.WriteLine($"the program did not find the folder: {source}"); return 2; }

var data = new CaffeinatedDataLayout(Path.GetFullPath(args[1]));

// one writer for each data folder (roadmap R-7): if Caffeinated EMC is open, it keeps its own copies and saves them on top of the import
CaffeinatedDataLock dataLock;
try { dataLock = CaffeinatedDataLock.Acquire(data, "caffeinated-import"); }
catch (CaffeinatedDataInUseException busy)
{
    Console.Error.WriteLine($"{data.Root} is in use{(busy.Holder is null ? "" : $" by {busy.Holder}")}.");
    Console.Error.WriteLine("Close Caffeinated EMC on that folder, then import again.");
    return 3;
}
using var releaseOnExit = dataLock;

Console.WriteLine($"import from {source}");
Console.WriteLine($"       into {data.Root}");

if (tdk) return ImportTdk(source, data);

var result = Emc32Importer.ImportFolder(source);
var log = result.SaveTo(data, new AuditLog(data)); // the lab's audit log also records an import from a script

Console.WriteLine($"  {result.CalTables.Count,5} calibration table(s)  ({result.CalTables.Count(c => c.CalLevel is not null)} with a recorded cal level)");
Console.WriteLine($"  {result.Templates.Count,5} template(s) — all review-required");
Console.WriteLine($"  {result.Setups.Count,5} hardware setup(s)");
Console.WriteLine($"  {result.CorrectionTables.Count,5} correction table(s)");
Console.WriteLine($"  {result.FrequencyLists.Count,5} frequency list(s)");
Console.WriteLine($"  {result.Written,5} new file(s) written");
if (result.Kept > 0)
    Console.WriteLine($"  {result.Kept,5} already in the store, and the program kept them as they were (an import never overwrites; the log gives their names)");
Console.WriteLine($"log: {log}");
if (result.Written == 0 && result.Kept == 0)
{
    Console.Error.WriteLine("The program imported NOTHING: it found no EMC32 file that Caffeinated EMC can read in that folder (the log shows what the program examined).");
    return 1;
}
return 0;

static int ImportTdk(string source, CaffeinatedDataLayout data)
{
    var result = Caffeinated.Data.TdkImport.TdkImporter.ImportFolder(source);
    var log = result.SaveTo(data, new AuditLog(data));
    foreach (var kind in Enum.GetValues<EmissionsFactorKind>())
        Console.WriteLine($"  {result.Factors.Count(f => f.Kind == kind),5} {EmissionsFactorKinds.Describe(kind)}");
    Console.WriteLine($"  {result.Limits.Count,5} limit line(s)");
    Console.WriteLine($"  {result.Templates.Count,5} emissions template(s) from TDK test set-ups (.set) — examine each template in the editor before you run it");
    Console.WriteLine($"  {result.Refused + result.TemplatesRefused,5} file(s) refused — the log gives the cause for each line");
    Console.WriteLine($"  {result.Written,5} new file(s) written");
    if (result.Kept > 0)
        Console.WriteLine($"  {result.Kept,5} already in the store, and the program kept them as they were (an import never overwrites; the log gives their names)");
    Console.WriteLine($"log: {log}");
    if (result.Written == 0 && result.Kept == 0)
    {
        Console.Error.WriteLine("The program imported NOTHING: it found no TDK factor, limit or test set-up that Caffeinated EMC can read in that folder (the log shows what the program examined).");
        return 1;
    }
    return 0;
}

static int Report(string dataFolder, string filter)
{
    var data = new CaffeinatedDataLayout(Path.GetFullPath(dataFolder));
    var ci = CultureInfo.InvariantCulture;
    var shown = 0;

    foreach (var file in Directory.EnumerateFiles(data.Tables, "*.cal.json").OrderBy(f => f, StringComparer.OrdinalIgnoreCase))
    {
        CalTable cal;
        try { cal = JsonStore.Load<CalTable>(file); } catch { continue; }
        if (filter.Length > 0 && !cal.Name.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
        if (cal.Points.Count == 0) continue;
        shown++;

        var pts = cal.Points.OrderBy(p => p.FrequencyHz).ToList();
        var hottest = pts.MaxBy(p => p.GeneratorLevelDbm)!;
        Console.WriteLine();
        Console.WriteLine($"{cal.Name}");
        Console.WriteLine(string.Format(ci,
            "  {0} pts, {1:F1}–{2:F1} MHz, cal level {3}, recorded {4:yyyy-MM-dd} ({5} days ago)",
            pts.Count, pts[0].FrequencyHz / 1e6, pts[^1].FrequencyHz / 1e6,
            cal.CalLevel?.ToString("G4", ci) ?? "UNKNOWN", cal.PerformedAt, cal.AgeDays));
        Console.WriteLine(string.Format(ci,
            "  drive dBm: min {0:F2}  median {1:F2}  max {2:F2} (at {3:F3} MHz)",
            pts.Min(p => p.GeneratorLevelDbm),
            pts.Select(p => p.GeneratorLevelDbm).OrderBy(v => v).ElementAt(pts.Count / 2),
            hottest.GeneratorLevelDbm, hottest.FrequencyHz / 1e6));
        Console.WriteLine(string.Format(ci,
            "  forward W: max {0:F1}   (80 % AM peak ×3.24 = {1:F1} W)",
            pts.Max(p => p.ForwardPowerW), pts.Max(p => p.ForwardPowerW) * Rf.AmPeakPowerFactor(80)));
        foreach (var ceiling in new[] { 0.0, 5.0, 10.0 })
        {
            var over = pts.Where(p => p.GeneratorLevelDbm > ceiling).ToList();
            if (over.Count > 0)
                Console.WriteLine(string.Format(ci, "  above {0,4:F1} dBm: {1,3} pts  ({2:F1}–{3:F1} MHz)",
                    ceiling, over.Count, over[0].FrequencyHz / 1e6, over[^1].FrequencyHz / 1e6));
        }
    }

    if (shown == 0) Console.WriteLine($"no cal tables that match '{filter}' in {data.Tables}");
    return 0;
}
