using System.Diagnostics;
using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

// caffeinated-emissions: radiated-emissions scans on the Keysight N9038A MXE, from a template. The factors and the limit
// lines of the template come from CaffeinatedData (caffeinated-import --tdk). PRELIMINARY: not validated, not on the scope of accreditation.
//
//   caffeinated-emissions check [<receiver>] [--positioner <ch>]     read-only look at the receiver and/or mast and turntable
//   caffeinated-emissions plan <template> [--data <CaffeinatedData>]        what a run would do, refuse or warn about (no instrument)
//   caffeinated-emissions paths [--init] [--data <CaffeinatedData>]         the equipment register: signal paths, their calibrations and equipment
//   caffeinated-emissions rehearse <template> [--review] [--data <CaffeinatedData>]    the whole run on the simulated receiver (and controller)
//   caffeinated-emissions run <template> --receiver <uri> --eut <text> --operator <name> [--positioner <ch>] [--review] [--notes <text>] [--data <CaffeinatedData>]
//
// --review: after each scan the program shows the peaks of the prescan, and the operator keeps, removes or adds final points.
// --positioner: the mast and the turntable that a template with prescan positions moves automatically (such a template
// refuses to run without them). If there are two or more masts, the name selects the mast of the template.
//
// <receiver> is a transport URI: visa://TCPIP0::<ip>::inst0::INSTR (LAN), visa://GPIB0::18::INSTR (GPIB),
// or tcp://<ip>:5025 (raw socket). <template> is a file, or the name of a *.emissions.json in CaffeinatedData\Templates
// or adjacent to this exe (emissions\). <ch> gives the channels of the Sunol SC99V, one GPIB address for each channel:
// tower=visa://GPIB0::22::INSTR,turntable=visa://GPIB0::9::INSTR (TDK's), one of the two alone, or virtual://sc99v.

Invariant.PinProcess();
// the program gives the positions in m and ° (and the margins with −): a Windows console can show them only as UTF-8
try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch (IOException) { /* no console: a redirected stream keeps its own encoding */ }
if (args.Length == 0) return Usage();

try
{
    // in the try: "--data" with no value after it gives a message and exit 2, not an unhandled exception
    var opts = Options.Parse(args.Skip(1).ToArray());
    return args[0] switch
    {
        "check" when opts.Positional.Count == 1 || (opts.Positional.Count == 0 && opts.Value("positioner") is not null) =>
            Check(opts.Positional.FirstOrDefault(), opts.Value("positioner")),
        "plan" when opts.Positional.Count == 1 => Plan(opts),
        "paths" when opts.Positional.Count == 0 => Paths(opts),
        "rehearse" when opts.Positional.Count == 1 => Rehearse(opts),
        "run" when opts.Positional.Count == 1 => RunReal(opts),
        _ => Usage()
    };
}
catch (CliException ex)
{
    Console.Error.WriteLine(ex.Message);
    return 2;
}

static int Usage()
{
    Console.Error.WriteLine("usage: caffeinated-emissions check [<receiver-uri>] [--positioner tower=<uri>,turntable=<uri> | \"mast 3 m=<uri>,mast 10 m=<uri>,turntable=<uri>\" | virtual://sc99v]");
    Console.Error.WriteLine("       caffeinated-emissions plan <template> [--data <CaffeinatedData>]");
    Console.Error.WriteLine("       caffeinated-emissions paths [--init] [--source <path>|local] [--import <path>] [--data <CaffeinatedData>]");
    Console.Error.WriteLine("           the equipment register (signal paths, calibrations, equipment): --init writes an initial register; --source uses a");
    Console.Error.WriteLine("           signal-paths.json in a different folder (or uses its folder), and the program copies it locally at each load;");
    Console.Error.WriteLine("           --import copies a register one time; a database is not necessary");
    Console.Error.WriteLine("       caffeinated-emissions rehearse <template> [--review] [--data <CaffeinatedData>]");
    Console.Error.WriteLine("       caffeinated-emissions run <template> --receiver <uri> --eut <text> --operator <name> [--positioner <ch>] [--mast-travel <lo>-<hi>] [--review] [--notes <text>] [--data <CaffeinatedData>]");
    Console.Error.WriteLine("--review: after each scan, you select the final points (keep, remove or add). Without --review, the run uses the peaks that the prescan selected.");
    Console.Error.WriteLine("--positioner: the mast and the turntable. A template with prescan positions (PrescanHeightsM, PrescanAnglesDeg) moves them automatically.");
    Console.Error.WriteLine("           Such a template does not run without them. Before the run starts, it asks if the chamber is clear for the whole run.");
    Console.Error.WriteLine("--mast-travel: the travel of the mast of the station, m (1-5.6). It is the hard limit of each move of the mast.");
    Console.Error.WriteLine("           The mast range of the template can only make it smaller. Without --mast-travel, the travel is 1-4 m.");
    Console.Error.WriteLine("           The window keeps the travel for each mast on the Positioner tab.");
    Console.Error.WriteLine("receiver: visa://TCPIP0::<ip>::inst0::INSTR · visa://GPIB0::18::INSTR · tcp://<ip>:5025");
    Console.Error.WriteLine("positioner (Sunol SC99V): tower=visa://GPIB0::22::INSTR,turntable=visa://GPIB0::9::INSTR (the addresses that TDK uses); check only reads the positioner");
    return 2;
}

