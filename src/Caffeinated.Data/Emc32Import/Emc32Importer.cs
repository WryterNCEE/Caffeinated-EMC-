using Caffeinated.Core;

namespace Caffeinated.Data.Emc32Import;

public sealed class ImportResult
{
    public List<DeviceProfile> Devices { get; } = new();
    public List<HardwareSetup> Setups { get; } = new();
    public List<CalTable> CalTables { get; } = new();
    public List<CorrectionTable> CorrectionTables { get; } = new();
    public List<TestTemplate> Templates { get; } = new();
    public List<FrequencyList> FrequencyLists { get; } = new();

    /// <summary>A log that a person can read. Every unmapped field and every unresolved reference goes into it.</summary>
    public List<string> Log { get; } = new();

    public void Note(string message) => Log.Add(message);

    public int TotalImported =>
        Devices.Count + Setups.Count + CalTables.Count + CorrectionTables.Count +
        Templates.Count + FrequencyLists.Count;

    /// <summary>After <see cref="SaveTo"/>: the new files that were written into CaffeinatedData.</summary>
    public int Written { get; private set; }

    /// <summary>After <see cref="SaveTo"/>: the objects that already had a file. That file was not changed (R-12).</summary>
    public int Kept { get; private set; }

    /// <summary>The setups with a forward path that is not resolved from the Device List yet (subrange AmpFwdPath).</summary>
    internal List<(HardwareSetup Setup, string FwdPath, string Amp)> PathWiring { get; } = new();

    /// <summary>The templates, each with the reference cal table (leaf name) that its EMC32 file names.</summary>
    internal List<(TestTemplate Template, string CalName)> TemplateCalRefs { get; } = new();

    /// <summary>The setups, each with the names of the EMC32 signal-path devices of its subrange, in the order of switching.</summary>
    internal List<(HardwareSetup Setup, List<string> SignalPaths)> RouteWiring { get; } = new();

    /// <summary>
    /// Writes all imported objects into a CaffeinatedData store and returns the path of the import log.
    /// There is one implementation for File → Import of the app and for the headless caffeinated-import tool.
    /// Thus a bench data folder that a script builds is byte-for-byte the same as the folder that the app writes.
    /// </summary>
    public string SaveTo(CaffeinatedDataLayout data, AuditLog? audit = null)
    {
        // every file that this writes into the lab's data is logged (roadmap R-2), and no file that it finds is
        // replaced (R-12). It is possible that an object already in CaffeinatedData was bound, cleared or corrected
        // in Caffeinated EMC after the last import. A re-import that overwrites it would silently undo that work
        int written = 0, kept = 0; // copied to Written/Kept at the end
        void Put<T>(string file, T value, string kind, string name)
        {
            if (File.Exists(file))
            {
                kept++;
                Note($"{name}: a {kind} of this name is already in CaffeinatedData — kept as it is (it may have been edited since); " +
                     "the imported copy was NOT written. Rename or remove the existing one to import it again.");
                return;
            }
            if (audit is null) JsonStore.Save(file, value);
            else audit.Write(file, kind, name, () => JsonStore.Save(file, value), "imported from EMC32");
            written++;
        }

        // Devices first: the importer makes only switch units (their named paths are
        // rack wiring, which is in the Device List of EMC32). A device file that already exists is
        // a bench fact (transport, quirks, relay map, verified flags). Thus ONLY its named paths
        // are refreshed, and the setups are pointed again at the profile that is really there.
        foreach (var d in Devices)
        {
            var file = Path.Combine(data.Devices, $"{CaffeinatedDataLayout.SafeFile(d.Name)}.device.json");
            if (!File.Exists(file)) { Put(file, d, "device", d.Name); continue; }

            var existing = JsonStore.Load<DeviceProfile>(file);
            existing.SwitchMap ??= new SwitchUnitMap();
            foreach (var path in d.SwitchMap?.Paths ?? new List<SwitchPath>())
            {
                existing.SwitchMap.Paths.RemoveAll(p => p.Name.Equals(path.Name, StringComparison.OrdinalIgnoreCase));
                existing.SwitchMap.Paths.Add(path);
            }
            // the one deliberate refresh: the named paths come from the Device List of EMC32, and all other data stays
            if (audit is null) JsonStore.Save(file, existing);
            else audit.Write(file, "device", existing.Name, () => JsonStore.Save(file, existing), "named switch paths refreshed from EMC32");
            foreach (var s in Setups.Where(s => s.SwitchUnitProfileId == d.Id)) s.SwitchUnitProfileId = existing.Id;
            Note($"{d.Name}: device profile already exists — refreshed its {d.SwitchMap?.Paths.Count ?? 0} named switch path(s), left everything else alone");
        }

        foreach (var c in CalTables)
            Put(Path.Combine(data.Tables, $"{CaffeinatedDataLayout.SafeFile(c.Name)}.cal.json"), c, "cal-table", c.Name);
        foreach (var t in CorrectionTables)
            Put(Path.Combine(data.Tables, $"{CaffeinatedDataLayout.SafeFile(t.Name)}.corr.json"), t, "correction", t.Name);
        foreach (var fl in FrequencyLists)
            Put(Path.Combine(data.Tables, $"{CaffeinatedDataLayout.SafeFile(fl.Name)}.freq.json"), fl, "frequency-list", fl.Name);
        foreach (var s in Setups)
            Put(Path.Combine(data.HardwareSetups, $"{CaffeinatedDataLayout.SafeFile(s.Name)}.setup.json"), s, "setup", s.Name);
        foreach (var tp in Templates)
            Put(Path.Combine(data.Templates, $"{CaffeinatedDataLayout.SafeFile(tp.Name)}.template.json"), tp, "template", tp.Name);

        Note($"Written: {written} new file(s); kept: {kept} already in CaffeinatedData (not overwritten)" +
             (Devices.Count > 0 ? $"; device profiles: {Devices.Count} (named switch paths refreshed where one existed)" : ""));

        var logPath = Path.Combine(data.Root, $"import-{DateTime.Now:yyyyMMdd-HHmmss}.log");
        DurableFile.WriteAllText(logPath, string.Join(Environment.NewLine, Log) + Environment.NewLine);
        audit?.Record("emc32.imported", Path.GetFileName(logPath), logPath, null,
                      $"{written} written, {kept} kept as they were; the import log lists each");
        Written = written;
        Kept = kept;
        return logPath;
    }
}

