using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Input;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App;

internal static class ParseHelp
{
    public static double? Nullable(string? s) =>
        string.IsNullOrWhiteSpace(s) ? null
        : double.TryParse(s.Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v
        : null;

    public static string Show(double? v) => v?.ToString("G6", CultureInfo.InvariantCulture) ?? "";
    public static string ShowPlain(double? v) => v?.ToString("0.###", CultureInfo.InvariantCulture) ?? "";
}

/// <summary>A wrapper for a DeviceProfile that the form can edit (form fields with two-way binding).</summary>
public sealed class DeviceEditViewModel : ObservableObject
{
    public DeviceProfile Model { get; }

    public DeviceEditViewModel(DeviceProfile model, Func<bool>? busBusy = null)
    {
        Model = model;
        _busBusy = busBusy ?? (() => false);
        _probeServer = ProbeServerViewModel.AppliesTo(model) ? new ProbeServerViewModel(model, _busBusy) : null;
        // dBm | dBW | W: edit one and the others follow. The STORED value does not change: watts
        // for the two power limits, dBm for the drive ceiling. The program never saves a unit.
        ForwardLimit = new PowerEntryViewModel(LinkedPowerEntry.FromWatts(model.Limits.MaxForwardPowerW),
            e => Model.Limits.MaxForwardPowerW = e.Watts);
        ReflectedLimit = new PowerEntryViewModel(LinkedPowerEntry.FromWatts(model.Limits.MaxReflectedPowerW),
            e => Model.Limits.MaxReflectedPowerW = e.Watts);
        DriveCeiling = new PowerEntryViewModel(LinkedPowerEntry.FromDbm(model.Limits.MaxDriveDbm),
            e => Model.Limits.MaxDriveDbm = e.Dbm);
    }

    public PowerEntryViewModel ForwardLimit { get; }
    public PowerEntryViewModel ReflectedLimit { get; }
    public PowerEntryViewModel DriveCeiling { get; }

    private readonly Func<bool> _busBusy;
    private ProbeServerViewModel? _probeServer;
    /// <summary>Check / start / laser control for a field probe that connects through the LUMILOOP TCP Server; null for other devices.</summary>
    public ProbeServerViewModel? ProbeServer => _probeServer;
    public bool ShowsProbeServer => _probeServer is not null;

    public string Name { get => Model.Name; set { Model.Name = value; Raise(); } }
    public string Model_ { get => Model.Model; set { Model.Model = value; Raise(); } }
    public string SerialNumber { get => Model.SerialNumber; set { Model.SerialNumber = value; Raise(); } }

    /// <summary>yyyy-MM-dd; other text clears the date (the box shows that the program did not accept the text).</summary>
    public string CalibrationDue
    {
        get => Model.CalibrationDue?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        set
        {
            Model.CalibrationDue = DateOnly.TryParseExact((value ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var due)
                ? due : null;
            Raise();
        }
    }

    public string CalibrationCertificate { get => Model.CalibrationCertificate; set { Model.CalibrationCertificate = value; Raise(); } }
    public string TransportUri
    {
        get => Model.TransportUri;
        set
        {
            Model.TransportUri = value; Raise();
            // the server block follows the transport: a probe with tcp:// gets the block, other transports do not
            var wants = ProbeServerViewModel.AppliesTo(Model);
            if (wants != (_probeServer is not null))
            {
                _probeServer = wants ? new ProbeServerViewModel(Model, _busBusy) : null;
                Raise(nameof(ProbeServer)); Raise(nameof(ShowsProbeServer));
            }
        }
    }
    public DeviceClass Class
    {
        get => Model.Class;
        set
        {
            Model.Class = value; Raise();
            Raise(nameof(ShowsPowerLimits)); Raise(nameof(ShowsDriveCeiling)); Raise(nameof(ShowsBand));
            Raise(nameof(ShowsNoLimits)); Raise(nameof(ShowsRelayMap)); Raise(nameof(LimitsNote)); Raise(nameof(TransportNote));
            var wants = ProbeServerViewModel.AppliesTo(Model);
            if (wants != (_probeServer is not null))
            {
                _probeServer = wants ? new ProbeServerViewModel(Model, _busBusy) : null;
                Raise(nameof(ProbeServer)); Raise(nameof(ShowsProbeServer));
            }
        }
    }
    public DeviceMode Mode { get => Model.Mode; set { Model.Mode = value; Raise(); } }

    // The class decides which safety rows apply. This is a fact, not a preference: an amplifier has power
    // ratings, a generator has a drive ceiling, and each of the two has a band. A meter, a probe or a relay panel
    // has none of these, and three blank rows on their screens tell the operator "someone forgot to fill this in"
    public bool ShowsPowerLimits => Model.Class == DeviceClass.Amplifier;
    public bool ShowsDriveCeiling => Model.Class == DeviceClass.Generator;
    public bool ShowsBand => Model.Class is DeviceClass.Amplifier or DeviceClass.Generator;
    public bool ShowsNoLimits => !ShowsPowerLimits && !ShowsDriveCeiling;
    public bool ShowsRelayMap => Model.Class == DeviceClass.SwitchUnit;
    public string LimitsNote => Model.Class switch
    {
        DeviceClass.PowerMeter => "None. Reading unit: quirk meterChNUnit (W or dBm).",
        DeviceClass.FieldProbe => "None.",
        DeviceClass.SwitchUnit => "None.",
        DeviceClass.Monitor => "None for an EUT monitor.",
        DeviceClass.EmiReceiver => "None.",
        DeviceClass.Positioner => "None. The emissions template sets where a move can go.",
        _ => ""
    };
    public string TransportNote => Model.Class switch
    {
        DeviceClass.Amplifier => "Not used. Caffeinated EMC does not connect to the amplifier.",
        DeviceClass.FieldProbe => "tcp://127.0.0.1:10000 for a probe that connects through the LUMILOOP TCP Server · visa://GPIB0::7::INSTR for a GPIB probe · virtual://probe to simulate one.",
        DeviceClass.SwitchUnit => "visa://GPIB0::9::INSTR?termchar=lf for the TS-RSP (it answers without EOI) · virtual://tsrsp?termchar=lf to simulate the lab's panel.",
        DeviceClass.EmiReceiver => "visa://TCPIP0::<host>::inst0::INSTR for the MXE on the LAN · virtual://mxe to simulate it.",
        DeviceClass.Positioner => "One profile per channel: visa://GPIB0::22::INSTR tower, visa://GPIB0::9::INSTR turntable · virtual://sc99v-tower or virtual://sc99v-turntable to simulate.",
        _ => "visa://GPIB0::<address>::INSTR for GPIB · visa://TCPIP0::<host>::inst0::INSTR for LAN · virtual://gen or virtual://meter to simulate. Devices → Scan fills this in for each device that answers on the bus."
    };

    /// <summary>A short view of the relay map that the pack of a switch unit put on this profile. A run refuses if there is no relay map.</summary>
    public string RelayMapText
    {
        get
        {
            var map = Model.SwitchMap;
            if (map is null || map.CommandTemplate.Length == 0)
                return "There is no relay map on this profile. Apply the device pack of the switch unit (below). Without it, the program cannot compose a route.";
            var verified = map.Relays.Where(r => r.Verified).Select(r => r.Name).ToList();
            var unverified = map.Relays.Where(r => !r.Verified).Select(r => r.Name).ToList();
            var paths = map.Paths.Select(p => p.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase).ToList();
            return $"Command {map.CommandTemplate} · {map.InitCommands.Count} init, {map.RunStartCommands.Count} run-start command(s) · {map.InterWriteDelayMs} ms between writes" +
                   Environment.NewLine +
                   $"Relays verified on this bench: {(verified.Count > 0 ? string.Join(" ", verified) : "none")}" +
                   (unverified.Count > 0 ? $" · unverified (a physical run refuses to move them): {string.Join(" ", unverified)}" : "") +
                   Environment.NewLine +
                   (paths.Count > 0 ? $"Named paths ({paths.Count}): {string.Join(", ", paths)}"
                                    : "There are no named paths. An import of the EMC32 Device List adds them.");
        }
    }

    /// <summary>The band edges in Hz. The form shows them as plain numbers (80000000, not 8E+07) so that a typing error is visible.</summary>
    public string MinFrequencyHz { get => ParseHelp.ShowPlain(Model.Limits.MinFrequencyHz); set { Model.Limits.MinFrequencyHz = ParseHelp.Nullable(value); Raise(); } }
    public string MaxFrequencyHz { get => ParseHelp.ShowPlain(Model.Limits.MaxFrequencyHz); set { Model.Limits.MaxFrequencyHz = ParseHelp.Nullable(value); Raise(); } }

    public string QuirksText
    {
        get => string.Join(Environment.NewLine, Model.Quirks.Select(kv => $"{kv.Key}={kv.Value}"));
        set
        {
            Model.Quirks.Clear();
            foreach (var line in (value ?? "").Split('\n'))
            {
                var t = line.Trim();
                var eq = t.IndexOf('=');
                if (eq > 0) Model.Quirks[t[..eq].Trim()] = t[(eq + 1)..].Trim();
            }
            Raise();
        }
    }

    public DeviceClass[] Classes => Enum.GetValues<DeviceClass>();
    public DeviceMode[] Modes => Enum.GetValues<DeviceMode>();
}

/// <summary>
/// An editor tab for one kind of lab object (roadmap R-6). The form edits a working copy
/// (<see cref="EditBuffer{T}"/>): runs, readiness, plans and the Explorer continue to use the saved
/// object until Save is successful. Then they see the saved values in the same object. If the operator
/// goes away from an object with unsaved edits (another selection, a reload, the window closes), the
/// program asks Save, Discard or Cancel. Discard changes puts the form back to the saved values.
/// </summary>
public abstract class EditorTabViewModel<T> : ObservableObject where T : class
{
    protected readonly MainViewModel Owner;
    private EditBuffer<T>? _buffer;
    private T? _selected;
    private bool _lastDirty;
    private readonly EventHandler _requery; // CommandManager holds handlers weakly: this field keeps the handler alive