// ---- check: read-only ----
static int Check(string? uri, string? positioner)
{
    IReadOnlyList<(Sc99vAxis Axis, string Uri, string Name)> channels;
    try { channels = positioner is null ? Array.Empty<(Sc99vAxis, string, string)>() : Sc99vPositioner.ParseChannels(positioner); }
    catch (ArgumentException ex) { throw new CliException($"--positioner: {ex.Message}"); }

    if (uri is not null)
    {
        var profile = ReceiverProfile(uri);
        using var rx = new MxeReceiver(profile, Open(uri));
        rx.Connect();
        ReceiverSnapshot s;
        try { s = rx.ReadSnapshot(); }
        catch (Exception ex) when (ex is ScpiException or BusFaultException or TimeoutException or TransportException)
        { throw new CliException($"the receiver at {uri} did not give a reading without an error: {ex.Message}"); }
        Console.WriteLine($"receiver     {s.Idn}");
        Console.WriteLine($"mode         {s.Mode}");
        Console.WriteLine($"unit         {s.AmplitudeUnit}");
        Console.WriteLine($"continuous   {(s.ContinuousSweep is { } c ? (c ? "on" : "off") : "?")}");
        if (s.AutoAlign.Length > 0) Console.WriteLine($"auto align   {s.AutoAlign}");
        if (s.Scan is { } scan)
            Console.WriteLine($"scan table 1 {scan.StartHz / 1e6:G9}–{scan.StopHz / 1e6:G9} MHz, RBW {scan.ResolutionBandwidthHz / 1e3:G6} kHz");
        if (s.FinalDetector.Length > 0) Console.WriteLine($"final det 1  {s.FinalDetector}, dwell {s.FinalDwellS:G4} s");
        if (s.Marker is { } m) Console.WriteLine($"marker       {m.FrequencyHz / 1e6:G9} MHz: {m.Level}");
    }

    // the positioner: optional status only, read-only; the program reports a channel that does not answer, and the exit code shows it
    var failed = 0;
    var bench = channels.Any(c => !DeviceProfile.IsHardwareTransport(c.Uri)) ? new VirtualBench() : null;
    foreach (var (axis, channelUri, name) in channels)
    {
        var kind = axis == Sc99vAxis.Tower ? "mast" : "turntable";
        var label = (name.Equals(kind, StringComparison.OrdinalIgnoreCase) || name.Equals("tower", StringComparison.OrdinalIgnoreCase) ? kind : $"{kind} {name}").PadRight(12);
        try
        {
            var transport = DeviceProfile.IsHardwareTransport(channelUri) ? Open(channelUri) : TransportFactory.Create(channelUri, bench);
            using var p = new Sc99vPositioner(Sc99vPositioner.ProfileFor(axis, channelUri), transport, axis);
            p.Connect();
            var st = p.ReadStatus();
            Console.WriteLine($"{label} {st.Idn} at {channelUri}");
            Console.WriteLine($"             {st}");
        }
        catch (Exception ex) when (ex is ScpiException or BusFaultException or TimeoutException or TransportException or SafetyException or CliException)
        {
            failed++;
            Console.WriteLine($"{label} {channelUri}: no reading without an error — {ex.Message}");
        }
    }
    var what = string.Join(" or the ", new[] { uri is null ? null : "receiver", channels.Count > 0 ? "positioner" : null }.OfType<string>());
    Console.WriteLine($"read-only: the program changed nothing on the {what}.");
    return failed == 0 ? 0 : 2;
}

// ---- plan: no instrument ----
static int Plan(Options o)
{
    var (data, template) = Load(o);
    var store = LabStore.Load(data);
    var runner = Runner(store);
    var plan = runner.Check(template);
    Console.WriteLine($"{template.Name} — {template.Standard}");
    foreach (var b in template.Bands)
    {
        var s = EmiScanSettings.Of(b);
        Console.WriteLine($"  {b.Name}: {b.StartHz / 1e6:G9}–{b.StopHz / 1e6:G9} MHz, RBW {b.RbwHz / 1e3:G6} kHz, step {b.StepHz / 1e3:G6} kHz, {s.Points} points, " +
                          (s.Analyzer ? $"analyzer, {s.SweepCount} sweep(s) of ≥{s.SweepS:G3} s in max hold" : s.Swept ? $"swept, ≥{s.Expected.TotalSeconds:G3} s per sweep" : $"stepped, ≥{s.Expected.TotalSeconds:F0} s dwell per scan") + $", att {b.AttenuationDb:G4} dB");
        Console.WriteLine($"     finals: {(b.Finals.Count == 0 ? "none" : string.Join(", ", b.Finals.Select(f => $"{f.Detector} {f.DwellS:G4} s vs '{f.LimitName}'")))}, a maximum of {b.MaxPeaks} peaks for each polarisation");
    }
    Console.WriteLine($"  polarisations: {string.Join(", ", template.Polarizations)}");
    foreach (var w in plan.Warnings) Console.WriteLine($"WARNING  {w}");
    foreach (var p in plan.Problems) Console.WriteLine($"REFUSED  {p}");
    Console.WriteLine(plan.Ok ? "plan OK — a run can start." : "the plan does not pass: a run refuses to start before it sends a command to the receiver.");
    return plan.Ok ? 0 : 1;
}