/// <summary>
/// A one-way EMC32 → Caffeinated EMC importer (design-plan §7.4, docs/emc32-format-notes.md).
/// Every imported object has the ReviewRequired flag until a person clears it. The scope is
/// the radiated-immunity path (P0): cal tables, templates, hardware setups, corrections.
/// </summary>
public static class Emc32Importer
{
    public static ImportResult ImportFolder(string root)
    {
        var result = new ImportResult();
        if (!Directory.Exists(root))
        {
            result.Note($"Folder not found: {root}");
            return result;
        }

        // oldest → newest, so that the newest of the duplicates with the same name has priority in the dedupe pass
        // (EMC32 copies configs into every test folder; the newest copy is the live copy)
        var files = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .OrderBy(File.GetLastWriteTimeUtc)
            .ToList();

        string? deviceListPath = null;
        foreach (var path in files)
        {
            var ext = Path.GetExtension(path);
            try
            {
                switch (ext.ToLowerInvariant())
                {
                    case ".referencecalib": result.CalTables.AddRange(ImportCalTables(path, result.Note)); break;
                    case ".emsconfiguration": result.Templates.Add(ImportTemplate(path, result)); break;
                    case ".hardwaresetup": result.Setups.AddRange(ImportHardwareSetups(path, result)); break;
                    case ".transducer":
                    case ".attenuation": result.CorrectionTables.Add(ImportCorrection(path)); break;
                    case ".frequencylist": result.FrequencyLists.Add(ImportFrequencyList(path)); break;
                    case ".devicelist": deviceListPath = path; break;
                    default: continue; // .LimitLine and similar files are EMI-side / out of P0 scope
                }
            }
            catch (Exception ex)
            {
                result.Note($"FAILED {Path.GetFileName(path)}: {ex.Message}");
            }
        }

        DedupeByName(result.CalTables, c => c.Name, result, "cal tables");
        DedupeByName(result.Templates, t => t.Name, result, "templates");
        DedupeByName(result.Setups, s => s.Name, result, "setups");
        DedupeByName(result.CorrectionTables, c => c.Name, result, "corrections");
        DedupeByName(result.FrequencyLists, f => f.Name, result, "frequency lists");

        if (deviceListPath is not null) WirePathCorrections(deviceListPath, result);
        if (deviceListPath is not null) WireSwitchRoutes(deviceListPath, result);
        BindTemplateCalTables(result);

        result.Note($"Imported {result.TotalImported} object(s): " +
                    $"{result.CalTables.Count} cal, {result.Templates.Count} template, " +
                    $"{result.Setups.Count} setup, {result.CorrectionTables.Count} correction, " +
                    $"{result.FrequencyLists.Count} frequency list.");
        return result;
    }

