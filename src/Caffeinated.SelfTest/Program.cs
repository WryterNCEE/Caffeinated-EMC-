using System.Reflection;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.SelfTest;

// caffeinated-selftest — read-only bench confidence check (design-plan §12.6, §14).
// Run it before a session, or as a smoke test of a newly unzipped Caffeinated EMC version.
// Exit code: 0 = all checks passed, 1 = at least one failure.

// the program reads and writes numbers the same with the region settings of each PC (roadmap R-4)
Invariant.PinProcess();

// the records use µ, · and →; a cp1252 console prints them as ?
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* a redirected or unusual console keeps its own encoding */ }

var version = Assembly.GetExecutingAssembly()
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "?";

// An argument that Caffeinated EMC does not know never goes on to the bench check (which contacts instruments):
// the program gives the usage and exit 2. That includes every incorrect spelling of an option ("--ofline",
// "-offline", "/offline"), a mode that is not the first word ("--offline --verify" ran the bench check), and a
// word alone where no mode takes a word ("offline"). All of this occurs before the program touches the data
// folder: --help creates nothing.
var knownFlags = new[] { "--verify", "--validate", "--offline", "--clip", "--rois", "--expect" };
var modes = new[] { "--verify", "--validate", "--clip" };
if (args.Any(a => a is "--help" or "-h" or "/?"))
{
    Console.WriteLine(Usage());
    return 0;
}
static bool LooksLikeAnOption(string a) =>
    a.StartsWith('-') || (a.StartsWith('/') && a.Length > 1 && a.Skip(1).All(char.IsLetter) && !Directory.Exists(a) && !File.Exists(a));
if (args.FirstOrDefault(a => LooksLikeAnOption(a) && !knownFlags.Contains(a, StringComparer.OrdinalIgnoreCase)) is { } unknown)
{
    Console.Error.WriteLine($"caffeinated-selftest: unknown option '{unknown}'");
    Console.Error.WriteLine(Usage());
    return 2;
}
if (args.Skip(1).FirstOrDefault(a => modes.Contains(a, StringComparer.OrdinalIgnoreCase)) is { } late)
{
    Console.Error.WriteLine($"caffeinated-selftest: '{late}' must be the first argument");
    Console.Error.WriteLine(Usage());
    return 2;
}
if (!(args.Length > 0 && modes.Contains(args[0], StringComparer.OrdinalIgnoreCase)) &&
    args.FirstOrDefault(a => !LooksLikeAnOption(a)) is { } stray)
{
    Console.Error.WriteLine($"caffeinated-selftest: unexpected argument '{stray}'");
    Console.Error.WriteLine(Usage());
    return 2;
}
var data = CaffeinatedDataLayout.Resolve(AppContext.BaseDirectory);

static string Usage() => """
    usage: caffeinated-selftest                     bench confidence check (read-only; contacts the instruments)
           caffeinated-selftest --offline           the same check, but the program contacts no instrument
           caffeinated-selftest --verify [folder]   re-hash one record, or each record in CaffeinatedData\Results
           caffeinated-selftest --validate [folder] the software validation record
           caffeinated-selftest --clip <video> --rois <video.rois.json> [--expect <events.json>]
                                            run the EUT camera detectors on recorded video and give them a score
    """;

// caffeinated-selftest --verify [session folder | Results root]: re-hash every record against its
// manifest.sha256 (17025 7.11.3 tamper evidence). Read-only, the same as everything else here.
if (args.Length > 0 && args[0].Equals("--verify", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"caffeinated-selftest {version} — verify records");
    var records = RecordSettings.Load(data);
    return SessionVerifyCommand.Run(args.Length > 1 ? args[1] : data.Results, new AuditLog(data), records.AnchorFolder,
                                    new[] { data.Results, SessionArchive.ArchiveRoot(data) }, records.LoadError);
}

// caffeinated-selftest --validate [folder]: the software validation record (17025 7.11.2). It contains fixed checks
// against the virtual bench and the shipped data, with answers that a person can calculate by hand. The program
// writes it to a file
if (args.Length > 0 && args[0].Equals("--validate", StringComparison.OrdinalIgnoreCase))
    return ValidationCommand.Run(args.Length > 1 ? args[1] : Path.Combine(data.Root, "Validation"));