// ---- rehearse: the twin ----
static int Rehearse(Options o)
{
    var (data, template) = Load(o);
    using var dataLock = LockData(data);
    var store = LabStore.Load(data);
    var runner = Runner(store);
    var bench = new VirtualBench();
    Stage(bench.Mxe, template, store);

    var profile = ReceiverProfile("virtual://mxe");
    using var rx = new MxeScanner(profile, TransportFactory.Create("virtual://mxe", bench));
    rx.Connect();
    var run = new EmissionsRun { ReceiverUri = "virtual://mxe", Simulated = true, Eut = "simulated EUT", Operator = Environment.UserName };
    using var mast = TwinMast(bench, template);
    // a template with prescan positions: the run moves the first mast and the turntable of the twin automatically, the same as those of the station
    using var positioner = template.UsesPositioner ? TwinPositioner(bench, template) : null;
    run = runner.Run(template, rx, new ConsoleOperator(auto: true, review: o.Flag("review"), onPosition: pol =>
    {
        // the simulated operator sets the twin mast the same as a person does at the controller. Rehearsal only: Caffeinated EMC
        // moves no real mast or turntable. The driver reads back where the mast is.
        mast.SetPolarization(pol);
        mast.MoveTo(mast.Range.Min);
        bench.Mxe.AntennaPolarization = pol;
        Console.WriteLine($"  positioner (simulated): {mast.ReadStatus()}");
    }, onPositioned: pol => bench.Mxe.AntennaPolarization = pol), run, default, positioner);
    return Finish(data, run);
}

/// <summary>The first mast and the turntable of the twin as the positioner of a run, polled every 20 ms (the twin runs at 50× real time).</summary>
static Sc99vRunPositioner TwinPositioner(VirtualBench bench, EmissionsTemplate template)
{
    bench.Sc99v.TimeScale = 50;
    return Sc99vRunPositioner.Open(template, (VirtualSc99v.TowerUris[0], "mast"), (VirtualSc99v.TurntableUri, "turntable"), bench,
                                   PositionerTiming.For(Sc99vAxis.Tower) with { Poll = TimeSpan.FromMilliseconds(20), AntennaTurn = TimeSpan.Zero }, // the boom of the twin takes its 4 s by itself
                                   PositionerTiming.For(Sc99vAxis.Turntable) with { Poll = TimeSpan.FromMilliseconds(20) });
}

/// <summary>
/// The mast and the turntable of the station for a real run, from --positioner (the syntax of check). If there are two
/// or more masts, the name selects the mast of the template (if not, the only mast, if not, the first mast). The same
/// rule selects the turntable. Null without --positioner.
/// </summary>
static Sc99vRunPositioner? RunPositioner(Options o, EmissionsTemplate template)
{
    if (o.Value("positioner") is not { } value) return null;
    IReadOnlyList<(Sc99vAxis Axis, string Uri, string Name)> channels;
    try { channels = Sc99vPositioner.ParseChannels(value); }
    catch (ArgumentException ex) { throw new CliException($"--positioner: {ex.Message}"); }
    if (channels.Any(c => !DeviceProfile.IsHardwareTransport(c.Uri))) throw new CliException("--positioner: run moves a real controller; rehearse uses the simulated controller");
    (string, string)? Pick(Sc99vAxis axis, string wanted)
    {
        var of = channels.Where(c => c.Axis == axis).ToList();
        var chosen = wanted.Length > 0 ? of.FirstOrDefault(c => c.Name.Equals(wanted, StringComparison.OrdinalIgnoreCase)) : default;
        if (wanted.Length > 0 && chosen == default && of.Count > 1)
            throw new CliException($"--positioner does not name the {(axis == Sc99vAxis.Tower ? "mast" : "turntable")} '{wanted}' of the template; it names{string.Join(", ", of.Select(c => $"'{c.Name}'"))}");
        if (chosen == default) chosen = of.FirstOrDefault();
        return chosen == default ? null : (chosen.Uri, chosen.Name);
    }
    var mast = Pick(Sc99vAxis.Tower, template.Mast);
    var turntable = Pick(Sc99vAxis.Turntable, template.Turntable);
    MastTravel? travel = null;
    if (o.Value("mast-travel") is { } tv)
    {
        var parts = tv.Split('-', 2);
        if (parts.Length != 2 || !double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var lo) || !double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var hi))
            throw new CliException($"--mast-travel: '{tv}' is not <lo>-<hi> in m (1-5.6)");
        travel = new MastTravel(lo, hi);
        if (travel.Problem() is { } bad) throw new CliException($"--mast-travel: {bad}");
    }
    try { return Sc99vRunPositioner.Open(template, mast, turntable, mastTravel: travel); }
    catch (Exception ex) when (ex is TransportException or TimeoutException or DllNotFoundException or IOException or ScpiException or BusFaultException or SafetyException)
    {
        throw new CliException($"the program cannot open the positioner ({value}): {ex.Message}");
    }
}