    /// <summary>
    /// Binds the segments of each template that remains to the reference cal table that its EMC32 file
    /// names (RCTable), if that table was imported: the V table by name, the H table as "name (H)".
    /// This is an aid for the review by a person, never a substitute for it. The template
    /// stays review-required. Cal copies with the same name were collapsed, and the newest had priority.
    /// Every binding (or miss) is written to the import log for a check.
    /// </summary>
    private static void BindTemplateCalTables(ImportResult result)
    {
        var cals = new HashSet<string>(result.CalTables.Select(c => c.Name), StringComparer.OrdinalIgnoreCase);
        var surviving = new HashSet<TestTemplate>(result.Templates);

        foreach (var (template, calName) in result.TemplateCalRefs)
        {
            if (!surviving.Contains(template)) continue; // an older copy that the dedupe removed
            if (!cals.Contains(calName))
            {
                result.Note($"{template.Name}: names reference cal '{calName}', which was not imported — bind a cal table by hand");
                continue;
            }

            var h = $"{calName} (H)";
            foreach (var segment in template.Segments)
            {
                segment.CalTableName = calName;
                if (cals.Contains(h)) segment.CalTableNameH = h;
            }
            result.Note($"{template.Name}: cal table bound from the EMC32 template → '{calName}'" +
                        (cals.Contains(h) ? $" (+ '{h}')" : "") + " — VERIFY during review (same-named copies collapse newest-wins)");
        }
    }

    /// <summary>Copies with the same name collapse to the newest (the files were sorted oldest-first).</summary>
    private static void DedupeByName<T>(List<T> list, Func<T, string> name, ImportResult result, string kind)
    {
        var index = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var kept = new List<T>();
        var superseded = 0;
        foreach (var item in list)
        {
            if (index.TryGetValue(name(item), out var at)) { kept[at] = item; superseded++; }
            else { index[name(item)] = kept.Count; kept.Add(item); }
        }
        if (superseded > 0)
            result.Note($"{kind}: {superseded} older same-named cop(ies) superseded by the newest file");
        list.Clear();
        list.AddRange(kept);
    }

