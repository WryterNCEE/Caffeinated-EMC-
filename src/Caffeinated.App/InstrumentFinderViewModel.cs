using System.Collections.ObjectModel;
using System.Diagnostics;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.App;

/// <summary>A role in the form that the "Use as" picker shows.</summary>
public sealed record RoleChoice(EmissionsRole Value, string Label);

/// <summary>One instrument that the scan found: its address, its answer, the instrument that Caffeinated EMC thinks it is, and its selected role and name.</summary>
public sealed class FoundInstrumentRow : ObservableObject
{
    private readonly Func<string, string?> _knownName;

    public FoundInstrumentRow(EmissionsCandidate c, Func<string, string?>? knownName = null)
    {
        Uri = c.Hit.TransportUri;
        Identity = c.Hit.Idn ?? "—";
        What = c.What;
        _knownName = knownName ?? (_ => null);
        _role = c.Suggested;
        _name = SuggestedName();
    }

    /// <summary>The transport URI that the window will use (visa://GPIB0::22::INSTR).</summary>
    public string Uri { get; }
    /// <summary>The address in the form that NI MAX shows.</summary>
    public string Address => Uri.StartsWith("visa://", StringComparison.OrdinalIgnoreCase) ? Uri["visa://".Length..] : Uri;
    public string Identity { get; }
    public string What { get; }

    private EmissionsRole _role;
    public EmissionsRole Role
    {
        get => _role;
        set
        {
            var wasSuggested = _name == SuggestedName();
            if (!Set(ref _role, value)) return;
            if (wasSuggested || _name.Trim().Length == 0) Name = SuggestedName();
            Raise(nameof(IsPositioner));
        }
    }

    public bool IsPositioner => Role is EmissionsRole.Tower or EmissionsRole.Turntable;

    private string _name;
    /// <summary>The name that the station gives a mast or turntable ("3 m"): templates select it by this name. It is the name that this PC already gives the address, or "Mast GPIB 22" if there is none.</summary>
    public string Name { get => _name; set => Set(ref _name, value ?? ""); }

    private string SuggestedName() => !IsPositioner ? "" : _knownName(Uri) ?? EmissionsInstruments.DefaultName(Role, Uri);
}

/// <summary>A mast or turntable that the finder returns: the name that the station gives it, which of the two it is, and its address.</summary>
public sealed record FoundChannel(string Name, bool IsTurntable, string Uri);

/// <summary>The result that the finder returns: the address of the receiver (null = none selected) and the positioner channels, on the real bus or the twins.</summary>
public sealed record EmissionsAssignment(bool Simulated, string? Receiver, IReadOnlyList<FoundChannel> Channels)
{
    public bool Any => Receiver is not null || Channels.Count > 0;
}

/// <summary>
/// Find instruments: the scan asks every VISA resource on this PC (or the simulated chamber) for its identity only
/// (the rules of BusScanner: *IDN?, short timeouts, nothing that changes a setting). It suggests the receiver and
/// every Sunol channel. A station can have more than one mast: each mast has a name ("3 m", "10 m"), and templates
/// select by name. Use these fills in the receiver address and the positioner channels of the Emissions window.
/// </summary>
public sealed class InstrumentFinderViewModel : ObservableObject
{
    public const string BusVisa = "VISA — the instruments this PC can reach";
    public const string BusSimulated = "Simulated chamber";

    private readonly VirtualBench _twin;
    private readonly IReadOnlyList<EmiPositionerChannel> _known;

    public InstrumentFinderViewModel(VirtualBench twin, bool simulated, IReadOnlyList<EmiPositionerChannel>? known = null)
    {
        _twin = twin;
        _bus = simulated ? BusSimulated : BusVisa;
        _known = known ?? Array.Empty<EmiPositionerChannel>();
    }

    public IReadOnlyList<string> Buses { get; } = new[] { BusVisa, BusSimulated };

    private string _bus;
    public string Bus { get => _bus; set { if (Set(ref _bus, value)) { Rows.Clear(); Status = "Scan to list the instruments."; } } }
    public bool IsSimulated => Bus == BusSimulated;

    public IReadOnlyList<RoleChoice> Roles { get; } = new[]
    {
        new RoleChoice(EmissionsRole.None, "—"),
        new RoleChoice(EmissionsRole.Receiver, "Receiver (MXE)"),
        new RoleChoice(EmissionsRole.Tower, "Mast (tower)"),
        new RoleChoice(EmissionsRole.Turntable, "Turntable"),
    };

    public ObservableCollection<FoundInstrumentRow> Rows { get; } = new();