// ---- run: the real receiver ----
static int RunReal(Options o)
{
    var uri = o.Value("receiver") ?? throw new CliException("run must have --receiver <uri> (for example visa://TCPIP0::192.168.1.50::inst0::INSTR)");
    var eut = o.Value("eut") ?? throw new CliException("run must have --eut \"<what is under test>\" — the program writes it in the record");
    var who = o.Value("operator") ?? throw new CliException("run must have --operator <name> — the program writes it in the record");
    if (!DeviceProfile.IsHardwareTransport(uri)) throw new CliException($"'{uri}' is not a real receiver — use rehearse for the simulation");

    var (data, template) = Load(o);
    using var dataLock = LockData(data);
    var store = LabStore.Load(data);
    var runner = Runner(store);

    var plan = runner.Check(template);
    foreach (var w in plan.Warnings) Console.WriteLine($"WARNING  {w}");
    if (!plan.Ok)
    {
        foreach (var p in plan.Problems) Console.WriteLine($"REFUSED  {p}");
        var refused = runner.Run(template, new NeverTouched(), new ConsoleOperator(auto: true), new EmissionsRun { ReceiverUri = uri, Eut = eut, Operator = who, Notes = o.Value("notes") ?? "" });
        return Finish(data, refused);
    }

    // one bus owner (invariant 9): it is possible that TDK Emissions Lab on this PC talks to the same receiver
    var tdk = Process.GetProcesses().Where(p => Safe(() => p.ProcessName).Contains("TDK", StringComparison.OrdinalIgnoreCase) ||
                                                Safe(() => p.MainWindowTitle).Contains("TDK Emissions", StringComparison.OrdinalIgnoreCase)).ToList();
    if (tdk.Count > 0)
    {
        Console.WriteLine($"TDK Emissions Lab is running ({string.Join(", ", tdk.Select(p => p.ProcessName))}). If two programs control one receiver, each program makes the settings of the other program incorrect.");
        if (!Ask("Close TDK Emissions Lab first. Continue with TDK open (you are sure that it is idle)? [y/N] ")) return 3;
    }

    Console.WriteLine($"The program will set up and scan {uri} with '{template.Name}'. This CHANGES the settings of the receiver (scan table 1 and the meters of the EMI receiver, or the sweep of the analyzer).");
    // a template with prescan positions moves the mast and the turntable automatically: the chamber must be clear for the full run
    using var positioner = RunPositioner(o, template);
    if (template.AutoMaximiseFinals && positioner is not null)
        Console.WriteLine($"The run MAXIMISES each final AUTOMATICALLY: the run sweeps the {EmissionsPlan.DescribeAutoMaximise(template)} for every emission.");
    if (template.UsesPositioner)
    {
        Console.WriteLine(positioner is null
            ? "For its prescan, the template moves the mast and the turntable automatically, but you gave no --positioner: the run will refuse to start."
            : $"The positioner ({positioner.Describe()}) WILL MOVE BY ITSELF for the whole run: for the prescan at {template.DescribePrescanPositions()} for each band and polarisation (the run turns the antenna), then for each final at its prescan maximum.");
        if (positioner is not null && !Ask("Is the chamber clear — no person at the mast, the turntable or the EUT's cables — and will it stay clear for the whole run? [y/N] ")) return 3;
    }
    else if (positioner is not null)
    {
        // although a template does not move the positioner, it turns the antenna automatically at the finals if a positioner
        // is given (the boom turns at the mast): the program asks the same as for a run that moves (the review of 2026-10-22)
        Console.WriteLine($"You gave the positioner ({positioner.Describe()}): the run TURNS THE ANTENNA BY ITSELF for the finals of each polarisation (the mast and the turntable stay where you set them).");
        if (!Ask("Is the mast clear — no person at the antenna or its cables — for the whole run? [y/N] ")) return 3;
    }
    Console.WriteLine("PRELIMINARY: Caffeinated EMC emissions are not validated and not accredited. Do not use them for a test report.");
    if (!Ask("Start? [y/N] ")) return 3;

    using var cts = new CancellationTokenSource();
    Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); Console.WriteLine(positioner is null ? "stop: the program tells the receiver to abort its operation, and the run stops…" : "stop: the program tells the receiver to abort, stops a move in progress (ST), and the run stops…"); };

    using var rx = new MxeScanner(ReceiverProfile(uri), Open(uri));
    rx.Connect();
    var run = new EmissionsRun { ReceiverUri = uri, Eut = eut, Operator = who, Notes = o.Value("notes") ?? "", Positioner = positioner?.Describe() ?? "" };
    // the alignment of the receiver (the lab's list of 2026-10-23, item 5): an alignment in the middle of a scan stops the scan
    if (rx.Alignment() is { } alignment)
    {
        Console.WriteLine($"receiver alignment: {alignment.Describe()}");
        // the program asks only if the receiver reports that an alignment is due (the lab, 2026-10-23). If a receiver aligns
        // itself and is current, the program only prevents an alignment during a scan: it sets auto align to off for the
        // run and sets it back at the end of the run
        if (alignment.Plan == AlignmentPlan.Ask)
        {
            if (Ask("The receiver tells you that an alignment is overdue. Align now (Align Now, All: one or two minutes), then run with auto align off (the run sets it back at the end)? [y/N] "))
            {
                Console.WriteLine("alignment in progress…");
                var failed = rx.Align();
                if (failed.Length > 0) { Console.WriteLine($"REFUSED  {failed}"); return 4; }
                Console.WriteLine("alignment completed: Align Now, All passed.");
                run.Warnings.Add("The receiver was aligned (Align Now, All, passed) before the first scan.");
                rx.SetAutoAlign(false);
            }
            else if (Ask("Run with auto align off and no alignment now (the run sets it back at the end)? [y/N] ")) rx.SetAutoAlign(false);
            else if (!Ask("Run with the receiver as it is? It is possible that it aligns itself during a scan. [y/N] ")) return 3;
        }
        else if (alignment.Plan == AlignmentPlan.SwitchAutoAlignOff)
        {
            rx.SetAutoAlign(false);
            Console.WriteLine($"the program set auto align to off for the run (it was {alignment.AutoAlign}, no alignment is due; the run sets it back at the end).");
        }
    }
    run = runner.Run(template, rx, new ConsoleOperator(auto: false, review: o.Flag("review")), run, cts.Token, positioner);
    return Finish(data, run);
}