    /// <summary>
    /// Resolves the AmpFwdPath of each imported setup from the Device List (decoded
    /// 2026-07-09). The amplifier entry contains the coupler nominal as a scalar
    /// ("Attenuation=60"). The signal-path entry names the correction table
    /// (SwitchPath second token). Only tables that were really imported are wired:
    /// a name without a table would cause a hard failure of validation later.
    /// </summary>
    private static void WirePathCorrections(string deviceListPath, ImportResult result)
    {
        Emc32File dl;
        try { dl = Emc32File.Load(deviceListPath); }
        catch (Exception ex) { result.Note($"Device List unreadable ({ex.Message}) — path corrections not wired"); return; }

        var correctionNames = result.CorrectionTables.Select(c => c.Name)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var (setup, fwdPath, amp) in result.PathWiring)
        {
            // scalar: the coupler attenuation of the amplifier device
            var ampSection = dl.Section(amp);
            if (ampSection?.GetEng("Attenuation") is { } scalarDb && scalarDb != 0)
                setup.ForwardCorrectionDb = scalarDb;

            // table: the SwitchPath of the signal-path device names it. The values are TAB-separated
            // AND contain U+007F (DEL) as an internal sub-field terminator (found in the
            // live dump 2026-07-09). Split on both and take the last token that matches an
            // imported correction table.
            var pathSection = dl.Section(fwdPath);
            var switchPath = pathSection?.Get("SignalPath SwitchPath") ?? "";
            var match = switchPath
                .Split(new[] { '\t', '\x7F' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(t => t.Trim())
                .LastOrDefault(t => t.Length > 0 && correctionNames.Contains(t));
            if (match is not null)
                setup.ForwardCorrectionName = result.CorrectionTables
                    .First(c => c.Name.Equals(match, StringComparison.OrdinalIgnoreCase)).Name;

            var coupler = ampSection?.Get("CouplerCorr");
            result.Note($"{setup.Name}: forward path '{fwdPath}' wired — scalar {setup.ForwardCorrectionDb:F1} dB" +
                        (setup.ForwardCorrectionName.Length > 0 ? $", table '{setup.ForwardCorrectionName}'" : ", no table resolved") +
                        (string.IsNullOrEmpty(coupler) ? "" : $" (amp also names CouplerCorr '{coupler}' — review whether to merge)"));
        }
    }

    /// <summary>
    /// Switch-unit routing from the Device List (decoded on the bench 2026-09-21). The Device List
    /// contains two things. The own section of a switch unit defines its named paths in relay vocabulary
    /// ("PathName17=SML-150W1000M3", "PathCmd17=K1_NC K2_NO"). And every signal-path device that a
    /// hardware setup names ("SMLnew-150W1000M3") tells which of those paths is necessary for it
    /// ("SignalPath SwitchPath=TS-RSP⇥SMLnew-150W1000M3"). With the two together, an imported setup
    /// knows its route when it arrives. The alternative is a rack that stays where the last run of EMC32 ended.
    ///
    /// The Device List does NOT tell how a relay name becomes bytes on the wire: that is the
    /// device pack of the switch unit, which is applied to the imported profile afterwards. Until the pack
    /// is applied, the plan refuses the route ("not a switch unit with a relay map") and does not guess.
    /// </summary>
    private static void WireSwitchRoutes(string deviceListPath, ImportResult result)
    {
        Emc32File dl;
        try { dl = Emc32File.Load(deviceListPath); }
        catch (Exception ex) { result.Note($"Device List unreadable ({ex.Message}) — switch routes not wired"); return; }

        // ── switch units: any section that enumerates PathName/PathCmd pairs ──
        var units = new Dictionary<string, DeviceProfile>(StringComparer.OrdinalIgnoreCase);
        foreach (var section in dl.Sections.Where(s => s.GetInt("NumberOfPaths") is > 0))
        {
            var map = new SwitchUnitMap();
            for (var i = 1; i <= section.GetInt("NumberOfPaths"); i++)
            {
                var name = Clean(section.Get($"PathName{i}"));
                var cmd = Clean(section.Get($"PathCmd{i}"));
                if (name.Length == 0 || cmd.Length == 0) continue;
                try
                {
                    map.Paths.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    map.Paths.Add(SwitchPath.Parse(name, cmd));
                }
                catch (FormatException ex) { result.Note($"{section.Name}: path '{name}' skipped — {ex.Message}"); }
            }
            if (map.Paths.Count == 0) continue;

            // the [Device N] entry with the same name contains the bus address
            var entry = dl.Sections.FirstOrDefault(s =>
                s.Name.StartsWith("Device ", StringComparison.OrdinalIgnoreCase) &&
                Clean(s.Get("Name")).Equals(section.Name, StringComparison.OrdinalIgnoreCase));
            var iface = Clean(entry?.Get("Interface"));
            var address = entry?.GetInt("Address");
            // the importer obeys the Physical/Virtual state of EMC32 itself: its device lists contain placeholder
            // switch units that are marked Virtual. If the importer imported those as real hardware, every
            // plan would warn about a panel that is not on the bench
            var physical = Clean(entry?.Get("Status")).Equals("Physical", StringComparison.OrdinalIgnoreCase)
                           && iface.StartsWith("GPIB", StringComparison.OrdinalIgnoreCase) && address is > 0;
            var unit = new DeviceProfile
            {
                // deterministic, so a re-import points setups at the same profile
                Id = "emc32-switch-" + CaffeinatedDataLayout.SafeFile(section.Name).ToLowerInvariant(),
                Name = section.Name,
                Class = DeviceClass.SwitchUnit,
                Model = Clean(entry?.Get("DeviceType")),
                Mode = physical ? DeviceMode.Physical : DeviceMode.Virtual,
                // ?termchar=lf: the IEC-TTL interface of the TS-RSP answers without EOI
                TransportUri = physical ? $"visa://{iface}::{address}::INSTR?termchar=lf" : "virtual://switch",
                SwitchMap = map
            };
            units[section.Name] = unit;
            result.Devices.Add(unit);
            result.Note($"{unit.Name}: switch unit imported with {map.Paths.Count} named path(s) at {unit.TransportUri} — " +
                        "APPLY ITS DEVICE PACK in Device List (the relay-to-bit map and wire format are not in EMC32's files)");
        }
        if (units.Count == 0) return;

        // ── setups: signal-path device → the switch path it needs ──
        foreach (var (setup, signalPaths) in result.RouteWiring)
        {
            if (!result.Setups.Contains(setup)) continue; // an older copy that the dedupe removed
            DeviceProfile? chosen = null;
            var route = new List<string>();
            foreach (var signalPath in signalPaths)
            {
                var tokens = (dl.Section(signalPath)?.Get("SignalPath SwitchPath") ?? "")
                    .Split(new[] { '\t', '\x7F' }, StringSplitOptions.RemoveEmptyEntries)
                    .Select(t => t.Trim()).Where(t => t.Length > 0).ToList();
                if (tokens.Count < 2 || !units.TryGetValue(tokens[0], out var unit)) continue;

                if (chosen is not null && chosen != unit)
                {
                    result.Note($"{setup.Name}: signal path '{signalPath}' uses a second switch unit ('{unit.Name}') — not wired, route it by hand");
                    continue;
                }
                var defined = unit.SwitchMap!.Paths.FirstOrDefault(p => p.Name.Equals(tokens[1], StringComparison.OrdinalIgnoreCase));
                if (defined is null)
                {
                    result.Note($"{setup.Name}: signal path '{signalPath}' names switch path '{tokens[1]}', which '{unit.Name}' does not define — not wired");
                    continue;
                }
                chosen = unit;
                if (!route.Contains(defined.Name, StringComparer.OrdinalIgnoreCase)) route.Add(defined.Name);
            }

            if (chosen is null || route.Count == 0) continue;
            setup.SwitchUnitProfileId = chosen.Id;
            setup.SwitchPaths = route;
            result.Note($"{setup.Name}: routed through '{chosen.Name}' → {string.Join(" + ", route)} " +
                        $"({string.Join(", ", route.Select(n => string.Join(' ', chosen.SwitchMap!.Paths.First(p => p.Name == n).States.Select(kv => $"{kv.Key}_{kv.Value}"))))})");
        }

        static string Clean(string? s) => (s ?? "").Trim('\t', ' ', '\x7F');
    }

    // ── .ReferenceCalib → CalTable(s) ─────────────────────────────────────
    // Per polarization: Generator Level (dBm) | Transducer Level (W) | Immunity Level (V/m).
    // The file decides WHICH polarization comes first, not a convention: the
    // [TableHeader] Name row says "Generator Level/H" or "…/V". The files of a live lab are
    // almost all H-FIRST (1666 of 1759), a few are V-first, and conducted cals contain a single
    // unlabelled triple. An assumed order silently swapped V and H (found 2026-09-21,
    // before it got to a bench). Thus the columns are resolved from the header, and a file with a
    // header that cannot be read is handled as unlabelled and is not guessed.
    // The vertical (or unlabelled) triple becomes table "name"; the horizontal triple becomes "name (H)".
    /// <summary>
    /// The name of an imported object: the name of its file without the extension. EMC32 leaves files
    /// with only the name ".ReferenceCalib", and those have no name. Every band with NO selected cal
    /// table would then silently run on a cal table with the name "". Such a file gets its name from
    /// its folder and its kind as an alternative.
    /// </summary>
    public static string NameOf(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path).Trim();
        if (name.Length > 0) return name;
        var kind = Path.GetExtension(path).TrimStart('.');
        var folder = Path.GetFileName(Path.GetDirectoryName(Path.GetFullPath(path)) ?? "");
        return $"{folder} ({kind}, unnamed file)".Trim();
    }

