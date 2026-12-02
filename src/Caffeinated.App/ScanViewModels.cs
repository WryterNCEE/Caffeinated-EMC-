using System.Collections.ObjectModel;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Windows;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.App;

/// <summary>One listener that the scan found. It can be edited into a device profile.</summary>
public sealed class ScanRowViewModel : ObservableObject
{
    private readonly ScanViewModel _scan;
    public ScanHit Hit { get; }

    public static IReadOnlyList<DeviceClass> ClassOptions { get; } = Enum.GetValues<DeviceClass>();

    public ScanRowViewModel(ScanHit hit, ScanViewModel scan)
    {
        Hit = hit;
        _scan = scan;

        var parsed = BusScanner.ParseIdn(hit.Idn);
        Model = parsed?.Model ?? hit.Idn ?? ""; // legacy ID? replies are only model words
        Serial = parsed?.Serial ?? "";
        Name = parsed?.Model ?? hit.Idn ?? ShortUri(hit.TransportUri);
        _selectedClass = GuessClass(hit.Idn);

        ExistingProfileName = scan.FindExistingProfile(hit.TransportUri);

        // device packs: an automatic match with the identity; for a silent listener, the pack is selected manually
        PackOptions = new[] { NoPack }.Concat(scan.Packs).ToList();
        _selectedPack = scan.Packs.FirstOrDefault(p => p.Matches(hit.Idn)) ?? NoPack;
        if (_selectedPack != NoPack) _selectedClass = _selectedPack.Class;

        CreateCommand = new RelayCommand(Create, () => !Created && ExistingProfileName is null);
        DeepProbeCommand = new RelayCommand(async () => await DeepProbeAsync(), () => !IsProbing);
    }

    private static readonly DevicePack NoPack = new() { Name = "(no pack)" };
    public IReadOnlyList<DevicePack> PackOptions { get; }

    private DevicePack _selectedPack;
    public DevicePack SelectedPack
    {
        get => _selectedPack;
        set
        {
            Set(ref _selectedPack, value);
            if (value != NoPack) SelectedClass = value.Class;
            Raise(nameof(PackVerifyText));
        }
    }

    public string PackVerifyText => _selectedPack == NoPack || _selectedPack.VerifyAtBench.Count == 0
        ? ""
        : "verify at bench: " + string.Join(" · ", _selectedPack.VerifyAtBench);

    public string TransportUri => Hit.TransportUri;
    public string IdentityText => Hit.Idn is null ? Hit.Note
        : Hit.LegacyIdentity ? $"{Hit.Idn}  ·  {Hit.Note}" : Hit.Idn;
    public bool Identified => Hit.Identified;

    /// <summary>Set if CaffeinatedData already has a profile on this transport (cross-reference).</summary>
    public string? ExistingProfileName { get; }
    public string ExistingProfileText => ExistingProfileName is null ? "" : $"= existing profile '{ExistingProfileName}'";

    private string _name = "";
    public string Name { get => _name; set => Set(ref _name, value); }
    private string _model = "";
    public string Model { get => _model; set => Set(ref _model, value); }
    private string _serial = "";
    public string Serial { get => _serial; set => Set(ref _serial, value); }

    private DeviceClass _selectedClass;
    public DeviceClass SelectedClass { get => _selectedClass; set => Set(ref _selectedClass, value); }

    private bool _created;
    public bool Created { get => _created; private set { Set(ref _created, value); Raise(nameof(CreatedText)); } }
    public string CreatedText => Created ? "profile created" : "";

    private bool _isProbing;
    public bool IsProbing { get => _isProbing; private set => Set(ref _isProbing, value); }

    private string _deepProbeText = "";
    public string DeepProbeText { get => _deepProbeText; private set => Set(ref _deepProbeText, value); }

    public RelayCommand CreateCommand { get; }
    public RelayCommand DeepProbeCommand { get; }