/// <summary>The twin's mast, run 50 times faster than life so a rehearsal does not wait on it.</summary>
static Sc99vMover TwinMast(VirtualBench bench, EmissionsTemplate template)
{
    bench.Sc99v.TimeScale = 50;
    const string uri = "virtual://sc99v-tower";
    var mast = new Sc99vMover(Sc99vPositioner.ProfileFor(Sc99vAxis.Tower, uri), TransportFactory.Create(uri, bench), Sc99vAxis.Tower,
                              PositionerRange.For(Sc99vAxis.Tower, template.Positioner),
                              PositionerTiming.For(Sc99vAxis.Tower) with { Poll = TimeSpan.FromMilliseconds(20), AntennaTurn = TimeSpan.Zero });
    mast.Connect();
    return mast;
}

static int Finish(CaffeinatedDataLayout data, EmissionsRun run)
{
    var dir = EmissionsRecords.Save(data, run, new AuditLog(data), RecordSettings.Load(data).AnchorFolder);
    Console.WriteLine();
    Console.WriteLine($"{run.Verdict}: {run.OutcomeDetail}");
    foreach (var f in run.Finals.Where(f => !f.Pass))
        Console.WriteLine($"  above the limit: {f.Band} {f.Polarization} {f.Hz / 1e6:F3} MHz {f.Detector} {f.CorrectedDb:F1} vs {f.LimitDb:F1} (margin {f.MarginDb:F1} dB)");
    foreach (var s in run.Scans)
        foreach (var p in s.Uncovered)
            Console.WriteLine($"  no final: {s.Band} {s.Polarization} {p.Hz / 1e6:F3} MHz, the prescan level {p.CorrectedDb:F1} is above the limit — increase MaxPeaks");
    foreach (var s in run.Scans.Where(s => s.Integrity.Length > 0))
        Console.WriteLine($"  scan {s.Band} {s.Polarization}: {s.Integrity}");
    foreach (var f in run.Finals.Where(f => f.Integrity.Length > 0).DistinctBy(f => (f.Band, f.Polarization, f.Hz)))
        Console.WriteLine($"  final {f.Band} {f.Polarization} {f.Hz / 1e6:F3} MHz: {f.Integrity}");
    foreach (var s in run.Scans.Where(s => s.Motion.Length > 0))
        Console.WriteLine($"  {s.Band} {s.Polarization}: {s.Motion}");
    foreach (var s in run.Scans.Where(s => s.Positions.Count > 0))
        Console.WriteLine($"  {s.Band} {s.Polarization}: {(s.Positions.All(p => p.Sampled) ? "first seen highest at" : $"the prescan at {s.Positions.Count} position(s), highest")} " +
                          string.Join("; ", s.Positions.Select(p => $"{p.Describe()}: {p.MaxCorrectedDb:F1} at {p.MaxHz / 1e6:F3} MHz")));
    Console.WriteLine($"record: {dir}");
    Console.WriteLine($"report: {Path.Combine(dir, "report.html")}");
    // 0 pass (or prescan only), 1 fail, 3 incomplete (an emission above the limit had no final, or the receiver overloaded), 4 the run did not complete
    return run.Outcome != "complete" ? 4 : run.Verdict switch { "FAIL" => 1, "INCOMPLETE" => 3, _ => 0 };
}

// ---- helpers ----

/// <summary>The open transport to the receiver. If the program cannot open it, the result is a sentence in simple words (no VISA on this PC, incorrect address, receiver off).</summary>
static ITransport Open(string uri)
{
    if (uri.StartsWith("virtual://", StringComparison.OrdinalIgnoreCase))
        throw new CliException($"{uri} is the simulated receiver: caffeinated-emissions rehearse <template> does the full scan on it (and the Emissions window of the app can Check it). check and run use a real receiver.");
    ITransport t;
    try
    {
        t = TransportFactory.Create(uri);
        t.Open();
    }
    catch (Exception ex) when (ex is TransportException or TimeoutException or DllNotFoundException or IOException or System.Net.Sockets.SocketException)
    {
        throw new CliException($"the program cannot open the receiver at {uri}: {ex.Message}. Examine the address (NI MAX or System > I/O Config on the receiver shows it). Make sure that the receiver is on. For visa:// addresses, make sure that VISA is installed.");
    }
    return t;
}

static DeviceProfile ReceiverProfile(string uri) => new()
{
    Name = "MXE", Class = DeviceClass.EmiReceiver, Model = "Keysight N9038A MXE", TransportUri = uri,
    Mode = DeviceProfile.IsHardwareTransport(uri) ? DeviceMode.Physical : DeviceMode.Virtual,
    Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "10000" }
};