    public static List<CalTable> ImportCalTables(string path, Action<string>? note = null)
    {
        var file = Emc32File.Load(path);
        var values = file.Section("TableValues");
        var name = NameOf(path);
        if (Path.GetFileNameWithoutExtension(path).Trim().Length == 0)
            note?.Invoke($"{Path.GetFileName(path)}: the file has no name of its own — imported as '{name}'");

        // the Unit row of the header, read the same as every other EMC32 table (R-12): the frequency, the generator
        // level and the transducer (forward power) columns each give their unit. A unit that Caffeinated EMC cannot
        // read is refused, never guessed
        var units = (file.Section("TableHeader")?.GetColumns("Unit") ?? Array.Empty<string>()).Select(u => u.Trim()).ToList();
        if (units.Count > 0 && units[0].Length == 0) units.RemoveAt(0);
        string UnitAt(int i, string fallback) => i >= 0 && i < units.Count && units[i].Length > 0 ? units[i] : fallback;
        double? FrequencyScale(string u) => u.ToLowerInvariant() switch { "hz" => 1, "khz" => 1e3, "mhz" => 1e6, "ghz" => 1e9, _ => null };
        Func<double, double>? ToWatts(string u) => u.ToLowerInvariant() switch
        {
            "w" => w => w, "mw" => w => w / 1e3, "dbm" => Rf.DbmToW, "dbw" => dbw => Math.Pow(10, dbw / 10), _ => null
        };
        Func<double, double>? ToDbm(string u) => u.ToLowerInvariant() switch
        {
            "dbm" => d => d, "dbw" => d => d + 30, "w" => Rf.WToDbm, "mw" => mw => Rf.WToDbm(mw / 1e3), _ => null
        };

        CalTable NewTable(string n) => new()
        {
            Name = n,
            TargetDescription = "imported from EMC32",
            // SetupHash is unknown at import — the validator will warn until the user binds again (§8.3, correct)
            SetupHash = "",
            // honest age: the timestamp of the file, so the cal-age validator reports the
            // true (possibly alarming) age and not year-zero
            PerformedAt = File.GetLastWriteTimeUtc(path),
        };

        var columns = ResolveCalColumns(file.Section("TableHeader"));
        var tables = new List<CalTable>();

        foreach (var (pol, gen, fwd, imm) in columns)
        {
            var table = NewTable(pol == 'H' ? $"{name} (H)" : name);
            var levels = new List<double>();

            var fScale = FrequencyScale(UnitAt(0, "MHz"));
            var genToDbm = ToDbm(UnitAt(gen, "dBm"));
            var fwdToW = ToWatts(UnitAt(fwd, "W"));
            if (fScale is null || genToDbm is null || fwdToW is null)
            {
                note?.Invoke($"{table.Name}: the header's units ({UnitAt(0, "MHz")}, {UnitAt(gen, "dBm")}, {UnitAt(fwd, "W")}) are not ones " +
                             "Caffeinated EMC reads — the table was NOT imported rather than read with a guessed unit");
                continue;
            }

            var skipped = 0;
            var rows = 0;
            if (values is not null)
                foreach (var row in values.Rows)
                {
                    rows++;
                    // "---" cells (not measured; files from before 2011 in the live lab dump) and short rows are skipped, and are counted
                    if (row.Length <= Math.Max(gen, fwd)) { skipped++; continue; }
                    var freq = Emc32File.TryParseEng(row[0]);
                    var genLevel = Emc32File.TryParseEng(row[gen]);
                    var fwdLevel = Emc32File.TryParseEng(row[fwd]);
                    if (freq is null || genLevel is null || fwdLevel is null) { skipped++; continue; }

                    // the field that the power of this row really made (the per-position files of a uniform-field
                    // calibration record 5–18 V/m row by row; a combined table records its constant target)
                    double? achieved = imm < row.Length && Emc32File.TryParseEng(row[imm]) is { } lvl && lvl > 0 ? lvl : null;
                    table.Points.Add(new CalPoint(freq.Value * fScale.Value, genToDbm(genLevel.Value), fwdToW(fwdLevel.Value),
                                                  HeadroomDb: 0, AchievedLevel: achieved)); // EMC32 stores no headroom
                    if (achieved is { } level) levels.Add(level);
                }
            if (skipped > 0 && table.Points.Count > 0) // an empty table gets its own line below
                note?.Invoke($"{table.Name}: {skipped} of {rows} row(s) skipped (a '---' or missing cell: not measured) — {table.Points.Count} imported");

            // the level at which the cal was done: recorded only if every point agrees —
            // a table that was calibrated at mixed levels cannot be scaled as one table, so the level stays unknown
            if (levels.Count == table.Points.Count && levels.Count > 0 &&
                levels.Max() - levels.Min() <= 1e-9 * Math.Max(1.0, Math.Abs(levels[0])) && levels[0] > 0)
            {
                table.CalLevel = levels[0];
                table.TargetDescription = $"{levels[0]:G6} (imported from EMC32)";
            }

            // EMC32 writes a COMPUTED forward-power column if its power meter was not in the
            // loop (level + one fixed gain figure). Flag it: the plan and the runner must not
            // use an assumption as a measurement.
            table.ForwardPowerIsNominal = table.LooksNominal();

            // a table with no usable row is not a table: the importer refuses it and says so (R-12). An H triple
            // with no data is only a V-only file. Because it is refused, an empty copy does not supersede an older
            // measured copy of the same name now: the older copy imports, with its own (older) date as its cal age
            if (table.Points.Count > 0) tables.Add(table);
            else if (pol != 'H')
                note?.Invoke($"{table.Name}: no usable row ({(rows == 0 ? "the table has no rows" : $"all {rows} row(s) unmeasured")}) — NOT imported " +
                             "(an empty cal table would plan nothing; an older measured copy of this name, if there is one, is used instead)");
        }

        return tables.OrderBy(t => t.Name.EndsWith(" (H)", StringComparison.Ordinal)).ToList();
    }