    private string _status = "Scan to list the instruments.";
    public string Status { get => _status; private set => Set(ref _status, value); }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; private set { if (Set(ref _isScanning, value)) UiThread.Post(System.Windows.Input.CommandManager.InvalidateRequerySuggested); } }

    /// <summary>Asks before a scan of the real bus while TDK is open (default: no).</summary>
    public Func<string, string, bool> Confirm { get; set; } = (_, _) => false;

    /// <summary>The processes that seem to be TDK Emissions Lab (the tests replace this).</summary>
    public Func<IReadOnlyList<string>> TdkRunning { get; set; } = () =>
    {
        static string Safe(Func<string> f) { try { return f() ?? ""; } catch { return ""; } }
        return Process.GetProcesses()
            .Where(p => Safe(() => p.ProcessName).Contains("TDK", StringComparison.OrdinalIgnoreCase) ||
                        Safe(() => p.MainWindowTitle).Contains("TDK Emissions", StringComparison.OrdinalIgnoreCase))
            .Select(p => Safe(() => p.ProcessName)).Distinct().ToList();
    };

    /// <summary>The name that this PC already gives the channel at <paramref name="uri"/>. The channel keeps it when the scan finds the channel again.</summary>
    private string? KnownName(string uri) =>
        _known.FirstOrDefault(k => k.Address.Length > 0 && EmissionsViewModel.GpibUri(k.Address).Equals(uri, StringComparison.OrdinalIgnoreCase))?.Name is { Length: > 0 } n ? n : null;

    public async Task ScanAsync()
    {
        if (IsScanning) return;
        var simulated = IsSimulated;
        if (!simulated && TdkRunning() is { Count: > 0 } tdk &&
            !Confirm($"TDK Emissions Lab is running on this PC ({string.Join(", ", tdk)}). The scan asks each instrument on the bus for its identity. Only one program can control the GPIB bus. A query during a TDK query can corrupt the two queries.\n\nScan (only if you are sure that TDK is idle)?",
                     "Caffeinated EMC — Find instruments"))
            return;

        IsScanning = true;
        Rows.Clear();
        Status = simulated ? "The program asks the simulated chamber…" : "The program asks VISA for each instrument…";
        try
        {
            void Progress(string line) => UiThread.Post(() => Status = line);
            var found = await Task.Run(() =>
            {
                var hits = simulated
                    ? BusScanner.ScanUris(new[] { "virtual://mxe" }.Concat(VirtualSc99v.TowerUris).Append(VirtualSc99v.TurntableUri).ToList(), _twin, 1500, Progress)
                    : BusScanner.ScanVisa(null, "?*INSTR", 1500, Progress);
                return EmissionsInstruments.Suggest(hits, h => EmissionsInstruments.AnswersPolarization(h.TransportUri, simulated ? _twin : null));
            });
            foreach (var c in found) Rows.Add(new FoundInstrumentRow(c, simulated ? null : KnownName));
            var named = Rows.Count(r => r.Role != EmissionsRole.None);
            Status = Rows.Count == 0
                ? "The program found no instrument. LAN instruments must be in NI MAX. As an alternative, type the IP in the window."
                : $"{Rows.Count} instrument(s) found; {named} matched to the emissions set-up. Examine each \"Use as\" and give each mast a name (\"3 m\", \"10 m\"). Then click Use these." +
                  (Rows.Any(r => r.What.StartsWith("Sunol", StringComparison.Ordinal)) ? " Sunol: GPIB 22 = mast, 9 = turntable. If the addresses are different, the mast is the channel that answers P?." : "");
        }
        catch (Exception ex) when (ex is TransportException or TimeoutException or InvalidOperationException)
        {
            Status = $"The scan could not run: {ex.Message}";
        }
        finally { IsScanning = false; }
    }

    /// <summary>The receiver (the first row that has the role) and every mast and turntable, by their given names.</summary>
    public EmissionsAssignment Assignment() => new(
        IsSimulated,
        Rows.FirstOrDefault(x => x.Role == EmissionsRole.Receiver)?.Uri,
        Rows.Where(r => r.IsPositioner).Select(r => new FoundChannel(r.Name.Trim(), r.Role == EmissionsRole.Turntable, r.Uri)).ToList());

    /// <summary>The condition that would make the selection ambiguous: two receivers, a positioner without a name, two channels with the same name.</summary>
    public string? Clash()
    {
        if (Rows.Count(r => r.Role == EmissionsRole.Receiver) > 1) return "Receiver (MXE) is selected for more than one instrument. Select only one.";
        if (Rows.FirstOrDefault(r => r.IsPositioner && r.Name.Trim().Length == 0) is { } unnamed) return $"Give a name to the {(unnamed.Role == EmissionsRole.Turntable ? "turntable" : "mast")} at {unnamed.Address}: templates select it by its name.";
        return Rows.Where(r => r.IsPositioner).GroupBy(r => r.Name.Trim(), StringComparer.OrdinalIgnoreCase).FirstOrDefault(g => g.Count() > 1) is { } g
            ? $"'{g.Key}' is the name of {g.Count()} positioner channels. Give each channel a different name (\"3 m\", \"10 m\")."
            : null;
    }
}