static EmissionsRunner Runner(LabStore.Contents store) => new(
    store.EmissionsFactors.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase),
    store.LimitLines.ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase),
    store.Equipment);

// ---- paths: the equipment register ----
static int Paths(Options o)
{
    var data = o.Value("data") is { } d ? new CaffeinatedDataLayout(Path.GetFullPath(d)) : CaffeinatedDataLayout.Resolve(AppContext.BaseDirectory);
    var store = LabStore.Load(data);
    var factors = store.EmissionsFactors.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase);
    var today = DateOnly.FromDateTime(DateTime.Today);
    Console.WriteLine($"CaffeinatedData  {data.Root}");

    // --source <path|local>: use a signal-paths.json in a different folder (the program copies it locally at each load); --import <path>: copy it one time
    if (o.Value("source") is { } source)
    {
        var settings = RecordSettings.Load(data);
        settings.EquipmentRegisterSource = source.Equals("local", StringComparison.OrdinalIgnoreCase) ? "" : source;
        settings.Save(data);
        new AuditLog(data).Record("record-settings.saved", "records.settings.json", RecordSettings.PathIn(data), "", $"equipment register source: {(settings.EquipmentRegisterSource.Length > 0 ? settings.EquipmentRegisterSource : "the local file")}");
        Console.WriteLine($"equipment register source: {(settings.EquipmentRegisterSource.Length > 0 ? settings.EquipmentRegisterSource : "the local file only")}");
        store = LabStore.Load(data);
    }
    if (o.Value("import") is { } from)
    {
        try { Console.WriteLine(EquipmentRegisters.Import(data, from, new AuditLog(data))); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or System.Text.Json.JsonException) { throw new CliException($"not imported: {ex.Message}"); }
        store = LabStore.Load(data);
    }
    foreach (var p in store.Problems.Where(p => p.File.Contains(EquipmentRegister.FileName, StringComparison.OrdinalIgnoreCase))) Console.WriteLine($"WARNING  {p}");

    if (o.Flag("init"))
    {
        if (File.Exists(data.EquipmentRegisterFile)) throw new CliException($"{data.EquipmentRegisterFile} exists — --init never overwrites a register; edit it, or move it to a different folder first");
        // the tables that the lab's own templates name, if not, every table: one path for each table, with the serials and the dates read from the names
        var named = store.Templates.Count == 0 ? new HashSet<string>(StringComparer.OrdinalIgnoreCase) : null;
        var emissionsTemplates = Directory.Exists(data.Templates)
            ? Directory.EnumerateFiles(data.Templates, "*.emissions.json").Select(f => { try { return JsonStore.Load<EmissionsTemplate>(f); } catch { return null; } }).OfType<EmissionsTemplate>().ToList()
            : new List<EmissionsTemplate>();
        var wanted = new HashSet<string>(emissionsTemplates.SelectMany(t => t.Bands).SelectMany(b => b.Factors.Append(b.AntennaFactor)).Where(n => n.Trim().Length > 0), StringComparer.OrdinalIgnoreCase);
        var tables = wanted.Count == 0 ? store.EmissionsFactors : store.EmissionsFactors.Where(f => wanted.Contains(f.Name) || wanted.Contains(EquipmentRegister.StripPolarization(f.Name))).ToList();
        var register = EquipmentRegister.Skeleton(tables, today);
        JsonStore.Save(data.EquipmentRegisterFile, register);
        Console.WriteLine($"the program wrote {data.EquipmentRegisterFile}: {register.Paths.Count} path(s) from {(wanted.Count == 0 ? "all the tables in CaffeinatedData" : $"the tables that the {emissionsTemplates.Count} template(s) of the lab name")}, {register.Instruments.Count} instrument(s) that the program estimated from their names.");
        Console.WriteLine("Each line is an estimate. Give each path its lab name. Enter the equipment data (model, serial, if it is calibrated, and its due date). Make sure that the date and the validity of each calibration are correct. Set the templates to use the paths.");
        return 0;
    }

    if (store.Equipment is not { } reg)
    {
        Console.WriteLine($"no equipment register: the program did not find {data.EquipmentRegisterFile}. `caffeinated-emissions paths --init` writes an initial register.");
        return 1;
    }
    Console.WriteLine($"register  {reg.Provenance}: {reg.Paths.Count} path(s), {reg.Instruments.Count} instrument(s)");
    var problems = reg.Problems(factors);
    foreach (var p in problems) Console.WriteLine($"PROBLEM  {p}");
    foreach (var path in reg.Paths)
    {
        var cal = path.Current;
        var state = !path.Active ? "retired"
            : cal is null ? "NO CURRENT CALIBRATION"
            : cal.ValidUntil is { } v && v < today ? $"EXPIRED {v:yyyy-MM-dd}"
            : cal.ValidUntil is { } s && s <= today.AddDays(EquipmentRegister.DueSoonDays) ? $"due {s:yyyy-MM-dd}"
            : cal.ValidUntil is { } ok ? $"valid to {ok:yyyy-MM-dd}" : "no validity stated";
        Console.WriteLine($"{path.Name}");
        Console.WriteLine($"    {EmissionsFactorKinds.Describe(path.Kind)}{(path.Station.Length > 0 ? $" · {path.Station}" : "")}{(path.Input.Length > 0 ? $" · {path.Input}" : "")} · {state}" +
                          (cal is null ? "" : $" · measured {cal.MeasuredOn:yyyy-MM-dd} ({cal.Method}) · table '{cal.Table}'"));
        foreach (var serial in path.Instruments)
        {
            var item = reg.ItemBySerial(serial);
            Console.WriteLine(item is null ? $"    {serial}: NOT IN THE REGISTER"
                : $"    {item.Describe()}: {(item.Usable ? "" : $"{(item.Active ? item.Condition : "retired")} · ")}" +
                  (item.RequiresCalibration
                      ? item.CalibrationDue is { } due ? (due < today ? $"CALIBRATION EXPIRED {due:yyyy-MM-dd}" : $"calibration due {due:yyyy-MM-dd}") : "CALIBRATION DUE DATE NOT RECORDED"
                      : "no calibration of its own"));
        }
        if (cal is not null && cal.SweptThroughOther(path))
            Console.WriteLine($"    SWEPT THROUGH {string.Join(" + ", reg.Describe(cal.Instruments))} — this is not the path as it is now: sweep the path again");
    }
    return problems.Count == 0 ? 0 : 1;
}