    /// <summary>
    /// Maps the [TableHeader] Name row to the (polarization, generator, forward, immunity) column
    /// indices of a [TableValues] row. Row cells are 0-based with the frequency at 0. The header
    /// row has an empty cell at the start, which is removed to align the two rows.
    /// </summary>
    private static List<(char Pol, int Gen, int Fwd, int Imm)> ResolveCalColumns(Emc32Section? header)
    {
        var names = (header?.GetColumns("Name") ?? Array.Empty<string>()).Select(n => n.Trim()).ToList();
        if (names.Count > 0 && names[0].Length == 0) names.RemoveAt(0);

        var found = new List<(char, int, int, int)>();
        foreach (var pol in new[] { 'V', 'H', ' ' })
        {
            int Col(string what) => names.FindIndex(n =>
                n.StartsWith(what, StringComparison.OrdinalIgnoreCase) && PolarizationOf(n) == pol);

            var gen = Col("Generator Level");
            var fwd = Col("Transducer Level");
            if (gen < 0 || fwd < 0) continue;
            var imm = Col("Immunity Level");
            found.Add((pol, gen, fwd, imm < 0 ? int.MaxValue : imm));
        }

        // no readable header (11 such files in the live dump, all with a single triple): use the
        // documented unlabelled layout, never a guessed polarization pair
        if (found.Count == 0) found.Add((' ', 1, 2, 3));
        return found;
    }