    private void Create()
    {
        var profile = new DeviceProfile
        {
            Name = string.IsNullOrWhiteSpace(Name) ? ShortUri(TransportUri) : Name.Trim(),
            Class = SelectedClass,
            Model = Model.Trim(),
            SerialNumber = Serial.Trim(),
            Mode = TransportUri.StartsWith("virtual://", StringComparison.OrdinalIgnoreCase)
                ? DeviceMode.Virtual : DeviceMode.Physical,
            TransportUri = TransportUri
        };
        // no *IDN? (unidentified or legacy-identified): a probe must not expect one
        if (!Identified || Hit.LegacyIdentity) profile.Quirks["noIdn"] = "true";

        // pack personality: the quirks merge and do not replace existing keys (bench facts have priority over shipped defaults)
        if (SelectedPack.Name != "(no pack)") SelectedPack.ApplyTo(profile);

        // a scan finds the identity, never safety limits — a person continues to enter those (Device List tab)
        var owner = _scan.Owner;
        profile.Name = LabStore.UniqueName(profile.Name, owner.Devices.Select(d => d.Name));
        owner.Devices.Add(profile);
        owner.SaveDevice(profile);
        owner.BuildTree();
        Created = true;
        _scan.Log($"{ShortUri(TransportUri)}: profile '{profile.Name}' created ({profile.Class}, {profile.Mode})");
    }

    private async Task DeepProbeAsync()
    {
        IsProbing = true;
        try
        {
            _scan.Log($"{ShortUri(TransportUri)}: deep probe (dialect fingerprints, read-only)…");
            var matches = await Task.Run(() =>
                BusScanner.DeepProbe(TransportUri, bench: _scan.Bench, progress: _scan.LogFromAnyThread));

            if (matches.Count == 0)
            {
                DeepProbeText = "no dialect match — class stays manual";
                _scan.Log($"{ShortUri(TransportUri)}: deep probe found no dialect match");
                return;
            }

            DeepProbeText = "behaves like: " + string.Join(" · ",
                matches.Select(m => $"{m.Fingerprint.Name} ({m.Fingerprint.Query} → {m.Reply})"));
            if (!Identified) SelectedClass = matches[0].Fingerprint.SuggestsClass;
        }
        catch (Exception ex)
        {
            DeepProbeText = $"deep probe failed: {ex.Message}";
            _scan.Log($"{ShortUri(TransportUri)}: deep probe failed — {ex.Message}");
        }
        finally { IsProbing = false; }
    }

    private static string ShortUri(string uri) => uri[(uri.IndexOf("://", StringComparison.Ordinal) + 3)..];

    private static DeviceClass GuessClass(string? idn)
    {
        var s = (idn ?? "").ToUpperInvariant();
        if (s.Contains("SML") || s.Contains("SMR") || s.Contains("SMB") || s.Contains("GEN")) return DeviceClass.Generator;
        if (s.Contains("NRVD") || s.Contains("NRP") || s.Contains("NRV") || s.Contains("METER")) return DeviceClass.PowerMeter;
        if (s.Contains("PROBE") || s.Contains("HI-6") || s.Contains("LSPROBE")) return DeviceClass.FieldProbe;
        if (s.Contains("RSP") || s.Contains("USM") || s.Contains("SWITCH")) return DeviceClass.SwitchUnit;
        return DeviceClass.Generator;
    }
}

public sealed class ScanViewModel : ObservableObject
{
    public MainViewModel Owner { get; }

    /// <summary>The instrument personalities that come with the app (packs/ adjacent to the exe).</summary>
    public IReadOnlyList<DevicePack> Packs { get; } = PackLibrary.LoadFrom(PackLibrary.ShippedDirectory);

    /// <summary>The bench behind virtual:// rows (created for each scan); null after a VISA scan.</summary>
    public VirtualBench? Bench { get; private set; }

    public IReadOnlyList<string> Sources { get; } = new[]
    {
        "VISA — real bench (GPIB/LAN/USB)",
        "Virtual — simulated bench (SIM)"
    };

    private string _selectedSource;
    public string SelectedSource { get => _selectedSource; set => Set(ref _selectedSource, value); }

    public ObservableCollection<ScanRowViewModel> Rows { get; } = new();

    private string _status = "Ready. A scan sends identity queries only (*IDN? → ID? → OI). It never changes the state of an instrument.";
    public string Status { get => _status; set => Set(ref _status, value); }