static (CaffeinatedDataLayout Data, EmissionsTemplate Template) Load(Options o)
{
    var data = o.Value("data") is { } d ? new CaffeinatedDataLayout(Path.GetFullPath(d)) : CaffeinatedDataLayout.Resolve(AppContext.BaseDirectory);
    var name = o.Positional[0];
    var candidates = new[]
    {
        name,
        Path.Combine(data.Templates, name), Path.Combine(data.Templates, name + ".emissions.json"),
        Path.Combine(AppContext.BaseDirectory, "emissions", name), Path.Combine(AppContext.BaseDirectory, "emissions", name + ".emissions.json"),
    };
    var file = candidates.FirstOrDefault(File.Exists) ?? throw new CliException($"the program did not find the template '{name}' (it looked for a file, then in {data.Templates} and {Path.Combine(AppContext.BaseDirectory, "emissions")})");
    EmissionsTemplate template;
    try { template = JsonStore.Load<EmissionsTemplate>(file); }
    catch (Exception ex) { throw new CliException($"{file}: the program cannot read this file as an emissions template ({ex.Message})"); }
    Console.WriteLine($"template {file}");
    Console.WriteLine($"CaffeinatedData  {data.Root}");
    return (data, template);
}

static CaffeinatedDataLock LockData(CaffeinatedDataLayout data)
{
    try { return CaffeinatedDataLock.Acquire(data, "caffeinated-emissions"); }
    catch (CaffeinatedDataInUseException busy) { throw new CliException($"{data.Root} is in use{(busy.Holder is null ? "" : $" by {busy.Holder}")} — close Caffeinated EMC on that folder first"); }
}

static bool Ask(string question)
{
    Console.Write(question);
    return (Console.ReadLine() ?? "").Trim().ToLowerInvariant() is "y" or "yes";
}

static string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }

/// <summary>The rehearsal spectrum (Caffeinated.Engine.EmissionsRehearsal; the Emissions window of the app also uses it).</summary>
static void Stage(VirtualMxe mxe, EmissionsTemplate template, LabStore.Contents store) =>
    EmissionsRehearsal.Stage(mxe, template,
        store.EmissionsFactors.ToDictionary(f => f.Name, StringComparer.OrdinalIgnoreCase),
        store.LimitLines.ToDictionary(l => l.Name, StringComparer.OrdinalIgnoreCase));

sealed class ConsoleOperator(bool auto, Action<string>? onPosition = null, bool review = false, Action<string>? onPositioned = null) : IEmissionsOperator
{
    /// <summary>The run moved the mast and the turntable automatically: the program reports it, and the simulated antenna (a rehearsal) follows.</summary>
    public void Positioned(EmissionsBand band, string polarization, EmissionsScanPosition position, int index, int count)
    {
        onPositioned?.Invoke(polarization);
        Console.WriteLine($"[{band.Name} {polarization}] at {position.Describe()} ({index} of {count}; read back {position.DescribeRead()})");
    }