    /// <summary>'H' / 'V' from a "… / H" or "…/V" column name; ' ' if the column is unlabelled.</summary>
    private static char PolarizationOf(string columnName)
    {
        var slash = columnName.LastIndexOf('/');
        if (slash < 0) return ' ';
        var tail = columnName[(slash + 1)..].Trim();
        return tail.Equals("H", StringComparison.OrdinalIgnoreCase) ? 'H'
             : tail.Equals("V", StringComparison.OrdinalIgnoreCase) ? 'V'
             : ' ';
    }

    // ── .Transducer / .Attenuation → CorrectionTable ─────────────────────
    public static CorrectionTable ImportCorrection(string path)
    {
        var file = Emc32File.Load(path);
        var header = file.Section("TableHeader");
        var values = file.Section("TableValues");
        var table = new CorrectionTable { Name = NameOf(path) };

        var unitCols = header?.GetColumns("Unit") ?? Array.Empty<string>();
        var freqIsMhz = unitCols.Length > 0 && unitCols.Any(u => u.Trim().Equals("MHz", StringComparison.OrdinalIgnoreCase));
        var scale = freqIsMhz ? 1e6 : 1.0;

        if (values is null) return table;
        foreach (var row in values.Rows)
        {
            if (row.Length < 2) continue;
            var freq = Emc32File.TryParseEng(row[0]);
            var db = Emc32File.TryParseEng(row[1]);
            if (freq is null || db is null) continue; // "---" = not measured, skip
            table.Points.Add(new CorrectionPoint(freq.Value * scale, db.Value));
        }
        return table;
    }

    // ── .EMSConfiguration → TestTemplate ─────────────────────────────────
    public static TestTemplate ImportTemplate(string path, ImportResult result)
    {
        var file = Emc32File.Load(path);
        var sub = file.SectionStarting("Subrange1") ?? file.SectionStarting("Subrange");
        var imm = file.Section("Immunity");

        var template = new TestTemplate
        {
            Name = NameOf(path),
            Standard = "IEC 61000-4-3",
            LeveledKind = LeveledKind.FieldStrength,
            ReviewRequired = true,   // §7.4: imported templates cannot run until a human clears them
        };

        if (sub is not null)
        {
            if (sub.GetEng("ImmunityLevel") is { } lvl) template.TargetValue = lvl;
            if (sub.GetEng("DwellTime") is { } dwell) template.DwellSeconds = dwell;

            var depth = sub.GetEng("Generator ModAmDepth");
            var rate = sub.GetEng("Generator ModFreq");
            var modType = sub.GetInt("Generator ModType") ?? 0; // 1 = AM (observed)
            template.Modulation = new Modulation
            {
                Enabled = modType != 0,
                Kind = "AM",
                DepthPercent = depth ?? 80,
                RateHz = rate ?? 1000
            };
        }
        else
        {
            result.Note($"{template.Name}: no Subrange section found; used template defaults");
        }

        var hwRef = imm?.Get("HWSetup");
        var subCount = imm?.GetInt("SubrangesNo") ?? 1;
        for (var i = 1; i <= subCount; i++)
        {
            var s = file.SectionStarting($"Subrange{i}") ?? file.SectionStarting("Subrange");
            var start = s?.GetEng("StartFrq") ?? file.Section("FileInfo")?.GetEng("Start") ?? 80e6;
            var stop = s?.GetEng("StopFrq") ?? file.Section("FileInfo")?.GetEng("Stop") ?? 1e9;
            var step = s?.GetEng("StepSize") ?? 1.0;
            // EMC32 sets the level PER SUBRANGE (a live template that the lab uses frequently runs 3 / 3 / 1 V/m);
            // a band with a level that is different from the level of the template keeps its own level
            var level = s?.GetEng("ImmunityLevel");
            template.Segments.Add(new BandSegment
            {
                Name = $"{start / 1e6:F0}-{stop / 1e6:F0} MHz",
                StartHz = start,
                StopHz = stop,
                StepPercent = step,
                HardwareSetupId = hwRef ?? "",   // a reference by EMC32 path; the user binds it again to a Caffeinated EMC setup
                CalTableName = "",
                TargetValue = level is { } l && Math.Abs(l - template.TargetValue) > 1e-9 ? l : null
            });
        }

        var levels = template.Segments.Select(s => s.TargetValue ?? template.TargetValue).ToList();
        if (levels.Distinct().Count() > 1)
            result.Note($"{template.Name}: test level differs per band ({string.Join(" / ", levels.Select(v => v.ToString("G4")))}) — kept per segment");

        // the reference cal table that the template names ("folder\table"). It is bound after the full
        // folder is read (ImportFolder), when it is known if that table was imported
        var rcTable = imm?.Get("RCTable")?.Trim();
        if (!string.IsNullOrEmpty(rcTable))
            result.TemplateCalRefs.Add((template, rcTable.Split('\\', '/')[^1].Trim()));

        if (!string.IsNullOrEmpty(hwRef))
            result.Note($"{template.Name}: references EMC32 hardware setup '{hwRef}' — bind it to a Caffeinated EMC setup and cal table before running");
        return template;
    }