// caffeinated-selftest --clip <video> --rois <rois.json> [--expect <events.json>]: the camera detectors on recorded video,
// with a score against the events that a person marked in it. It reads files only and contacts nothing
if (args.Length > 0 && args[0].Equals("--clip", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine($"caffeinated-selftest {version} — EUT camera detectors on a clip");
    string? After(string flag) { var i = Array.FindIndex(args, a => a.Equals(flag, StringComparison.OrdinalIgnoreCase)); return i >= 0 && i + 1 < args.Length ? args[i + 1] : null; }
    return ClipCheckCommand.Run(After("--clip"), After("--rois"), After("--expect"));
}

// caffeinated-selftest --offline: data, bindings and plans only. The program sends nothing to any instrument. This is
// for a PC where EMC32 or a run owns the bus, or for a copy of a lab's CaffeinatedData that a person examines in a
// different location
var offline = args.Any(a => a.Equals("--offline", StringComparison.OrdinalIgnoreCase));

// one bus owner: if a Caffeinated EMC has this data folder open (it is possible that its run holds the instruments),
// or if EMC32 is running, the check contacts no instrument and tells why. Before, it sent a query to all of them
string? offlineBecause = null;
if (!offline && CaffeinatedDataLock.HeldBy(data) is { } holder)
    offlineBecause = $"Caffeinated EMC has this data folder open ({holder}); a second program on the bus can disturb its run";
else if (!offline && System.Diagnostics.Process.GetProcessesByName("EMC32").Length > 0)
    offlineBecause = "EMC32 is running and controls the bus";
if (offlineBecause is not null) offline = true;

Console.WriteLine($"caffeinated-selftest {version}{(offline ? " (offline: the program contacts no instrument)" : "")}");
if (offlineBecause is not null)
    Console.WriteLine($"  offline because {offlineBecause}. Close it and run the self-test again to do a check of the instruments.");
Console.WriteLine($"CaffeinatedData: {data.Root}");
if (data.FallbackReason is { } why) Console.WriteLine($"  per-user fallback (roadmap A-2): {why}");
Console.WriteLine();

var results = new List<CheckResult>();

// a lab's data is adjacent to caffeinated.exe, but this account cannot write it: the app shows the fallback, not that data
if (data.FallbackHidesData)
    results.Add(new CheckResult("store", "data folder", false, data.FallbackReason!));

// the same loader as the app: a file that it cannot read, or a second file for one id, is a finding here
var store = LabStore.Load(data);
foreach (var problem in store.Problems)
    results.Add(new CheckResult("store", Path.GetFileName(problem.File), false, problem.Reason));
var devices = store.Devices;
var setups = store.Setups;
var cals = store.Cals;
var templates = store.Templates;
var corrections = store.Corrections;
var gainReferences = store.GainReferences;

Console.WriteLine($"Loaded: {devices.Count} devices, {setups.Count} setups, {cals.Count} cal tables, " +
                  $"{corrections.Count} correction tables, {templates.Count} templates");

Console.WriteLine();

results.AddRange(SelfTestRunner.Run(devices, setups, cals, templates, corrections: corrections, gainReferences: gainReferences,
    probeInstruments: !offline, linearity: store.LinearityRecords, preChecks: store.PreChecks));

var failed = 0;
foreach (var r in results)
{
    Console.ForegroundColor = r.Ok ? ConsoleColor.Green : ConsoleColor.Red;
    Console.Write(r.Ok ? "[ OK ] " : "[FAIL] ");
    Console.ResetColor();
    Console.WriteLine($"{r.Area,-9} {r.Subject,-24} {r.Detail}");
    if (!r.Ok) failed++;
}

Console.WriteLine();
if (results.Count == 0)
{
    // an empty data folder (a new unzip with no CAFFEINATED_DATA, or a CAFFEINATED_DATA with a typing error): the
    // program checked nothing, and "All 0 checks passed" with exit 0 says the opposite
    Console.WriteLine($"The program checked NOTHING: {data.Root} contains no devices, setups or templates.");
    Console.WriteLine("Set CAFFEINATED_DATA to the data folder of the lab (or run this program from the folder that contains the data folder), then do the check again.");
    return 2;
}
Console.WriteLine(failed == 0
    ? $"All {results.Count} checks passed."
    : $"{failed} of {results.Count} checks FAILED.");
return failed == 0 ? 0 : 1;