    /// <summary>
    /// --review: after each scan the program shows the peaks of the prescan. The operator keeps, removes or adds points
    /// before the finals, and can add more points after them. Without --review the selection is automatic.
    /// </summary>
    public PeakChoice? ChoosePeaks(EmissionsScanResult scan, EmissionsBand band, string polarization, IReadOnlyList<EmissionsPoint> suggested, int round)
    {
        if (!review) return new(round == 0 ? suggested : Array.Empty<EmissionsPoint>(), PeakChoice.Automatic);
        var chosen = round == 0 ? suggested.ToList() : new List<EmissionsPoint>();
        var offered = suggested.ToList();
        Console.WriteLine();
        Console.WriteLine(round == 0
            ? $"[{band.Name} {polarization}] Final points — the prescan recommends {suggested.Count}:"
            : $"[{band.Name} {polarization}] Measure more points? (the run did not measure {suggested.Count} recommended point(s))");
        while (true)
        {
            for (var i = 0; i < offered.Count; i++)
            {
                var p = offered[i];
                Console.WriteLine($"  {(chosen.Contains(p) ? "[x]" : "[ ]")} {i + 1,2}. {p.Hz / 1e6,10:F3} MHz  {p.CorrectedDb,6:F1}" +
                                  (p.MarginDb is { } m ? $"  margin {m,6:F1} dB{(m < 0 ? "  OVER" : "")}" : ""));
            }
            Console.Write("Press Enter to measure the [x] points; <n> selects or clears a point; a <MHz> adds a point; none measures no point; q stops: ");
            var line = (Console.ReadLine() ?? "q").Trim();
            if (line.Equals("q", StringComparison.OrdinalIgnoreCase)) return null;
            if (line.Length == 0) return new(chosen, PeakChoice.Operator);
            if (line.Equals("none", StringComparison.OrdinalIgnoreCase)) return new(Array.Empty<EmissionsPoint>(), PeakChoice.Operator);
            if (int.TryParse(line, out var n) && n >= 1 && n <= offered.Count)
            {
                if (!chosen.Remove(offered[n - 1])) chosen.Add(offered[n - 1]);
                continue;
            }
            if (line.StartsWith("a ", StringComparison.OrdinalIgnoreCase) &&
                double.TryParse(line[2..].Trim(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var mhz) &&
                EmissionsPeaks.Nearest(scan.Points, mhz * 1e6) is { } near)
            {
                if (!offered.Contains(near)) offered.Add(near);
                if (!chosen.Contains(near)) chosen.Add(near);
                Console.WriteLine($"  added {near.Hz / 1e6:F3} MHz (the nearest trace point)");
                continue;
            }
            Console.WriteLine("  the program did not understand this input");
        }
    }

    /// <summary>After a pause, before the mast and the turntable move again: is the chamber clear? (A rehearsal gives the answer itself.)</summary>
    public bool ConfirmChamberClear(string next)
    {
        if (auto) return true;
        Console.WriteLine();
        Console.WriteLine($"Next: {next}. The run moves the mast, the turntable or the antenna again after your pause: is there no person in the chamber?");
        Console.Write("y to continue, all other input stops the run: ");
        return (Console.ReadLine() ?? "").Trim().Equals("y", StringComparison.OrdinalIgnoreCase);
    }

    public bool ConfirmPosition(EmissionsBand band, string polarization)
    {
        onPosition?.Invoke(polarization);
        if (auto) { Console.WriteLine($"[{band.Name}] antenna {polarization} (simulated)"); return true; }
        Console.WriteLine();
        Console.WriteLine($"[{band.Name}] Set the antenna to {polarization} polarisation. Set the mast and the turntable to the position for the scan. Make sure that the EUT operates.");
        Console.Write("Press Enter to scan, q to stop: ");
        return !((Console.ReadLine() ?? "q").Trim().Equals("q", StringComparison.OrdinalIgnoreCase));
    }

    public void Progress(string message) => Console.WriteLine(message);

    /// <summary>CISPR 32 C.3.4 / ANSI C63.4 8.3.2.1: each final at the maximum of the emission. During this time the receiver measures it continuously (on its meters, or on the analyzer zoomed to it).</summary>
    public string? MaximiseAt(EmissionsBand band, string polarization, double hz)
    {
        if (auto) return "rehearsal: not maximised";
        Console.WriteLine();
        Console.WriteLine($"[{band.Name} {polarization}] Final at {(hz / 1e6).ToString("F3", System.Globalization.CultureInfo.InvariantCulture)} MHz: the MXE measures it continuously (on its meters, or on the analyzer zoomed to it).");
        Console.WriteLine("Maximise it on the display of the MXE: turntable through 360°, mast 1–4 m, cables. Leave it at the maximum.");
        Console.Write("Type the position of the maximum (for example 1.6 m, 135°), press Enter to measure, q to stop: ");
        var said = (Console.ReadLine() ?? "q").Trim();
        if (said.Equals("q", StringComparison.OrdinalIgnoreCase)) return null;
        return "maximised by the operator" + (said.Length > 0 ? $": {said}" : "");
    }
}

/// <summary>A refused plan never gets to a receiver. This class takes the place of the receiver so that the refusal is also a record.</summary>
sealed class NeverTouched : IEmiReceiver
{
    public string Identify() => throw new InvalidOperationException("not reached");
    public void EnsureIdle() { }
    public EmiScanReadback PrepareScan(EmiScanSettings settings) => throw new InvalidOperationException("not reached");
    public IReadOnlyList<(double Hz, double Dbuv)> RunScan(EmiScanSettings settings) => throw new InvalidOperationException("not reached");
    public EmiMeterReading Measure(double hz, EmiScanSettings band, double dwellS) => throw new InvalidOperationException("not reached");
    public string Release() => "";
}

sealed class CliException(string message) : Exception(message);

sealed class Options
{
    public List<string> Positional { get; } = new();
    private readonly Dictionary<string, string> _values = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _flags = new(StringComparer.OrdinalIgnoreCase);
    public string? Value(string key) => _values.TryGetValue(key, out var v) ? v : null;
    public bool Flag(string key) => _flags.Contains(key);

    /// <summary>Options that take no value.</summary>
    private static readonly HashSet<string> Flags = new(StringComparer.OrdinalIgnoreCase) { "review", "init" };

    public static Options Parse(string[] args)
    {
        var o = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal) && Flags.Contains(args[i][2..])) { o._flags.Add(args[i][2..]); continue; }
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                if (i + 1 >= args.Length) throw new CliException($"{args[i]} must have a value");
                o._values[args[i][2..]] = args[++i];
            }
            else o.Positional.Add(args[i]);
        }
        return o;
    }
}