    private readonly StringBuilder _console = new();
    private string _consoleText = "";
    public string ConsoleText { get => _consoleText; private set => Set(ref _consoleText, value); }

    private bool _isScanning;
    public bool IsScanning { get => _isScanning; private set => Set(ref _isScanning, value); }

    public RelayCommand ScanCommand { get; }

    public ScanViewModel(MainViewModel owner)
    {
        Owner = owner;
        _selectedSource = Sources[0];
        ScanCommand = new RelayCommand(async () => await ScanAsync(), () => !IsScanning);
    }

    /// <summary>Append a scan-log line (UI thread).</summary>
    public void Log(string line)
    {
        _console.AppendLine($"{DateTime.Now:HH:mm:ss}  {line}");
        ConsoleText = _console.ToString();
        Caffeinated.Drivers.TransportTrace.Current?.Mark("scan", line);
    }

    /// <summary>A progress sink that is safe to call from the worker threads of a scan.</summary>
    public void LogFromAnyThread(string line) =>
        Application.Current?.Dispatcher.BeginInvoke(() => Log(line));

    /// <summary>Cross-reference: does CaffeinatedData already have a profile on this transport?</summary>
    public string? FindExistingProfile(string uri)
    {
        var norm = Normalize(uri);
        return Owner.Devices.FirstOrDefault(p => Normalize(p.TransportUri) == norm)?.Name;
    }

    private static string Normalize(string uri)
    {
        var q = uri.IndexOf('?'); // ?dll= selects an implementation, not an instrument
        return (q >= 0 ? uri[..q] : uri).Trim().ToUpperInvariant();
    }

    private async Task ScanAsync()
    {
        var useVirtual = SelectedSource.StartsWith("Virtual", StringComparison.Ordinal);

        // §8.2 lockout: never touch a live bus while EMC32 owns it
        if (!useVirtual && Process.GetProcessesByName("EMC32").Length > 0)
        {
            Status = "REFUSED: EMC32 is running. Close it, then scan.";
            Log(Status);
            return;
        }

        // §8.2 one bus owner: the run or calibration of Caffeinated EMC owns the bus while it is in progress
        if (!useVirtual && Owner.BusBusy)
        {
            Status = "REFUSED: a run or calibration uses the bus. Scan after it is complete.";
            Log(Status);
            return;
        }

        IsScanning = true;
        Rows.Clear();
        _console.Clear();
        ConsoleText = "";
        Status = "Scan in progress…";
        Log(useVirtual ? "Scan started (virtual SIM bench)." : "Scan started (VISA).");
        try
        {
            Bench = useVirtual ? new VirtualBench() : null;
            var bench = Bench;
            var hits = await Task.Run(() => useVirtual
                ? BusScanner.ScanVirtual(bench!, progress: LogFromAnyThread)
                : BusScanner.ScanVisa(progress: LogFromAnyThread));

            foreach (var hit in hits) Rows.Add(new ScanRowViewModel(hit, this));

            // reverse cross-reference: profiled instruments (this scheme) that did not answer
            var scheme = useVirtual ? "virtual://" : "visa://";
            var found = hits.Select(h => Normalize(h.TransportUri)).ToHashSet();
            var silent = Owner.Devices
                .Where(p => p.TransportUri.StartsWith(scheme, StringComparison.OrdinalIgnoreCase)
                            && !found.Contains(Normalize(p.TransportUri)))
                .ToList();
            foreach (var p in silent)
                Log($"WARNING: existing profile '{p.Name}' ({p.TransportUri}) did not answer this scan — unplugged, off, or address changed?");

            Status = hits.Count == 0
                ? "Scan complete — the scan found nothing. Examine the cabling and the VISA installation, and make sure that the instruments have power."
                : $"Scan complete — {hits.Count} listener(s), {hits.Count(h => h.Identified)} identified" +
                  (silent.Count > 0 ? $", {silent.Count} profiled instrument(s) MISSING (refer to the log)" : "") +
                  ". Examine the class and the name, then create profiles. Safety limits stay manual (Device List tab).";
            Log(Status);
        }
        catch (Exception ex)
        {
            Status = $"Scan failed: {ex.Message}";
            Log(Status);
        }
        finally { IsScanning = false; }
    }
}