    protected EditorTabViewModel(MainViewModel owner)
    {
        Owner = owner;
        DiscardCommand = new RelayCommand(DiscardChanges, () => IsDirty);
        _requery = (_, _) => RefreshDirty();
        CommandManager.RequerySuggested += _requery;
    }

    /// <summary>"device", "setup", "template" — for the prompts.</summary>
    protected abstract string Kind { get; }
    protected abstract string NameOf(T item);
    protected abstract ObservableCollection<T> Items { get; }
    /// <summary>Builds the form for the working copy (null: nothing is selected).</summary>
    protected abstract void CreateEdit(T? copy);
    /// <summary>Writes the working copy to CaffeinatedData (audited); throws LabStore.NameTakenException for a name that is in use.</summary>
    protected abstract void WriteToDisk(T copy);
    /// <summary>The message after a save that the operator asked for.</summary>
    protected abstract void AfterSave(T saved);

    /// <summary>The saved object that the list shows. If the operator selects a different object while there are unsaved edits, the program asks first.</summary>
    public T? Selected
    {
        get => _selected;
        set
        {
            if (ReferenceEquals(value, _selected)) return;
            if (!ConfirmLeave())
            {
                // the list already moved its highlight: put it back after WPF completes this change.
                // The binding last pushed the rejected item and does not read an unchanged source again. Thus
                // this code shows it the rejected item, then the kept item. The binding transfers that change to the list
                var kept = _selected;
                System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
                {
                    _selected = value;
                    Raise(nameof(Selected));
                    _selected = kept;
                    Raise(nameof(Selected));
                }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                return;
            }
            Open(value);
        }
    }

    /// <summary>Selects and does not ask: after a delete, or after a reload that already handled the edits.</summary>
    protected void Open(T? value)
    {
        _selected = value;
        _buffer = value is null ? null : new EditBuffer<T>(value);
        SaveNote = "";
        Raise(nameof(Selected));
        CreateEdit(_buffer?.Copy);
        RefreshDirty();
        OnOpened();
    }

    protected virtual void OnOpened() { }

    /// <summary>The copy that the form edits; null if nothing is selected.</summary>
    protected T? Working => _buffer?.Copy;

    /// <summary>The form holds changes that are not saved.</summary>
    public bool IsDirty => _buffer?.IsDirty ?? false;

    private string _saveNote = "";
    /// <summary>The result of the last save, adjacent to the Save button (A-5): there is nothing to click to remove. The next edit clears it.</summary>
    public string SaveNote { get => _saveNote; protected set { Set(ref _saveNote, value); Raise(nameof(HasSaveNote)); } }
    public bool HasSaveNote => SaveNote.Length > 0;
    protected static string SavedAt(string name) => $"✓ Saved '{name}' at {DateTime.Now:HH:mm:ss}.";

    public string DirtyText => IsDirty ? "● Unsaved changes: runs and readiness use the saved version" : "";

    public RelayCommand DiscardCommand { get; }

    /// <summary>Reads the dirty state again (after each input, through the command manager) and tells the form.</summary>
    public void RefreshDirty()
    {
        var now = IsDirty;
        if (now == _lastDirty) return;
        _lastDirty = now;
        if (now) SaveNote = "";   // the note was about the saved values; the form now has different values
        Raise(nameof(IsDirty));
        Raise(nameof(DirtyText));
        Owner.Run?.EvaluateReadiness(); // the readiness card names an editor that holds changes
    }

    /// <summary>
    /// Unsaved edits: Save, Discard or (if <paramref name="allowCancel"/>) Cancel. True if the caller
    /// can continue: the edits were saved or discarded, or there was nothing to save.
    /// </summary>
    public bool ConfirmLeave(bool allowCancel = true)
    {
        if (_buffer is null || !_buffer.IsDirty) return true;
        var answer = Owner.AskUnsaved(
            $"The {Kind} '{NameOf(_buffer.Copy)}' has changes that are not saved.\n\nSave them now?" +
            (allowCancel ? "" : "\n\n(No discards them.)"), allowCancel);
        if (answer == System.Windows.MessageBoxResult.Cancel) return false;
        if (answer == System.Windows.MessageBoxResult.Yes)
        {
            if (Commit(quiet: true)) return true;
            if (allowCancel) return false; // the program refused the save (the name is in use): stay on the form
        }
        DiscardChanges();
        return true;
    }

    public void DiscardChanges()
    {
        if (_buffer is null) return;
        _buffer.Discard();
        CreateEdit(_buffer.Copy);
        RefreshDirty();
    }

    /// <summary>Save: writes the working copy to disk, then into the saved object. False if the program refused the save.</summary>
    protected bool Commit(bool quiet)
    {
        if (_buffer is null) return false;
        // A number box with a red mark holds text that is not a number ("3,5", "12x"). The value behind the box is
        // the last value that WAS a number (3, for "3,5") and is not the value that the screen shows. A save would
        // write a value that nobody typed, while the box shows a different value.
        if (Owner.HasEntryErrors?.Invoke(this) == true)
        {
            Dialogs.Show($"A number box of this {Kind} contains text that is not a number. The box has a red outline. The value that the program holds is not the value that the box shows " +
                         "(a decimal must have a point: 3.5, not 3,5).\n\nCorrect the text. Then save.",
                "Caffeinated EMC — Not saved", System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Warning);
            return false;
        }
        if (!Owner.TrySave(() => WriteToDisk(_buffer.Copy))) return false;
        _buffer.Commit();
        var live = _buffer.Live;
        Owner.BuildTree();
        // the lists show the saved name: the object tells them to read it again. It is the same
        // object, so every list that has it selected (the list of this tab, the template box of the Run
        // toolbar) keeps it. Earlier, this code replaced the item with itself. That made the toolbar
        // drop its template and disable Run
        (live as SavedObject)?.NotifySaved();
        if (_selected is null) Open(live);
        RefreshDirty();
        if (!quiet) AfterSave(live);
        return true;
    }

    /// <summary>
    /// A different part of the program changed and saved the saved object (the switch-path dialog). The form
    /// follows it: the form keeps all unsaved edits and uses <paramref name="fold"/> to add the outside change.
    /// </summary>
    public void SavedElsewhere(T item, Action<T, T> fold)
    {
        if (_buffer is null || !ReferenceEquals(_buffer.Live, item)) return;
        _buffer.Rebase(fold);
        CreateEdit(_buffer.Copy);
        RefreshDirty();
    }

    /// <summary>After a reload replaced the lists: opens the first item and does not ask (the reload asked).</summary>
    public void Refresh() => Open(Items.FirstOrDefault());
}

public sealed class DevicesTabViewModel : EditorTabViewModel<DeviceProfile>
{
    public ObservableCollection<DeviceProfile> Devices => Owner.Devices;

    public DeviceEditViewModel? Edit { get; private set; }

    /// <summary>
    /// The instrument personalities that ship with the program. The scan wizard applies them to the
    /// devices that it finds on GPIB. This is the path for everything that a bus scan cannot see: tcp://
    /// probes (the HI-6005 through caffeinated-probe, the LUMILOOP), profiles made by hand, EMC32 imports.
    /// </summary>
    public IReadOnlyList<DevicePack> Packs { get; } = PackLibrary.LoadFrom(PackLibrary.ShippedDirectory);

    private DevicePack? _selectedPack;
    public DevicePack? SelectedPack { get => _selectedPack; set { Set(ref _selectedPack, value); Raise(nameof(PackHint)); } }