    // ── .HardwareSetup → HardwareSetup(s) ─────────────────────────────────
    // An EMC32 setup contains one chain PER SUBRANGE (the live "IEC 61000-4-3 80M-3GHz"
    // has two: the 150 W amp below 1 GHz, the 30 W amp above). Each chain becomes its own Caffeinated EMC
    // setup, and band segments bind to exactly that.
    public static List<HardwareSetup> ImportHardwareSetups(string path, ImportResult result)
    {
        var file = Emc32File.Load(path);
        var baseName = NameOf(path);
        var count = file.Section("Config Global")?.GetInt("SubrangeCount") ?? 1;
        var setups = new List<HardwareSetup>();

        for (var i = 1; i <= Math.Max(1, count); i++)
        {
            var sub = file.Section($"Subrange {i}") ?? file.SectionStarting($"Subrange{i}")
                      ?? (i == 1 ? file.SectionStarting("Subrange") : null);
            if (sub is null) continue;

            var start = sub.GetEng("StartFrequency");
            var stop = sub.GetEng("StopFrequency");
            var setup = new HardwareSetup
            {
                Name = count > 1 && start is not null && stop is not null
                    ? $"{baseName} [{start / 1e6:F0}-{stop / 1e6:F0} MHz]"
                    : baseName
            };

            void AddRole(PathRole role, string? name)
            {
                if (!string.IsNullOrWhiteSpace(name))
                    setup.Elements.Add(new PathElement { Name = name!, Role = role });
            }

            AddRole(PathRole.Source, sub.Get("Generator"));
            AddRole(PathRole.Amplifier, sub.Get("Amplifier"));
            AddRole(PathRole.Antenna, sub.Get("Transducer"));

            // the wiring of the forward-path correction is completed from the Device List, if one imports
            var fwdPath = sub.Get("AmpFwdPath");
            var amp = sub.Get("Amplifier");
            if (!string.IsNullOrWhiteSpace(fwdPath) && !string.IsNullOrWhiteSpace(amp))
                result.PathWiring.Add((setup, fwdPath!, amp!));

            // the four signal-path devices of a subrange, in the order in which EMC32 switches them
            // (captured on the bench 2026-09-21: source → amplifier, forward and reverse meter
            // paths, then amplifier → transducer). They are resolved from the Device List afterwards.
            result.RouteWiring.Add((setup, new[] { "GenAmpPath", "AmpFwdPath", "AmpRevPath", "AmpTrdPath" }
                .Select(key => sub.Get(key)).Where(v => !string.IsNullOrWhiteSpace(v) && v != "<none>")
                .Select(v => v!.Trim()).ToList()));

            result.Note($"{setup.Name}: roles Generator='{sub.Get("Generator")}', Amplifier='{amp}', " +
                        $"Sensor='{sub.Get("Sensor")}', FwdMtr='{sub.Get("FwdPwrMtr")}', FwdPath='{fwdPath}' — " +
                        "bind roles to Caffeinated EMC device profiles in the Setups editor.");
            setups.Add(setup);
        }

        if (setups.Count == 0)
            result.Note($"{baseName}: no Subrange section; nothing imported");
        return setups;
    }

    // ── .FrequencyList → FrequencyList ────────────────────────────────────
    public static FrequencyList ImportFrequencyList(string path)
    {
        var file = Emc32File.Load(path);
        var list = new FrequencyList { Name = NameOf(path) };
        var values = file.Section("TableValues");
        if (values is null) return list;

        // the frequency unit comes from the header if it is there; EMC32 lists are usually in MHz
        var unitCols = file.Section("TableHeader")?.GetColumns("Unit") ?? Array.Empty<string>();
        var scale = unitCols.Any(u => u.Trim().Equals("Hz", StringComparison.OrdinalIgnoreCase)) ? 1.0 : 1e6;

        foreach (var row in values.Rows)
        {
            if (row.Length < 1) continue;
            if (Emc32File.TryParseEng(row[0]) is { } f) list.PointsHz.Add(f * scale);
        }
        return list;
    }
}