    public string PackHint => SelectedPack?.Description ?? (Packs.Count == 0
        ? "The program found no device packs in the packs folder beside the app."
        : "Device packs fill in an instrument's dialect and connect behaviour. They never set safety limits or the transport.");

    public RelayCommand NewCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ApplyPackCommand { get; }

    public DevicesTabViewModel(MainViewModel owner) : base(owner)
    {
        NewCommand = new RelayCommand(() => NewDevice(DeviceClass.Generator));
        SaveCommand = new RelayCommand(() => Commit(quiet: false), () => Selected is not null);
        DeleteCommand = new RelayCommand(Delete, () => Selected is not null);
        ApplyPackCommand = new RelayCommand(ApplyPack, () => Selected is not null && SelectedPack is not null);
        Open(owner.Devices.FirstOrDefault());
    }

    protected override string Kind => "device";
    protected override string NameOf(DeviceProfile item) => item.Name;
    protected override ObservableCollection<DeviceProfile> Items => Owner.Devices;
    protected override void WriteToDisk(DeviceProfile copy) => Owner.SaveDevice(copy);

    protected override void CreateEdit(DeviceProfile? copy)
    {
        Edit = copy is null ? null : new DeviceEditViewModel(copy, () => Owner.BusBusy);
        Raise(nameof(Edit));
    }

    protected override void AfterSave(DeviceProfile saved) => SaveNote = SavedAt(saved.Name);

    private void ApplyPack()
    {
        if (Working is null || SelectedPack is null) return;
        var pack = SelectedPack;
        var report = pack.ApplyTo(Working);   // into the form: the program saves nothing until Save device
        CreateEdit(Working);                  // read every field again, with the quirks
        RefreshDirty();

        var sb = new System.Text.StringBuilder();
        sb.AppendLine($"The program applied '{pack.Name}' to '{Working.Name}'. The profile is NOT saved.");
        sb.AppendLine();
        if (!report.ChangedAnything && report.QuirksKept.Count == 0)
            sb.AppendLine("This profile already has all the data of the pack.");
        if (report.ClassChange is not null) sb.AppendLine($"Class: {report.ClassChange}");
        if (report.ModelFilled is not null) sb.AppendLine($"Model: {report.ModelFilled}");
        if (report.SwitchMapApplied is not null) sb.AppendLine($"Switch map: {report.SwitchMapApplied}");
        if (report.QuirksAdded.Count > 0)
        {
            sb.AppendLine("Quirks added:");
            foreach (var q in report.QuirksAdded) sb.AppendLine($"   {q}");
        }
        if (report.QuirksKept.Count > 0)
        {
            sb.AppendLine("The program kept your values (values from the bench have priority over pack defaults):");
            foreach (var q in report.QuirksKept) sb.AppendLine($"   {q}");
        }
        if (pack.VerifyAtBench.Count > 0)
        {
            sb.AppendLine();
            sb.AppendLine("Verify at the bench:");
            foreach (var v in pack.VerifyAtBench) sb.AppendLine($"   • {v}");
        }
        sb.AppendLine();
        sb.Append("Packs never set safety limits or the transport URI. Type those yourself. Then click Save device.");
        Dialogs.Show(sb.ToString(), "Device pack applied", MessageBoxButton.OK, MessageBoxImage.Information);
    }

    /// <summary>A new profile of the class. Its name gives a file name that no other file has. The tab selects it so that the operator can edit it (null: the operator continued to edit).</summary>
    public DeviceProfile? NewDevice(DeviceClass cls)
    {
        if (!ConfirmLeave()) return null;
        var (word, uri) = cls switch
        {
            DeviceClass.Generator => ("generator", "virtual://gen"),
            DeviceClass.PowerMeter => ("power meter", "virtual://meter"),
            DeviceClass.FieldProbe => ("field probe", "virtual://probe"),
            DeviceClass.SwitchUnit => ("switch unit", "virtual://tsrsp?termchar=lf"),
            DeviceClass.Amplifier => ("amplifier", ""),
            DeviceClass.EmiReceiver => ("EMI receiver", "virtual://mxe"),
            DeviceClass.Positioner => ("positioner", "virtual://sc99v-tower"),
            _ => ("device", "virtual://")
        };
        var name = $"New {word}";
        for (var n = 2; Owner.Devices.Any(d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase)); n++)
            name = $"New {word} {n}";
        var p = new DeviceProfile { Name = name, Class = cls, Mode = DeviceMode.Virtual, TransportUri = uri };
        Owner.Devices.Add(p);
        Owner.SaveDevice(p);
        Open(p);
        Owner.BuildTree();
        return p;
    }

    private void Delete()
    {
        if (Selected is not { } item) return;
        // the program does not delete a device that a setup binds: the setup would have no binding, and every calibration
        // table and gain reference recorded on it would be stranded (no run can use them). The program says this,
        // with the names, and does nothing
        if (DeviceUse.WhyNotDeletable(item, Owner.Setups, Owner.Cals, Owner.GainReferences) is { } why)
        {
            Dialogs.Show(why, "Caffeinated EMC — Device in use", MessageBoxButton.OK, MessageBoxImage.Warning);
            return;
        }
        if (Dialogs.Show($"Delete device '{item.Name}'?", "Confirm delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        // by id: the file can have an older name (R-3)
        foreach (var path in LabStore.FilesOf(Owner.Data.Devices, ".device.json", item.Id))
            Owner.DeleteAudited(path, "device", item.Name);
        Owner.Devices.Remove(item);
        Open(Owner.Devices.FirstOrDefault());
        Owner.BuildTree();
    }
}

/// <summary>A wrapper for a HardwareSetup that the form can edit. It binds roles to device profiles.</summary>
public sealed class SetupEditViewModel : ObservableObject
{
    public HardwareSetup Model { get; }
    private readonly MainViewModel _owner;

    public SetupEditViewModel(HardwareSetup model, MainViewModel owner)
    {
        Model = model;
        _owner = owner;
    }

    public string Name { get => Model.Name; set { Model.Name = value; Raise(); } }
    public string StationId { get => Model.StationId; set { Model.StationId = value; Raise(); } }
    public string GeneratorProfileId { get => Model.GeneratorProfileId; set { Model.GeneratorProfileId = value; Raise(); RaiseBinding(); } }
    public string PowerMeterProfileId { get => Model.PowerMeterProfileId; set { Model.PowerMeterProfileId = value; Raise(); RaiseBinding(); } }
    // "" is the "(none)" entry of the box (A-5): the role is unbound, and the model stores it as null
    public string? FieldProbeProfileId
    {
        get => Model.FieldProbeProfileId ?? "";
        set { Model.FieldProbeProfileId = string.IsNullOrEmpty(value) ? null : value; Raise(); Raise(nameof(PathView)); }
    }

    // ── the measurement-uncertainty budget for this path (17025 7.6): the probe, meter and coupler belong to the setup ──
    public string UncertaintyBudgetId
    {
        get => Model.UncertaintyBudgetId ?? "";
        set { Model.UncertaintyBudgetId = string.IsNullOrEmpty(value) ? null : value; Raise(); Raise(nameof(BudgetTip)); }
    }
    public IEnumerable<UncertaintyBudget> BudgetChoices =>
        new[] { new UncertaintyBudget { Id = "", Name = "(none — the report states the inputs only)" } }.Concat(_owner.Budgets);

    // the budgets are JSON files (A-7): their folder, a lab copy of the example, a reload, and what is incorrect
    public string BudgetFileProblems => _owner.LibraryProblemsText(UncertaintyLibrary.Pattern);
    public bool HasBudgetFileProblems => BudgetFileProblems.Length > 0;
    public RelayCommand OpenBudgetFolderCommand => new(() =>
        _owner.OpenLibraryFolder(UncertaintyLibrary.UserDirectory(_owner.Data), "the lab's uncertainty budgets folder"));
    public RelayCommand ReloadBudgetsCommand => new(() => _owner.ReloadLibraries());
    public RelayCommand CopyBudgetPresetCommand => new(CopyBudgetPreset,
        () => _owner.Budgets.FirstOrDefault(b => b.Id == Model.UncertaintyBudgetId) is { BuiltIn: true });

    private string _budgetStatus = "";
    public string BudgetStatus { get => _budgetStatus; private set => Set(ref _budgetStatus, value); }

    private void CopyBudgetPreset()
    {
        if (_owner.Budgets.FirstOrDefault(b => b.Id == Model.UncertaintyBudgetId) is not { BuiltIn: true } preset) return;
        try
        {
            var path = UncertaintyLibrary.CopyPreset(_owner.Data, preset, _owner.Audit);
            _owner.ReloadLibraries();
            BudgetStatus = $"Copied to {path}. Put the figures from your certificates in it, then click Reload. Until then, it contains the figures of the example.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            BudgetStatus = $"Not copied: {ex.Message}";
        }
    }

    /// <summary>The program read the method and budget files again: the choices and the problems follow.</summary>
    public void LibraryChanged()
    {
        Raise(nameof(BudgetChoices));
        Raise(nameof(UncertaintyBudgetId));
        Raise(nameof(BudgetTip));
        Raise(nameof(BudgetFileProblems));
        Raise(nameof(HasBudgetFileProblems));
    }
    public string BudgetTip => _owner.Budgets.FirstOrDefault(b => b.Id == Model.UncertaintyBudgetId) is { } b
        ? $"{b.Summary()} — {b.Standard}."
        : "No budget is bound. Click Copy example to CaffeinatedData, fill in the copy, then click Reload.";
    public int ForwardChannel { get => Model.ForwardChannel; set { Model.ForwardChannel = value; Raise(); RaiseBinding(); } }

    // ── the harmonic verification of this path (S-10) ──
    public static IReadOnlyList<string> HarmonicsVerdicts { get; } = new[] { "not recorded", "passed", "failed" };

    private HarmonicVerification Harm => Model.Harmonics ??= new HarmonicVerification();

    /// <summary>Removes an empty record, so that "nothing entered" stays null in the file.</summary>
    private void TidyHarmonics()
    {
        if (Model.Harmonics is { Date: null, Passed: null } h && h.Method.Trim().Length == 0 && h.Result.Trim().Length == 0 && h.Evidence.Trim().Length == 0)
            Model.Harmonics = null;
        Raise(nameof(HarmonicsText));
    }

    public string HarmonicsDate
    {
        get => Model.Harmonics?.Date?.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) ?? "";
        set
        {
            Harm.Date = DateOnly.TryParseExact((value ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;
            TidyHarmonics(); Raise();
        }
    }

    public string HarmonicsVerdict
    {
        get => Model.Harmonics?.Passed switch { true => "passed", false => "failed", _ => "not recorded" };
        set { Harm.Passed = value switch { "passed" => true, "failed" => false, _ => null }; TidyHarmonics(); Raise(); }
    }

    public string HarmonicsResult { get => Model.Harmonics?.Result ?? ""; set { Harm.Result = value ?? ""; TidyHarmonics(); Raise(); } }
    public string HarmonicsMethod { get => Model.Harmonics?.Method ?? ""; set { Harm.Method = value ?? ""; TidyHarmonics(); Raise(); } }
    public string HarmonicsEvidence { get => Model.Harmonics?.Evidence ?? ""; set { Harm.Evidence = value ?? ""; TidyHarmonics(); Raise(); } }
    public string HarmonicsText => Model.DescribeHarmonics();

    /// <summary>Metres; empty = not recorded. A value that is not a positive number clears it.</summary>
    public string AntennaDistance
    {
        get => ParseHelp.ShowPlain(Model.AntennaDistanceM);
        set
        {
            Model.AntennaDistanceM = ParseHelp.Nullable(value) is { } m && m > 0 && double.IsFinite(m) ? m : null;
            Raise(); RaiseBinding();
        }
    }
    public int ReflectedChannel { get => Model.ReflectedChannel; set { Model.ReflectedChannel = value; Raise(); RaiseBinding(); } }

    /// <summary>
    /// The amplifier profile in this path. The forward/reflected limits of the watchdog and the
    /// AM-peak check of the plan come from it. It is on the Amplifier path element of the setup (an
    /// EMC32 import brings that element in by name, unbound). When the element is bound, the
    /// limits go with the band.
    /// </summary>
    public string? AmplifierProfileId
    {
        get => Model.Elements.FirstOrDefault(e => e.Role == PathRole.Amplifier)?.DeviceProfileId ?? "";
        set
        {
            var element = Model.Elements.FirstOrDefault(e => e.Role == PathRole.Amplifier);
            if (element is null)
            {
                if (string.IsNullOrEmpty(value)) return;
                element = new PathElement
                {
                    Role = PathRole.Amplifier,
                    Name = _owner.Devices.FirstOrDefault(d => d.Id == value)?.Name ?? "Amplifier"
                };
                Model.Elements.Add(element);
            }
            element.DeviceProfileId = string.IsNullOrEmpty(value) ? null : value;
            Raise(); Raise(nameof(AmplifierLimitsText)); Raise(nameof(RoleNotes)); Raise(nameof(PathView));
        }
    }

    public string AmplifierLimitsText
    {
        get
        {
            var amp = _owner.Devices.FirstOrDefault(d => d.Id == AmplifierProfileId);
            if (amp is null)
                return "No amplifier is bound: there is no forward limit, the watchdog uses the reflected default of " +
                       $"{Caffeinated.Engine.SetupContext.DefaultMaxReflectedW:F0} W, and there is no AM-peak check.";
            var fwd = amp.Limits.MaxForwardPowerW is { } f ? $"forward ≤ {LinkedPowerEntry.Both(f)}" : "forward limit NOT SET";
            var refl = amp.Limits.MaxReflectedPowerW is { } r ? $"reflected ≤ {LinkedPowerEntry.Both(r)}" : "reflected limit NOT SET";
            return $"Limits from '{amp.Name}': {fwd}, {refl} (edit them in Device List).";
        }
    }

    public IEnumerable<DeviceProfile> Amplifiers => WithNone("(none — no amplifier limits)", DeviceClass.Amplifier);

    /// <summary>A role that can stay unbound offers "(none)" first (A-5): the operator can undo a binding made by mistake.</summary>
    private IEnumerable<DeviceProfile> WithNone(string none, DeviceClass cls) =>
        new[] { new DeviceProfile { Id = "", Name = none, Class = cls } }.Concat(_owner.Devices.Where(d => d.Class == cls));

    // ── switch-unit routing: which panel, which of ITS named paths, in the order they are set ──
    public IEnumerable<DeviceProfile> SwitchUnits => WithNone("(none — not routed by Caffeinated EMC)", DeviceClass.SwitchUnit);

    public string? SwitchUnitProfileId
    {
        get => Model.SwitchUnitProfileId ?? "";
        set
        {
            Model.SwitchUnitProfileId = string.IsNullOrEmpty(value) ? null : value;
            Raise(); Raise(nameof(AvailableSwitchPaths)); Raise(nameof(RouteText)); Raise(nameof(PathView));
        }
    }

    /// <summary>The route as text that the operator can edit: one path per line (or separated by "+"/","), applied from top to bottom.</summary>
    public string SwitchPathsText
    {
        get => string.Join(Environment.NewLine, Model.SwitchPaths);
        set
        {
            Model.SwitchPaths = (value ?? "")
                .Split(new[] { '\r', '\n', '+', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            Raise(); Raise(nameof(RouteText)); Raise(nameof(PathView));
        }
    }

    public string AvailableSwitchPaths
    {
        get
        {
            var unit = _owner.Devices.FirstOrDefault(d => d.Id == SwitchUnitProfileId);
            if (unit?.SwitchMap is null || unit.SwitchMap.Paths.Count == 0)
                return unit is null ? "" : $"'{unit.Name}' has no named paths. Import the EMC32 Device List, or add the paths to its profile.";
            return "Paths on this unit: " + string.Join(", ", unit.SwitchMap.Paths.Select(p => p.Name).OrderBy(n => n, StringComparer.OrdinalIgnoreCase));
        }
    }

    /// <summary>The text that Caffeinated EMC will send for this route, composed exactly as a run composes it.</summary>
    public string RouteText
    {
        get
        {
            var unit = _owner.Devices.FirstOrDefault(d => d.Id == SwitchUnitProfileId);
            if (unit is null)
                return Model.SwitchPaths.Count == 0
                    ? "Caffeinated EMC does not set the route. The rack stays on the path that the last software set."
                    : "Paths are named but no switch unit is bound.";
            if (unit.SwitchMap is null || unit.SwitchMap.CommandTemplate.Length == 0)
                return $"'{unit.Name}' has no relay map. Apply its device pack in Device List.";
            if (Model.SwitchPaths.Count == 0) return "A switch unit is bound. Give the names of the paths that are necessary for this setup.";

            var afterInit = unit.SwitchMap.InitCommands.Select(unit.SwitchMap.TryParse).Where(p => p is not null)
                .GroupBy(p => p!.Value.Register, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.Last()!.Value.Value, StringComparer.OrdinalIgnoreCase);
            var plan = SwitchRouteComposer.Compose(unit.SwitchMap, Model.SwitchPaths, afterInit, runStart: true);
            if (plan.Errors.Count > 0) return "✕ " + string.Join(" ", plan.Errors);

            var relays = string.Join("  ", Model.SwitchPaths.Select(name =>
                string.Join(' ', unit.SwitchMap.Paths.First(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                    .States.Select(kv => $"{kv.Key}_{kv.Value}"))));
            var unverified = plan.UnverifiedMoves.Count > 0 && unit.TouchesHardware
                ? $"  ✕ This route moves UNVERIFIED relay(s) {string.Join(", ", plan.UnverifiedMoves)}. A real run will refuse this route."
                : "";
            return $"✓ Relays: {relays}{Environment.NewLine}   Sent at run start (RF off): {string.Join(" ", plan.Commands)}{unverified}";
        }
    }

    // meter-path corrections (coupler nominal dB + optional ripple table by name)
    public double ForwardCorrectionDb { get => Model.ForwardCorrectionDb; set { Model.ForwardCorrectionDb = value; Raise(); Raise(nameof(PathView)); } }
    public string ForwardCorrectionName { get => Model.ForwardCorrectionName; set { Model.ForwardCorrectionName = value ?? ""; Raise(); Raise(nameof(PathView)); } }
    public double ReflectedCorrectionDb { get => Model.ReflectedCorrectionDb; set { Model.ReflectedCorrectionDb = value; Raise(); Raise(nameof(PathView)); } }
    public string ReflectedCorrectionName { get => Model.ReflectedCorrectionName; set { Model.ReflectedCorrectionName = value ?? ""; Raise(); Raise(nameof(PathView)); } }

    public IEnumerable<DeviceProfile> Generators => _owner.Devices.Where(d => d.Class == DeviceClass.Generator);
    public IEnumerable<DeviceProfile> Meters => _owner.Devices.Where(d => d.Class == DeviceClass.PowerMeter);
    public IEnumerable<DeviceProfile> Probes => WithNone("(none — no field probe)", DeviceClass.FieldProbe);
    public IEnumerable<string> CorrectionNames =>
        new[] { "" }.Concat(_owner.Corrections.Select(c => c.Name).OrderBy(n => n));

    public string RoleNotes => Model.Elements.Count == 0 ? "No imported role hints."
        : "Imported roles: " + string.Join(", ", Model.Elements.Select(e => $"{e.Role}={e.Name}"));

    public string BindingStatus
    {
        get
        {
            var issues = Model.BindingIssues(_owner.Devices);
            return issues.Count == 0 ? "✓ Bound — ready to run" : "⚠ " + string.Join("; ", issues);
        }
    }

    private void RaiseBinding() { Raise(nameof(BindingStatus)); Raise(nameof(PathView)); }

    /// <summary>
    /// The setup as a picture (EMC32's Hardware Setup dialog). Each read builds it again from the
    /// model: it is a view and holds nothing. Thus it always shows the edit in progress, saved or not.
    /// </summary>
    public Caffeinated.Engine.SignalPathView PathView =>
        Caffeinated.Engine.SignalPathView.Build(Model,
            _owner.Devices.GroupBy(d => d.Id).ToDictionary(g => g.Key, g => g.First()));

    /// <summary>After the picture edited the model directly: every binding reads again.</summary>
    public void RaiseAll() => Raise(string.Empty);
}

/// <summary>One band of a rack that an EMC32 import split into a setup per band.</summary>
public sealed record SetupBandOption(string Label, bool IsCurrent, RelayCommand SelectCommand);

public sealed class SetupsTabViewModel : EditorTabViewModel<HardwareSetup>
{
    public ObservableCollection<HardwareSetup> Setups => Owner.Setups;

    public SetupEditViewModel? Edit { get; private set; }

    /// <summary>
    /// The other bands of the same rack: the setups that have the same name before the "[band]" bracket.
    /// With them the operator can change the diagram between low and high band, as the tabs of EMC32's dialog do.
    /// </summary>
    public IReadOnlyList<SetupBandOption> Bands
    {
        get
        {
            if (Selected is null) return Array.Empty<SetupBandOption>();
            var baseName = Caffeinated.Engine.SignalPathView.BandBaseName(Selected.Name);
            return Owner.Setups
                .Where(s => Caffeinated.Engine.SignalPathView.BandBaseName(s.Name).Equals(baseName, StringComparison.OrdinalIgnoreCase))
                .Select(s => new SetupBandOption(
                    Caffeinated.Engine.SignalPathView.BandLabel(s.Name) is { Length: > 0 } band ? band : s.Name,
                    ReferenceEquals(s, Selected),
                    new RelayCommand(() => Selected = s)))
                .ToList();
        }
    }

    public bool HasBands => Bands.Count > 1;

    public RelayCommand NewCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DeleteCommand { get; }

    public SetupsTabViewModel(MainViewModel owner) : base(owner)
    {
        NewCommand = new RelayCommand(NewSetup);
        SaveCommand = new RelayCommand(() => Commit(quiet: false), () => Selected is not null);
        DeleteCommand = new RelayCommand(Delete, () => Selected is not null);
        Open(owner.Setups.FirstOrDefault());
    }

    protected override string Kind => "setup";
    protected override string NameOf(HardwareSetup item) => item.Name;
    protected override ObservableCollection<HardwareSetup> Items => Owner.Setups;
    protected override void WriteToDisk(HardwareSetup copy) => Owner.SaveSetup(copy);

    protected override void CreateEdit(HardwareSetup? copy)
    {
        Edit = copy is null ? null : new SetupEditViewModel(copy, Owner);
        Raise(nameof(Edit));
    }

    protected override void OnOpened()
    {
        Raise(nameof(Bands));
        Raise(nameof(HasBands));
    }

    protected override void AfterSave(HardwareSetup saved) =>
        SaveNote = $"{SavedAt(saved.Name)} {saved.BindingIssuesText(Owner.Devices)}".Trim();

    private void NewSetup()
    {
        if (!ConfirmLeave()) return;
        var s = new HardwareSetup { Name = LabStore.UniqueName("New setup", Owner.Setups.Select(x => x.Name)), StationId = Owner.StationId };
        Owner.Setups.Add(s);
        Owner.SaveSetup(s);
        Open(s);
        Owner.BuildTree();
    }

    private void Delete()
    {
        if (Selected is not { } item) return;
        // the items that the delete strands: the tables and references recorded on this setup (they stay, as records)
        var strands = DeviceUse.SetupDeleteWarning(item, Owner.Cals, Owner.GainReferences);
        if (Dialogs.Show($"Delete setup '{item.Name}'?" + (strands is null ? "" : $"\n\n{strands}"), "Confirm delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) != MessageBoxResult.Yes) return;
        foreach (var path in LabStore.FilesOf(Owner.Data.HardwareSetups, ".setup.json", item.Id))
            Owner.DeleteAudited(path, "setup", item.Name);
        Owner.Setups.Remove(item);
        Open(Owner.Setups.FirstOrDefault());
        Owner.BuildTree();
    }
}

internal static class SetupExtensions
{
    public static string BindingIssuesText(this HardwareSetup s, IReadOnlyCollection<DeviceProfile> profiles)
    {
        var issues = s.BindingIssues(profiles);
        return issues.Count == 0 ? "Bound — ready to run." : "Still unbound: " + string.Join("; ", issues);
    }
}

/// <summary>One band segment of a template. It binds the segment to a Caffeinated EMC setup + cal table.</summary>
public sealed class SegmentEditViewModel : ObservableObject
{
    public BandSegment Model { get; }
    private readonly MainViewModel _owner;
    private readonly TestTemplate _template;

    public SegmentEditViewModel(BandSegment model, MainViewModel owner, TestTemplate template)
    {
        Model = model;
        _owner = owner;
        _template = template;
    }

    public string Name { get => Model.Name; set { Model.Name = value; Raise(); } }
    public double StartMHz { get => Model.StartHz / 1e6; set { Model.StartHz = value * 1e6; Raise(); RaiseFrequencies(); } }
    public double StopMHz { get => Model.StopHz / 1e6; set { Model.StopHz = value * 1e6; Raise(); RaiseFrequencies(); } }
    public double StepPercent { get => Model.StepPercent; set { Model.StepPercent = value; Raise(); RaiseFrequencies(); } }

    // ── how the band's frequencies are chosen: log steps, linear steps, or a product standard's spot list ──
    public const string LogChoice = "Log steps (%)";
    public const string LinearChoice = "Linear steps (MHz)";
    public const string ListChoice = "Spot frequencies (MHz)";
    public static IReadOnlyList<string> SteppingChoices { get; } = new[] { LogChoice, LinearChoice, ListChoice };
    public string SteppingChoice
    {
        get => Model.Stepping switch { FrequencyStepping.Linear => LinearChoice, FrequencyStepping.List => ListChoice, _ => LogChoice };
        set
        {
            if (value is null) return;
            var mode = value == LinearChoice ? FrequencyStepping.Linear : value == ListChoice ? FrequencyStepping.List : FrequencyStepping.Logarithmic;
            if (mode == Model.Stepping) return;
            Model.Stepping = mode;
            Raise(); Raise(nameof(IsLog)); Raise(nameof(IsLinear)); Raise(nameof(IsRange)); Raise(nameof(IsList));
            RaiseFrequencies();
        }
    }
    public bool IsLog => Model.Stepping == FrequencyStepping.Logarithmic;
    public bool IsLinear => Model.Stepping == FrequencyStepping.Linear;
    public bool IsRange => Model.Stepping != FrequencyStepping.List;
    public bool IsList => Model.Stepping == FrequencyStepping.List;
    public double StepMHz { get => Model.StepHz / 1e6; set { Model.StepHz = value * 1e6; Raise(); RaiseFrequencies(); } }

    public static IReadOnlyList<string> PolarisationChoices { get; } = new[] { "Both polarisations", "Vertical only", "Horizontal only" };
    public string PolarisationChoice
    {
        get => PolarisationChoices[(int)Model.Polarisations];
        set
        {
            var i = PolarisationChoices.ToList().IndexOf(value ?? "");
            if (i < 0) return;
            Model.Polarisations = (BandPolarisations)i;
            Raise();
        }
    }

    private string? _spotError;
    /// <summary>The spot list as typed: MHz, separated by commas, spaces or lines. The range follows the list.</summary>
    public string SpotListText
    {
        get => string.Join(", ", Model.SpotFrequenciesHz.Select(hz => (hz / 1e6).ToString("0.######", CultureInfo.InvariantCulture)));
        set
        {
            if (FrequencyList.TryParseMhzList(value, out var hz, out var error))
            {
                _spotError = null;
                Model.SpotFrequenciesHz = hz;
                if (hz.Count > 0) { Model.StartHz = hz.Min(); Model.StopHz = hz.Max(); }
            }
            else _spotError = error;
            Raise(); RaiseFrequencies();
        }
    }

    /// <summary>What the band will run, in words and as a count — or why it cannot.</summary>
    public string FrequenciesText
    {
        get
        {
            if (_spotError is not null) return $"✕ {_spotError} — the list was not changed";
            try
            {
                var n = Model.Frequencies().PointsHz.Count;
                return $"{Model.DescribeFrequencies()} — {n} frequenc{(n == 1 ? "y" : "ies")} per position";
            }
            catch (ArgumentException ex) { return $"✕ {ex.Message}"; }
        }
    }
    private void RaiseFrequencies() => Raise(nameof(FrequenciesText));

    /// <summary>This band's own test level; blank = the template's target.</summary>
    public string LevelText
    {
        get => ParseHelp.Show(Model.TargetValue);
        set { Model.TargetValue = ParseHelp.Nullable(value) is { } v && v > 0 ? v : null; Raise(); }
    }

    /// <summary>
    /// The setup that this band runs on, as the combo shows it (by name). A template can hold the
    /// Id of the setup and not its name (the plan resolves the two). Thus the getter maps an Id to the
    /// name that the combo can show. A combo that the operator did not touch does not change the stored value.
    /// </summary>
    public string HardwareSetupId
    {
        // older templates hold the NAME of the setup; the combo shows the setup in the two cases and stores its
        // id after the operator selects one, so that a later rename of the setup keeps the binding (R-3)
        get => _owner.Setups.FirstOrDefault(s => s.Id == Model.HardwareSetupId || s.Name == Model.HardwareSetupId)?.Id ?? Model.HardwareSetupId;
        set
        {
            if (value is null || value == HardwareSetupId) return;
            Model.HardwareSetupId = value;
            Raise();
        }
    }
    public string CalTableName { get => Model.CalTableName; set { Model.CalTableName = value; Raise(); } }
    public string CalTableNameH { get => Model.CalTableNameH; set { Model.CalTableNameH = value ?? ""; Raise(); } }

    public IEnumerable<HardwareSetup> Setups => _owner.Setups;
    public IEnumerable<CalTable> Cals => _owner.Cals;
    public IEnumerable<string> CalNamesOptional =>
        new[] { "" }.Concat(_owner.Cals.Select(c => c.Name).OrderBy(n => n));

    // ── this band's own test signal (null = the template's): the signals of the standards as
    // presets, and the signal of a template that was edited by hand ──
    public const string TemplateChoice = "Template's";
    private static readonly (string Name, Func<Modulation> Make)[] Presets =
    {
        ("CW", () => Modulation.Cw()),
        ("AM 80 % 1 kHz — carrier held (IEC 61000-4-3)", () => Modulation.Iec61000_4_3()),
        ("AM 80 % 1 kHz — peak-conserving (ISO 11452-1)", () => Modulation.Iso11452Am()),
        ("AM 80 % 400 Hz — carrier held (IEC 60945)", () => new Modulation { Kind = "AM", DepthPercent = 80, RateHz = 400 }),
        ("PM 18 Hz, 50 % (IEC 60601-1-2 Table 9)", () => Modulation.Pulse(18, 50)),
        ("PM 217 Hz, 50 % (IEC 60601-1-2 Table 9)", () => Modulation.Pulse(217, 50)),
        ("PM 1 Hz, 50 % — on/off", () => Modulation.Pulse(1, 50)),
        ("FM ±5 kHz, 1 kHz (IEC 60601-1-2 Table 9)", () => Modulation.Fm(5000, 1000)),
        ("PM 577 µs / 4600 µs (ISO 11452-1:2015, OEM plans)", () => Modulation.Iso11452Pulse()),
        ("PM 3 µs / 3333 µs — type 2, radar (ISO 11452-1:2025)", () => Modulation.Iso11452PulseType2()),
        ("PM 500 µs / 1000 µs — type 3, digital mobile (ISO 11452-1:2025)", () => Modulation.Iso11452PulseType3())
    };
    private string? CustomChoice =>
        Model.Modulation is { } m && Presets.All(p => !p.Make().SameAs(m)) ? $"Custom: {m.Describe()}" : null;

    public IReadOnlyList<string> ModulationChoices
    {
        get
        {
            var list = new List<string> { TemplateChoice };
            list.AddRange(Presets.Select(p => p.Name));
            if (CustomChoice is { } custom) list.Add(custom);
            return list;
        }
    }

    public string ModulationChoice
    {
        get => Model.Modulation is { } m
            ? Presets.FirstOrDefault(p => p.Make().SameAs(m)).Name ?? CustomChoice ?? TemplateChoice
            : TemplateChoice;
        set
        {
            if (value is null || value == ModulationChoice) return;
            if (value == TemplateChoice) Model.Modulation = null;
            else if (Presets.FirstOrDefault(p => p.Name == value).Make is { } make) Model.Modulation = make();
            Raise(); Raise(nameof(ModulationChoices)); Raise(nameof(ModulationText));
        }
    }

    /// <summary>The signal that this band runs with: the signal of the template if the band has none of its own.</summary>
    public string ModulationText =>
        Model.Modulation is { } m ? m.Describe() : $"runs the template's: {_template.Modulation.Describe()}";
    public void RaiseModulation() => Raise(nameof(ModulationText));
}

/// <summary>One EUT monitor channel row in the template editor (P1.5).</summary>
public sealed class MonitorEditViewModel : ObservableObject
{
    public MonitorChannelConfig Model { get; }
    public RelayCommand RemoveCommand { get; }

    public static IReadOnlyList<MonitorChannelType> TypeOptions { get; } = Enum.GetValues<MonitorChannelType>();
    public static IReadOnlyList<MonitorPolicy> PolicyOptions { get; } = Enum.GetValues<MonitorPolicy>();

    public MonitorEditViewModel(MonitorChannelConfig model, Action<MonitorEditViewModel> remove)
    {
        Model = model;
        RemoveCommand = new RelayCommand(() => remove(this));
    }

    public string Name { get => Model.Name; set { Model.Name = value; Raise(); } }
    public MonitorChannelType Type
    {
        get => Model.Type;
        set { Model.Type = value; Raise(); Raise(nameof(IsSerial)); Raise(nameof(IsTcp)); Raise(nameof(TargetHint)); }
    }
    public MonitorPolicy Policy { get => Model.Policy; set { Model.Policy = value; Raise(); } }
    public string Target { get => Model.Target; set { Model.Target = value; Raise(); } }
    public int Port { get => Model.Port; set { Model.Port = value; Raise(); } }
    public int TimeoutMs { get => Model.TimeoutMs; set { Model.TimeoutMs = value; Raise(); } }
    public int BaudRate { get => Model.BaudRate; set { Model.BaudRate = value; Raise(); } }
    public string PollCommand { get => Model.PollCommand; set { Model.PollCommand = value; Raise(); } }
    public string ExpectPattern { get => Model.ExpectPattern; set { Model.ExpectPattern = value; Raise(); } }
    public string ErrorPattern { get => Model.ErrorPattern; set { Model.ErrorPattern = value; Raise(); } }
    public int SilenceTimeoutMs { get => Model.SilenceTimeoutMs; set { Model.SilenceTimeoutMs = value; Raise(); } }

    public bool IsSerial => Type == MonitorChannelType.Serial;
    public bool IsTcp => Type == MonitorChannelType.Tcp;
    public string TargetHint => Type switch
    {
        MonitorChannelType.Serial => "COM port (e.g. COM3)",
        MonitorChannelType.Video => "camera name as the Rehearse tab lists it, or 'demo' — empty = the Rehearse tab's camera",
        _ => "host or IP"
    };
}

/// <summary>A wrapper for a TestTemplate that the form can edit.</summary>
public sealed class TemplateEditViewModel : ObservableObject
{
    public TestTemplate Model { get; }
    private readonly MainViewModel _owner;

    public ObservableCollection<SegmentEditViewModel> Segments { get; } = new();
    public ObservableCollection<MonitorEditViewModel> Monitors { get; } = new();

    public TemplateEditViewModel(TestTemplate model, MainViewModel owner)
    {
        Model = model;
        _owner = owner;
        ReportPicks = new ReportPicksViewModel(model.ReportTemplates, owner.Settings.Reports.Radiated.Select(r => (r.Name, r.Description)));
        foreach (var seg in model.Segments) Segments.Add(new SegmentEditViewModel(seg, owner, model));
        foreach (var ch in model.MonitorChannels) Monitors.Add(new MonitorEditViewModel(ch, RemoveMonitor));

        AddSegmentCommand = new RelayCommand(AddSegment);
        RemoveSegmentCommand = new ParamCommand(p => RemoveSegment(p as SegmentEditViewModel ?? SelectedSegment));
        AddMonitorCommand = new RelayCommand(AddMonitor);
    }

    public RelayCommand AddMonitorCommand { get; }

    /// <summary>The lab's radiated report templates (Settings → Reports). The program writes the ticked templates adjacent to the record at close. This object writes the list of the model.</summary>
    public ReportPicksViewModel ReportPicks { get; }

    private void AddMonitor()
    {
        var ch = new MonitorChannelConfig { Name = $"EUT channel {Model.MonitorChannels.Count + 1}" };
        Model.MonitorChannels.Add(ch);
        Monitors.Add(new MonitorEditViewModel(ch, RemoveMonitor));
    }

    private void RemoveMonitor(MonitorEditViewModel row)
    {
        Model.MonitorChannels.Remove(row.Model);
        Monitors.Remove(row);
    }

    public string Name { get => Model.Name; set { Model.Name = value; Raise(); } }
    public string Standard { get => Model.Standard; set { Model.Standard = value; Raise(); Raise(nameof(StandardText)); } }

    /// <summary>The effect on the run when the template names this standard: the rules that Caffeinated EMC then applies to the run.</summary>
    public string StandardText => StandardRules.FamilyOf(Model.Standard) switch
    {
        StandardFamily.Iec61000_4_3 => "Caffeinated EMC applies the IEC 61000-4-3 rules: it refuses a dwell less than 0.5 s or a step more than 1 %. It gives a warning if there is only one polarisation.",
        StandardFamily.Iso11452 => "Caffeinated EMC applies the ISO 11452-1 rules: it refuses a dwell less than 1 s or a step outside Table 2.",
        _ => "Caffeinated EMC applies no standard rule: the template sets its own frequencies, steps and dwell."
    };

    /// <summary>The source of the numbers: standard, edition, clause. The report prints it.</summary>
    public string Source { get => Model.Source; set { Model.Source = value ?? ""; Raise(); } }
    public double TargetValue { get => Model.TargetValue; set { Model.TargetValue = value; Raise(); } }

    /// <summary>
    /// Operator positions, one per line. Each position gets a prompt and its own pass through the
    /// segments. A position that has "H" as its last '/'-token plays the H cal table of the segment.
    /// An empty box keeps one default position: a template always has a position to run in.
    /// </summary>
    public string PositionsText
    {
        get => string.Join(Environment.NewLine, Model.Positions);
        set
        {
            var list = (value ?? "").Split('\n').Select(p => p.Trim()).Where(p => p.Length > 0).ToList();
            Model.Positions = list.Count > 0 ? list : new List<string> { "Face 1 / V" };
            Raise();
        }
    }
    public double DwellSeconds { get => Model.DwellSeconds; set { Model.DwellSeconds = value; Raise(); } }
    // ── the test signal: CW, AM (the IEC or the ISO reading of it) or pulse ──
    public static IReadOnlyList<string> ModKinds { get; } = new[] { "CW", "AM", "PM", "FM" };
    public string ModKind
    {
        get => !Model.Modulation.Enabled ? "CW" : Model.Modulation.IsPulse ? "PM" : Model.Modulation.IsFm ? "FM" : "AM";
        set
        {
            if (value is null) return;
            Model.Modulation.Enabled = value != "CW";
            if (value != "CW") Model.Modulation.Kind = value;
            Raise(); RaiseModulation();
        }
    }
    public bool ModIsAm => Model.Modulation.IsAm;
    public bool ModIsPulse => Model.Modulation.IsPulse;
    public bool ModIsFm => Model.Modulation.IsFm;
    public double ModDeviation { get => Model.Modulation.DeviationHz; set { Model.Modulation.DeviationHz = value; Raise(); RaiseModulation(); } }
    // a pulse given as product standards give it (a rate and a duty cycle) sets the same on-time and period
    public double ModPulseRateHz
    {
        get => Model.Modulation.PulsePeriodUs > 0 ? Math.Round(1e6 / Model.Modulation.PulsePeriodUs, 6) : 0;
        set
        {
            if (!(value > 0)) return;
            var duty = ModPulseDutyPercent;
            var p = Modulation.Pulse(value, duty > 0 ? duty : 50);
            Model.Modulation.PulsePeriodUs = p.PulsePeriodUs; Model.Modulation.PulseOnUs = p.PulseOnUs;
            Raise(); Raise(nameof(ModPulseOnUs)); Raise(nameof(ModPulsePeriodUs)); RaiseModulation();
        }
    }
    public double ModPulseDutyPercent
    {
        get => Math.Round(Model.Modulation.PulseDutyCycle * 100, 3);
        set
        {
            if (!(value > 0) || value >= 100 || !(Model.Modulation.PulsePeriodUs > 0)) return;
            Model.Modulation.PulseOnUs = Math.Round(Model.Modulation.PulsePeriodUs * value / 100, 3);
            Raise(); Raise(nameof(ModPulseOnUs)); RaiseModulation();
        }
    }
    public double ModDepth { get => Model.Modulation.DepthPercent; set { Model.Modulation.DepthPercent = value; Raise(); RaiseModulation(); } }
    public double ModRate { get => Model.Modulation.RateHz; set { Model.Modulation.RateHz = value; Raise(); RaiseModulation(); } }
    public bool ModPeakConserving
    {
        get => Model.Modulation.PeakConserving;
        set { Model.Modulation.PeakConserving = value; Raise(); RaiseModulation(); }
    }
    public double ModPulseOnUs { get => Model.Modulation.PulseOnUs; set { Model.Modulation.PulseOnUs = value; Raise(); Raise(nameof(ModPulseDutyPercent)); RaiseModulation(); } }
    public double ModPulsePeriodUs { get => Model.Modulation.PulsePeriodUs; set { Model.Modulation.PulsePeriodUs = value; Raise(); Raise(nameof(ModPulseRateHz)); Raise(nameof(ModPulseDutyPercent)); RaiseModulation(); } }

    /// <summary>The signal in words, and its effect on the level at which the cal must be made.</summary>
    public string ModText
    {
        get
        {
            var m = Model.Modulation;
            var problems = m.Problems();
            if (problems.Count > 0) return string.Join("; ", problems);
            return m.Describe() + (
                !m.Enabled ? "" :
                m.IsPulse ? " — the quirk pulseModulator=true is necessary on the generator's profile. The dwell must not be shorter than one period." :
                m.IsFm ? " — the quirk fmModulator=true is necessary on the generator's profile." :
                m.PeakConserving ? $" — the program expects the cal at the test level. In the dwell, the carrier is {-m.CarrierOffsetDb:0.0} dB below the test level." :
                $" — the program expects the cal at {Math.Sqrt(m.PeakPowerFactor):0.0#} × the test level (the peak increases by {m.PeakHeadroomDb:0.0} dB).");
        }
    }
    private void RaiseModulation()
    {
        Raise(nameof(ModIsAm)); Raise(nameof(ModIsPulse)); Raise(nameof(ModIsFm)); Raise(nameof(ModText));
        foreach (var s in Segments) s.RaiseModulation();
    }
    public bool AllowCalInterpolation { get => Model.AllowCalInterpolation; set { Model.AllowCalInterpolation = value; Raise(); } }

    // ── level setting during the test (S-1): substitution on forward power, or replay by choice ──
    public const string LevelOnForward = "Forward power — substitution";
    public const string LevelReplay = "Generator level — replay the calibration";
    public static IReadOnlyList<string> LevellingChoices { get; } = new[] { LevelOnForward, LevelReplay };
    public string LevellingChoice
    {
        get => Model.Levelling == PlaybackLevelling.GeneratorLevel ? LevelReplay : LevelOnForward;
        set
        {
            if (value is null) return;
            Model.Levelling = value == LevelReplay ? PlaybackLevelling.GeneratorLevel : PlaybackLevelling.ForwardPower;
            Raise(); Raise(nameof(LevellingText));
        }
    }
    public string LevellingText => Model.Levelling == PlaybackLevelling.ForwardPower
        ? "The program levels on the power meter to the forward power of the cal, within the trip margin of the calibrated drive. The program records the drive that it used. If a cal has computed forward power, the program replays the cal instead."
        : "The program replays the calibrated generator level and only does a check of the forward power. The report records this choice.";

    public bool ThresholdSearchEnabled { get => Model.ThresholdSearchEnabled; set { Model.ThresholdSearchEnabled = value; Raise(); } }
    public double ThresholdStepDb { get => Model.ThresholdStepDb; set { Model.ThresholdStepDb = value; Raise(); } }
    public double ThresholdFloorDb { get => Model.ThresholdFloorDb; set { Model.ThresholdFloorDb = value; Raise(); } }

    // ── safety margins: tight by default, loosened only by a person, per template ──
    public double OverExpectationTripDb
    {
        get => Model.Margins.OverExpectationTripDb;
        set { Model.Margins.OverExpectationTripDb = value; Raise(); Raise(nameof(MarginsText)); }
    }
    public double ForwardToleranceDb
    {
        get => Model.Margins.ForwardToleranceDb;
        set { Model.Margins.ForwardToleranceDb = value; Raise(); Raise(nameof(MarginsText)); }
    }
    public double UnderExpectationHaltDb
    {
        get => Model.Margins.UnderExpectationHaltDb;
        set { Model.Margins.UnderExpectationHaltDb = value; Raise(); Raise(nameof(MarginsText)); }
    }

    public void ResetMargins()
    {
        Model.Margins = new SafetyMargins();
        Raise(nameof(OverExpectationTripDb)); Raise(nameof(ForwardToleranceDb)); Raise(nameof(UnderExpectationHaltDb));
        Raise(nameof(MarginsText));
    }

    /// <summary>The meaning of these numbers for a run, in words. It also says when a run cannot use them.</summary>
    public string MarginsText
    {
        get
        {
            var problems = Model.Margins.Problems();
            if (problems.Count > 0) return "✕ " + string.Join("; ", problems) + " — the program will refuse a run.";
            return Model.Margins.IsLoosened
                ? $"⚠ LOOSENED from the defaults (+{SafetyMargins.DefaultOverExpectationTripDb:0.0} / −{SafetyMargins.DefaultUnderExpectationHaltDb:0.0} / " +
                  $"±{SafetyMargins.DefaultForwardToleranceDb:0.0} dB). The readiness card shows this, and the program records it in each session that runs with this template."
                : $"Tight defaults. Allowed: trip {SafetyMargins.MinOverExpectationTripDb:0.#}–{SafetyMargins.MaxOverExpectationTripDb:0.#} dB, " +
                  $"halt {SafetyMargins.MinUnderExpectationHaltDb:0.#}–{SafetyMargins.MaxUnderExpectationHaltDb:0.#} dB, " +
                  $"tolerance {SafetyMargins.MinForwardToleranceDb:0.#}–{SafetyMargins.MaxForwardToleranceDb:0.#} dB.";
        }
    }

    public bool ReviewRequired { get => Model.ReviewRequired; set { Model.ReviewRequired = value; Raise(); Raise(nameof(ReviewText)); } }
    public string ReviewText => Model.ReviewRequired
        ? "⚠ Review required. Compare the template with the test plan and bind each band. Then clear the flag. The template cannot run until you clear the flag."
        : "✓ Cleared for use";

    private SegmentEditViewModel? _selectedSegment;
    public SegmentEditViewModel? SelectedSegment { get => _selectedSegment; set => Set(ref _selectedSegment, value); }

    public RelayCommand AddSegmentCommand { get; }
    public ParamCommand RemoveSegmentCommand { get; }

    private void AddSegment()
    {
        // the segment has its own name from the start: the plan refuses two bands that have the same name
        var seg = new BandSegment { Name = LabStore.UniqueName("New segment", Model.Segments.Select(s => s.Name)), StartHz = 80e6, StopHz = 1e9, StepPercent = 1 };
        Model.Segments.Add(seg);
        Segments.Add(new SegmentEditViewModel(seg, _owner, Model));
    }

    private void RemoveSegment(SegmentEditViewModel? segment)
    {
        if (segment is null) return;
        Model.Segments.Remove(segment.Model);
        Segments.Remove(segment);
        if (ReferenceEquals(SelectedSegment, segment)) SelectedSegment = null;
    }
}

public sealed class TemplatesTabViewModel : EditorTabViewModel<TestTemplate>
{
    public ObservableCollection<TestTemplate> Templates => Owner.Templates;

    public TemplateEditViewModel? Edit { get; private set; }

    public RelayCommand NewCommand { get; }
    public ParamCommand NewFromPresetCommand { get; }
    public RelayCommand SaveCommand { get; }
    public RelayCommand DeleteCommand { get; }
    public RelayCommand ClearReviewCommand { get; }

    /// <summary>The templates of the standards that "＋ New from a standard" offers.</summary>
    public IReadOnlyList<TemplatePreset> Presets => TemplatePresets.All;

    public TemplatesTabViewModel(MainViewModel owner) : base(owner)
    {
        NewCommand = new RelayCommand(NewTemplate);
        NewFromPresetCommand = new ParamCommand(p => { if (p is TemplatePreset preset) NewFromPreset(preset); });
        SaveCommand = new RelayCommand(() => Commit(quiet: false), () => Selected is not null);
        DeleteCommand = new RelayCommand(Delete, () => Selected is not null);
        ClearReviewCommand = new RelayCommand(ClearReview, () => Edit?.ReviewRequired == true);
        Open(owner.Templates.FirstOrDefault());
    }

    protected override string Kind => "template";
    protected override string NameOf(TestTemplate item) => item.Name;
    protected override ObservableCollection<TestTemplate> Items => Owner.Templates;
    protected override void WriteToDisk(TestTemplate copy) => Owner.SaveTemplate(copy);

    protected override void CreateEdit(TestTemplate? copy)
    {
        Edit = copy is null ? null : new TemplateEditViewModel(copy, Owner);
        Raise(nameof(Edit));
    }

    protected override void AfterSave(TestTemplate saved)
    {
        var unbound = saved.Segments
            .Where(s => string.IsNullOrEmpty(s.HardwareSetupId) || string.IsNullOrEmpty(s.CalTableName))
            .ToList();
        SaveNote = SavedAt(saved.Name) + (unbound.Count == 0
            ? " Every band is bound to a setup and a cal table."
            : $" For {unbound.Count} band(s), a hardware setup, a cal table or both are necessary before this template can run.");
    }

    private void NewTemplate()
    {
        if (!ConfirmLeave()) return;
        var t = new TestTemplate { Name = LabStore.UniqueName("New template", Owner.Templates.Select(x => x.Name)) };
        Owner.Templates.Add(t);
        Owner.SaveTemplate(t);
        Open(t);
        Owner.BuildTree();
    }

    /// <summary>
    /// A template that a standard defines (<see cref="TemplatePresets"/>): its bands, levels, signals and
    /// positions, with the clause that they come from. The program creates it review-required and unbound:
    /// the lab compares it with its test plan, binds each band to a setup and a cal table, and clears it.
    /// A name that is in use gets a number, so that a second copy never overwrites the first.
    /// </summary>
    private void NewFromPreset(TemplatePreset preset)
    {
        if (!ConfirmLeave()) return;
        var t = TemplatePresets.Create(preset);
        t.Name = LabStore.UniqueName(t.Name, Owner.Templates.Select(x => x.Name));
        Owner.Templates.Add(t);
        Owner.SaveTemplate(t);
        Open(t);
        Owner.BuildTree();
    }

    private void ClearReview()
    {
        if (Edit is null) return;
        Edit.ReviewRequired = false;
        Commit(quiet: false);
    }

    private void Delete()
    {
        if (Selected is not { } item) return;
        if (Dialogs.Show($"Delete template '{item.Name}'?", "Confirm delete",
                MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes) return;
        foreach (var path in LabStore.FilesOf(Owner.Data.Templates, ".template.json", item.Id))
            Owner.DeleteAudited(path, "template", item.Name);
        Owner.Templates.Remove(item);
        Open(Owner.Templates.FirstOrDefault());
        Owner.BuildTree();
    }
}
