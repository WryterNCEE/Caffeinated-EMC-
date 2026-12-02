using Caffeinated.Core;
using Caffeinated.Drivers;

namespace Caffeinated.Engine;

public sealed record PlannedPoint(
    double FrequencyHz,
    double GeneratorLevelDbm,
    double ExpectedForwardW,
    double PeakForwardW,
    string Segment,
    string Position)
{
    /// <summary>The hardware setup on which this point runs. The runner changes corrections,
    /// meter channels and watchdog limits when it changes (§8.1 band-segment swaps).</summary>
    public string SetupId { get; init; } = "";

    /// <summary>The intended level of this point, in the unit of the template (V/m for
    /// radiated): the level of the band itself if it has one. The screen compares a
    /// field-probe witness with this value.</summary>
    public double TargetValue { get; init; }

    /// <summary>True if <see cref="ExpectedForwardW"/> comes from a computed (nominal)
    /// cal column and not from a measurement. See <see cref="CalTable.ForwardPowerIsNominal"/>.</summary>
    public bool ExpectedIsNominal { get; init; }

    /// <summary>The test signal for the band of this point: that of the template, or that of the band
    /// itself. The runner arms it (off) before the CW check of the point and sets it to on for the
    /// dwell; <see cref="PeakForwardW"/> already includes its peak factor.</summary>
    public Modulation Modulation { get; init; } = new();

    /// <summary>
    /// The forward power (W, CW) to which the runner levels the generator before the dwell: the
    /// recorded forward power of the cal table, scaled to the level of this band (substitution,
    /// roadmap S-1). Null = the run replays the recorded generator level: the template selected
    /// that, or the forward power of the cal was computed and not measured.
    /// </summary>
    public double? LevelToForwardW { get; init; }
}

// Info is last so that the older two keep their values: something that a person should read and that is not a concern
public enum IssueSeverity { Warning, Error, Info }

public sealed record PlanIssue(IssueSeverity Severity, string Message);

/// <summary>
/// The fully resolved sweep: every setpoint, prompt boundary, and expected value is known
/// before RF ever comes on (design-plan §8.3). The run loop only executes it.
/// </summary>
public sealed class SweepPlan
{
    public TestTemplate Template { get; init; } = new();

    /// <summary>The data from which the plan was built, as used. It is kept with the session record (<see cref="SessionSnapshot"/>).</summary>
    public SessionSnapshot Snapshot { get; init; } = new();

    /// <summary>Antenna, distance and polarisation for each position and band, for the record (R-9).</summary>
    public List<PositionSetup> PositionSetups { get; init; } = new();

    public List<PlannedPoint> Points { get; init; } = new();
    public List<PlanIssue> Issues { get; init; } = new();
    public bool IsRunnable => Issues.All(i => i.Severity != IssueSeverity.Error);
}

public static class SweepPlanBuilder
{
    /// <summary>Cal tables older than this cause a warning (policy default; later, a template can override it).</summary>
    public const int CalAgeWarningDays = 366;

    /// <summary>A gain reference older than this gets a flag: gain changes with the knob and the warm-up of the amplifier.</summary>
    public const int GainReferenceAgeWarningDays = 30;

    /// <summary>The words of the S-3 refusal, so that the linearity check can run a plan that is refused only because its own record is missing.</summary>
    public const string LinearityGapMarker = "it is necessary to show amplifier linearity (IEC 61000-4-3 6.3.1, Annex D)";

    /// <summary>Validates a template against the bench and plans every point. Its messages go into the session record, so they are written in the invariant culture.</summary>
    public static SweepPlan Build(
        TestTemplate template,
        IReadOnlyDictionary<string, HardwareSetup> setups,
        IReadOnlyDictionary<string, CalTable> calTables,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        IReadOnlyDictionary<string, CorrectionTable>? corrections = null,
        IReadOnlyCollection<GainReference>? gainReferences = null,
        IReadOnlyDictionary<string, UncertaintyBudget>? budgets = null,
        IReadOnlyCollection<LinearityRecord>? linearity = null,
        IReadOnlyCollection<PreCheckRecord>? preChecks = null) =>
        Invariant.Run(() => BuildHere(template, setups, calTables, profiles, corrections, gainReferences, budgets, linearity, preChecks));

    private static SweepPlan BuildHere(
        TestTemplate template,
        IReadOnlyDictionary<string, HardwareSetup> setups,
        IReadOnlyDictionary<string, CalTable> calTables,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        IReadOnlyDictionary<string, CorrectionTable>? corrections,
        IReadOnlyCollection<GainReference>? gainReferences,
        IReadOnlyDictionary<string, UncertaintyBudget>? budgets,
        IReadOnlyCollection<LinearityRecord>? linearity,
        IReadOnlyCollection<PreCheckRecord>? preChecks)
    {
        var plan = new SweepPlan { Template = template, Snapshot = { Template = template } };
        void Error(string m) => plan.Issues.Add(new PlanIssue(IssueSeverity.Error, m));
        void Warn(string m) => plan.Issues.Add(new PlanIssue(IssueSeverity.Warning, m));
        void Info(string m) => plan.Issues.Add(new PlanIssue(IssueSeverity.Info, m));
        // everything that is resolved below goes into the snapshot that the session folder keeps
        static void Use<T>(List<T> list, T? item) where T : class { if (item is not null && !list.Contains(item)) list.Add(item); }

        if (template.ReviewRequired)
            Error($"Template '{template.Name}' has the review-required flag (imported, and a person did not clear it)");
        if (template.Segments.Count == 0)
            Error($"Template '{template.Name}' has no band segments");
        if (!double.IsFinite(template.DwellSeconds) || template.DwellSeconds <= 0)
            Error($"Template '{template.Name}': dwell {template.DwellSeconds} s is not a positive number of seconds");
        if (template.Positions.Count == 0 || template.Positions.All(string.IsNullOrWhiteSpace))
            Error($"Template '{template.Name}' has no positions — the run would test nothing");
        foreach (var repeated in template.Positions.GroupBy(p => p.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            Warn($"Template '{template.Name}': position '{repeated.Key}' is in the list {repeated.Count()} times — " +
                 "the full sweep repeats for each one");
        // A band is known by its name: each band check below is made one time for each name, the runner
        // takes a change of name as the band boundary (RF off, the route, the prompt), and the
        // pre-test check selects one frequency for each name. If two bands had the same name, the
        // second band would use the checks of the first. The plan would never examine its amplifier
        // band, the coverage of its correction tables, its modulation, its saturation and linearity
        // findings. Refused, not guessed.
        foreach (var shared in template.Segments.GroupBy(s => s.Name.Trim(), StringComparer.OrdinalIgnoreCase).Where(g => g.Count() > 1))
            Error($"Template '{template.Name}': {shared.Count()} bands have " +
                  (shared.Key.Length > 0 ? $"the name '{shared.Key}'" : "no name") +
                  " — each band must have a different name (Test Templates → Bands). The checks before RF and the band change during the run use the name.");

        // ── the rules of the basic standard itself, if the template names one: a run with the label
        // IEC 61000-4-3 or ISO 11452 that breaks its dwell or step rule is not that test. A product
        // standard sets its own rules (spot lists, sweep rates, 4 % steps at twice the level), and the
        // plan holds it only to what can run. A lab that runs a documented deviation names its
        // procedure in Standard, and the report prints it. ──
        var family = StandardRules.FamilyOf(template.Standard);
        // a product standard on the scope (IEC 60601-1-2, CISPR 35, IEC 61326, …) runs the IEC 61000-4-3 method:
        // its dwell floor and step rule also apply to it, unless the product standard names its own alternative
        var method = StandardRules.MethodFamilyOf(template.Standard);
        var productStandard = StandardRules.IsProductStandard(template.Standard);
        var inherited = productStandard ? " (its method, that the product standard refers to)" : "";
        if (StandardRules.MinDwellSeconds(method) is { } minDwell && template.DwellSeconds > 0 && template.DwellSeconds < minDwell)
            Error($"Template '{template.Name}': dwell {template.DwellSeconds:G3} s is shorter than the {minDwell:G2} s that " +
                  $"{StandardRules.DwellClause(method)}{inherited} specifies. Increase the dwell. For a documented deviation, put the name of the lab " +
                  "procedure in Standard and not the name of the standard.");
        foreach (var segment in template.Segments)
        {
            IReadOnlyList<double> grid;
            try { grid = segment.Frequencies().PointsHz; }
            catch (ArgumentException) { continue; } // reported with the segment below
            var oversized = StandardRules.OversizedSteps(method, segment.Stepping, grid);
            if (oversized.Count > 0)
            {
                var text = $"Segment '{segment.Name}': {oversized.Count} step{(oversized.Count == 1 ? " is" : "s are")} larger than " +
                           $"{StandardRules.StepClause(method)}{inherited} permits — the first is {oversized[0].FromHz / 1e6:F3} → {oversized[0].ToHz / 1e6:F3} MHz, " +
                           $"where the maximum is {oversized[0].AllowedHz / 1e6:G4} MHz.";
                if (StandardRules.IsCispr35(template.Standard))
                    Warn(text + " CISPR 35 4.2.2.1 permits a maximum of 4 % only at two times the Table 1 level. The record shows that the run used this step. " +
                                "Compare the level of the band with the table.");
                else Error(text + " Use a smaller step.");
            }
            // the test signal itself (IEC 61000-4-3 Table 2): 80 % ± 10 % AM at 1 kHz ± 0,1 kHz, or it is not that test
            foreach (var problem in StandardRules.AmProblems(method, template.ModulationFor(segment)))
                Error($"Segment '{segment.Name}': {problem}{inherited}. Set the signal that the standard specifies, or put the name of the lab procedure in Standard.");
        }
        if (family == StandardFamily.Iec61000_4_3 && template.Positions.Count > 0)
        {
            var horizontal = template.Positions.Count(IsHorizontal);
            if (horizontal == 0 || horizontal == template.Positions.Count)
                Warn($"Template '{template.Name}': every position is {(horizontal == 0 ? "vertical" : "horizontal")} — IEC 61000-4-3 8.3 " +
                     "tests each side with the antenna vertical and with the antenna horizontal. Add the other polarisation (a position that ends with " +
                     $"'/ {(horizontal == 0 ? "H" : "V")}'), or run it as a second template and keep the two records.");
        }

        // the patterns of an EUT monitor are regular expressions that someone typed: without this check,
        // the run would find a pattern that is not valid at the first line that the EUT sends, with RF on
        foreach (var channel in template.MonitorChannels)
            foreach (var (pattern, which) in new[] { (channel.ExpectPattern, "expected-reply"), (channel.ErrorPattern, "fault") })
                if (MonitorPatterns.Problem(pattern) is { } problem)
                    Error($"Template '{template.Name}': EUT monitor '{channel.Name}' — its {which} pattern '{pattern}' is not a valid " +
                          $"regular expression ({problem}). Correct it in Test Templates → EUT monitoring.");

        var allProfiles = profiles.Values.ToList();
        var bindingChecked = new HashSet<string>();

        // one run drives ONE generator and ONE power meter. Bands can change the amp, coupler and
        // antenna (that is the purpose of a setup for each segment), but not the instruments that
        // the runner holds open
        var instrumentPairs = template.Segments
            .Select(s => setups.TryGetValue(s.HardwareSetupId, out var su) ? su : null)
            .Where(su => su is not null)
            .Select(su => (su!.GeneratorProfileId, su.PowerMeterProfileId))
            .Distinct()
            .ToList();
        if (instrumentPairs.Count > 1)
            Error($"Template '{template.Name}': its segments use different generators or power meters — " +
                  "one run controls one generator and one power meter. Divide it into one template for each instrument set.");

        // ── safety margins: tight by default, a person's decision when not ──
        // A value out of range is an ERROR, never clamped: the operator believes a safety number
        // that is silently clamped, and the software does not use it.
        foreach (var problem in template.Margins.Problems())
            Error($"Template '{template.Name}': safety margins — {problem}. Set them in Test Templates → Safety margins.");
        if (template.Margins.IsLoosened && template.Margins.Problems().Count == 0)
            Warn($"Template '{template.Name}' runs with LOOSENED safety margins: {template.Margins.Describe()}. " +
                 "A person selected this, and the session record shows it. Tighten them again when the reason is not applicable.");

        // the same rule for the switch unit: the runner holds ONE open, and its register state is
        // known only because every route in the run went through it
        var switchUnits = template.Segments
            .Select(s => setups.TryGetValue(s.HardwareSetupId, out var su) ? su : null)
            .Where(su => su is { IsRouted: true })
            .Select(su => su!.SwitchUnitProfileId!)
            .Distinct()
            .ToList();
        if (switchUnits.Count > 1)
            Error($"Template '{template.Name}': its segments are routed through different switch units — " +
                  "one run controls one switch unit.");

        foreach (var position in template.Positions)
        {
            foreach (var segment in template.Segments)
            {
                // a band that runs only one polarisation skips the positions of the other polarisation (ISO 11452-2: H from 400 MHz)
                if (!segment.RunsAt(IsHorizontal(position))) continue;
                if (!setups.TryGetValue(segment.HardwareSetupId, out var setup))
                {
                    Error($"Segment '{segment.Name}': hardware setup '{segment.HardwareSetupId}' not found");
                    continue;
                }
                Use(plan.Snapshot.Setups, setup);
                // the harmonics of the amplifier on this path (S-10): the recorded check of the lab, one time for each setup
                if (bindingChecked.Add($"{setup.Id}|harmonics"))
                {
                    var h = setup.Harmonics;
                    if (h?.Passed is null)
                    {
                        var rule = family == StandardFamily.Iso11452
                            ? "ISO 11452-1 5.4 sets their limit at −12 dBc up to the 5th harmonic (−6 dBc above 1 GHz), verified at calibration"
                            : "IEC 61000-4-3 Annex D.3 (informative) asks that they are at least 6 dB below the fundamental";
                        var message = $"Setup '{setup.Name}': no harmonic verification recorded (Hardware Setups → Amplifier) — {rule}. " +
                                      "Caffeinated EMC cannot measure harmonics without a receiver: record the lab's check.";
                        if (family == StandardFamily.Iso11452) Warn(message); else Info(message);
                    }
                    else if (h.Passed == false)
                        Warn($"Setup '{setup.Name}': the harmonic verification FAILED ({h.Describe()}) — the test signal is not sufficiently clean on this path.");
                }
                plan.PositionSetups.Add(new PositionSetup(position,
                    segment.Name.Length > 0 ? segment.Name : $"{segment.StartHz / 1e6:0.###}–{segment.StopHz / 1e6:0.###} MHz",
                    PositionSetup.PolarisationOf(position), setup.AntennaName, setup.AntennaDistanceM));

                // the setup must bind to existing profiles, or the runner cannot
                // construct its instruments (one time for each setup, not for each position)
                if (bindingChecked.Add(setup.Id))
                {
                    foreach (var issue in setup.BindingIssues(allProfiles))
                        Error($"Setup '{setup.Name}': {issue}");

                    // Safety-limit backstops on a PHYSICAL run (§12.5): device packs and the
                    // scan wizard never fill these in. They come from datasheets. Without
                    // them the generator has no drive ceiling, the power/compression checks
                    // of the amp cannot run, and the watchdog uses a default reflected
                    // cap. A run is still permitted, but the operator must SEE the gap.
                    profiles.TryGetValue(setup.GeneratorProfileId, out var genProfile);
                    // the profiles that this setup binds, limits included, kept with the record
                    foreach (var id in new[] { setup.GeneratorProfileId, setup.PowerMeterProfileId, setup.FieldProbeProfileId, setup.SwitchUnitProfileId }
                                 .Concat(setup.Elements.Select(e => e.DeviceProfileId)))
                        if (id is { Length: > 0 } && profiles.TryGetValue(id, out var bound)) Use(plan.Snapshot.Profiles, bound);
                    // Mode is a free edit; the transport is what reaches hardware. The physical rules
                    // apply to such a profile everywhere, and the operator should know why.
                    foreach (var id in new[] { setup.GeneratorProfileId, setup.PowerMeterProfileId, setup.FieldProbeProfileId, setup.SwitchUnitProfileId })
                        if (id is { Length: > 0 } && profiles.TryGetValue(id, out var p) &&
                            p.Mode == DeviceMode.Virtual && DeviceProfile.IsHardwareTransport(p.TransportUri))
                            Warn($"Setup '{setup.Name}': '{p.Name}' is marked Virtual but its transport {p.TransportUri} reaches a real " +
                                 "instrument — Caffeinated EMC uses the rules for a physical instrument (verified relays only, no EMC32 on the bus). Make its Mode agree with the transport.");

                    // the measurement-uncertainty budget for this path (17025 7.6): kept with the
                    // record and printed in the report, with the forward tolerance of the run itself in it
                    if (setup.UncertaintyBudgetId is { Length: > 0 } budgetId)
                    {
                        if (budgets is not null && budgets.TryGetValue(budgetId, out var shipped) && shipped.BuiltIn)
                            // the figures of the shipped example are placeholders, not those of this lab:
                            // they never go into a record or under "Expanded uncertainty U ="
                            Warn($"Setup '{setup.Name}': uncertainty budget '{shipped.Name}' is the EXAMPLE shipped with Caffeinated EMC — its figures are " +
                                 "not the figures of this lab, thus the report will give only the software-controlled inputs. Click Copy example to CaffeinatedData " +
                                 "in Hardware Setups and put the figures from your certificates in the copy.");
                        else if (budgets is not null && budgets.TryGetValue(budgetId, out var budget))
                        {
                            Use(plan.Snapshot.UncertaintyBudgets, budget);
                            var problems = budget.Problems().ToList();
                            if (problems.Count > 0)
                                Warn($"Setup '{setup.Name}': uncertainty budget '{budget.Name}' — {string.Join(" ", problems)}");
                            else
                            {
                                // the line of the power meter or the drift lines, in agreement with how this run sets its level (Annex J, Table J.2 note a)
                                var levelled = template.Levelling == PlaybackLevelling.ForwardPower &&
                                               !template.Segments.Where(g => g.HardwareSetupId == setup.Id || g.HardwareSetupId == setup.Name)
                                                   .Any(g => calTables.TryGetValue(g.CalTableName, out var c) && c.ForwardPowerIsNominal);
                                Info($"Setup '{setup.Name}': measurement uncertainty of the test level U = ±{budget.ExpandedDb(template.Margins.ForwardToleranceDb, levelled):F2} dB " +
                                     $"(k = {budget.CoverageFactor:0.#}) from budget '{budget.Name}', with the forward power held to " +
                                     $"±{template.Margins.ForwardToleranceDb:0.0#} dB in it" +
                                     (budget.CalExpandedDb() is { } calU ? $"; level setting U_CAL = ±{calU:F2} dB" : "") +
                                     $"; the level {(levelled ? "levelled on forward power" : "replayed")}.");
                            }
                        }
                        else
                            Warn($"Setup '{setup.Name}': uncertainty budget '{budgetId}' is not in the uncertainty\\ folder of the app or in " +
                                 "CaffeinatedData\\Uncertainty — the report will give only the software-controlled inputs");
                    }
                    else if (genProfile is { TouchesHardware: true })
                        Warn($"Setup '{setup.Name}': no measurement-uncertainty budget is bound — the report will give only the software-controlled " +
                             "inputs. Copy uncertainty\\radiated-field-example.uncertainty.json into CaffeinatedData\\Uncertainty. Put the figures " +
                             "from your certificates in the copy. Then bind it in Hardware Setups.");
                    if (genProfile is { TouchesHardware: true } && genProfile.Limits.MaxDriveDbm is null)
                        Warn($"Setup '{setup.Name}': generator '{genProfile.Name}' has no drive ceiling " +
                             "(MaxDriveDbm) — nothing limits the drive above the cal level. Set it in Device List before a real run.");

                    var ampProfile = setup.Elements
                        .Where(e => e.Role == PathRole.Amplifier && e.DeviceProfileId is not null)
                        .Select(e => profiles.GetValueOrDefault(e.DeviceProfileId!))
                        .FirstOrDefault(p => p is not null);
                    if (genProfile is { TouchesHardware: true })
                    {
                        if (setup.ReflectedChannel == 0)
                            Warn($"Setup '{setup.Name}': reflected power is NOT monitored (reflected channel 0) — the watchdog " +
                                 "cannot detect a mismatch on this path. The forward-power limits continue to apply. The VSWR protection " +
                                 "of the amplifier is the only protection against reflected power.");
                        else if ((setup.ForwardCorrectionDb != 0 || setup.ForwardCorrectionName.Length > 0) &&
                                 setup.ReflectedCorrectionDb == 0 && setup.ReflectedCorrectionName.Length == 0)
                            Warn($"Setup '{setup.Name}': the forward channel has a coupler correction " +
                                 $"({setup.ForwardCorrectionDb:F1} dB) but the reflected channel has none — a reflected reading " +
                                 "at a coupler port would be low by that number of dB, and the reflected-power trip could " +
                                 "not occur. Set the reflected correction in Hardware Setups, or set the reflected channel " +
                                 "to 0 if this path has no reflected sensor.");
                    }

                    // ── switch-unit routing: the full route must compose BEFORE RF, not at the
                    // band boundary with an amplifier at idle. It is composed from the post-init state,
                    // and the runner starts from that state (RegisterSwitchUnit.Connect sends init).
                    if (setup.SwitchPaths.Count > 0 || !string.IsNullOrEmpty(setup.SwitchUnitProfileId))
                    {
                        var unit = setup.SwitchUnitProfileId is { Length: > 0 } id ? profiles.GetValueOrDefault(id) : null;
                        if (unit is null)
                            Error($"Setup '{setup.Name}': names switch paths but its switch unit profile was not found — " +
                                  "bind the switch unit in Hardware Setups");
                        else if (unit.Class != DeviceClass.SwitchUnit || unit.SwitchMap is null)
                            Error($"Setup '{setup.Name}': '{unit.Name}' is not a switch unit with a relay map — " +
                                  "apply its device pack in Device List");
                        else if (setup.SwitchPaths.Count == 0)
                            Error($"Setup '{setup.Name}': switch unit '{unit.Name}' is bound but no paths are named — " +
                                  "give the paths that this setup uses (EMC32 names, for example SMLnew-150W1000M3)");
                        else
                        {
                            var afterInit = unit.SwitchMap.InitCommands
                                .Select(unit.SwitchMap.TryParse).Where(p => p is not null)
                                .GroupBy(p => p!.Value.Register, StringComparer.OrdinalIgnoreCase)
                                .ToDictionary(g => g.Key, g => g.Last()!.Value.Value, StringComparer.OrdinalIgnoreCase);
                            var route = SwitchRouteComposer.Compose(unit.SwitchMap, setup.SwitchPaths, afterInit, runStart: true);
                            foreach (var problem in route.Errors)
                                Error($"Setup '{setup.Name}': {problem}");
                            if (unit.TouchesHardware && route.UnverifiedMoves.Count > 0)
                                Error($"Setup '{setup.Name}': its route would move relay(s) {string.Join(", ", route.UnverifiedMoves)} " +
                                      $"on '{unit.Name}', whose register and bit were never verified on this bench — capture the " +
                                      "vendor software when it sets these paths, then mark the relays as verified");
                        }
                    }
                    else if (genProfile is { TouchesHardware: true } &&
                             allProfiles.FirstOrDefault(p => p is { Class: DeviceClass.SwitchUnit, TouchesHardware: true }) is { } idle)
                    {
                        Warn($"Setup '{setup.Name}': this bench has a switch unit ('{idle.Name}') but the setup does not give " +
                             "the paths that it uses, thus Caffeinated EMC will NOT route it — the rack stays on the path that the last " +
                             "software set (a full EMC32 80M–3GHz run stops on the 1–3 GHz path: the signal goes to the wrong amplifier " +
                             "and the low band has no output). Bind the switch unit and its paths in Hardware Setups.");
                    }

                    if (ampProfile is null && genProfile is { TouchesHardware: true })
                        Warn($"Setup '{setup.Name}': no amplifier profile is bound — the program does not know the forward " +
                             "or reflected power limits of this path, thus the AM-peak check cannot run and the watchdog uses " +
                             $"its {SetupContext.DefaultMaxReflectedW:F0} W reflected default. Bind the amplifier in Hardware Setups.");
                    if (ampProfile is { Mode: DeviceMode.Physical })
                    {
                        if (ampProfile.Limits.MaxForwardPowerW is null)
                            Warn($"Setup '{setup.Name}': amplifier '{ampProfile.Name}' has no power rating " +
                                 "(MaxForwardPowerW) — the AM-peak / compression safety check cannot run. Set it in Device List.");
                        if (ampProfile.Limits.MaxReflectedPowerW is null)
                            Warn($"Setup '{setup.Name}': amplifier '{ampProfile.Name}' has no reflected-power limit " +
                                 "(MaxReflectedPowerW) — the watchdog will use a low default. Set the real limit in Device List.");
                    }
                }

                // the instruments in the path must cover the segment: an amplifier driven outside its
                // band gives a dead field at best (bench 2026-09-21) and a damaged output stage at worst
                if (bindingChecked.Add($"{setup.Id}|{segment.Name}|band"))
                    foreach (var problem in SetupContext.BandProblems(setup, profiles, segment.LowestHz, segment.HighestHz))
                        Error($"Segment '{segment.Name}' on setup '{setup.Name}': {problem}");

                // named meter-path corrections must exist and cover the range of THIS segment.
                // A coupler table that is silently missing means numbers that are ~60 dB incorrect (§8.3)
                if (bindingChecked.Add($"{setup.Id}|{segment.Name}|corr"))
                {
                    foreach (var (name, which) in new[]
                             { (setup.ForwardCorrectionName, "forward"), (setup.ReflectedCorrectionName, "reflected") })
                    {
                        if (name.Length == 0) continue;
                        if (corrections is null || !corrections.TryGetValue(name, out var corr))
                        {
                            Error($"Setup '{setup.Name}': {which} correction table '{name}' is not loaded");
                            continue;
                        }
                        Use(plan.Snapshot.Corrections, corr);
                        try { corr.DbAt(segment.LowestHz); corr.DbAt(segment.HighestHz); }
                        catch (TableRangeException ex)
                        {
                            Error($"Setup '{setup.Name}': {which} correction '{name}' does not cover " +
                                  $"segment '{segment.Name}': {ex.Message}");
                        }
                    }
                }
                // cal selection by polarization: H positions use the H table of the segment
                // if one is bound. A fallback to the V table is legal but gets a warning:
                // real drive levels are different between polarizations (live lab cals prove it)
                var calName = segment.CalTableName;
                // a horizontal position must have the level setting made in horizontal polarisation (IEC 61000-4-3
                // 6.3.1 sets the level in both; ISO 11452-2 8.3.2 calibrates both): the drive of the V table does not
                // make the H field. Refused, not guessed (roadmap S-7)
                if (IsHorizontal(position))
                {
                    if (segment.CalTableNameH.Length > 0) calName = segment.CalTableNameH;
                    else
                    {
                        if (bindingChecked.Add($"{segment.Name}|{position}|hmissing"))
                            Error($"Segment '{segment.Name}': position '{position}' is horizontal but no H cal table is bound — the " +
                                  "drive levels of the vertical table do not make the horizontal field. Bind the H table in the " +
                                  "'H:' box of the segment, or set the band to run vertical only.");
                        continue;
                    }
                }

                // "" is "no cal table bound", never a name to look up: a table that for some reason has no name
                // (an EMC32 file with only the name ".ReferenceCalib") must not be the table on which every unbound band runs
                if (string.IsNullOrWhiteSpace(calName))
                {
                    Error($"Segment '{segment.Name}': no cal table is bound — select one for this band (Test Templates → Bands)");
                    continue;
                }
                if (!calTables.TryGetValue(calName, out var cal))
                {
                    Error($"Segment '{segment.Name}': cal table '{calName}' not found");
                    continue;
                }
                Use(plan.Snapshot.CalTables, cal);

                if (bindingChecked.Add($"{segment.Name}|{cal.Name}|calwarn"))
                {
                    if (cal.SetupHash != setup.ContentHash())
                        Warn($"Segment '{segment.Name}': cal table '{cal.Name}' was recorded against a different " +
                             $"hardware setup (hash mismatch) — calibrate again or record a justification before accredited use");
                    // the setup hash binds the correction tables and switch paths by name; the recorded content hashes
                    // of the table bind them by contents. A table imported again with different numbers, or a path with
                    // edited relay states, keeps its name. The calibration then describes a path that is gone
                    if (cal.Dependencies.Count > 0)
                    {
                        foreach (var change in CalDependencies.Changed(cal.Dependencies, CalDependencies.Of(setup, corrections, profiles)))
                            Error($"Segment '{segment.Name}': cal table '{cal.Name}' was recorded when {change} — the calibration no " +
                                  "longer describes this path. Calibrate again, or set the table or path back to its condition at the calibration.");
                    }
                    else if (setup.ForwardCorrectionName.Length > 0 || setup.ReflectedCorrectionName.Length > 0 || setup.SwitchPaths.Count > 0)
                        Info($"Segment '{segment.Name}': cal table '{cal.Name}' is older than the dependency record — the program cannot detect a change to its correction " +
                             "tables or switch paths after the calibration. A new calibration records them.");
                    // validity: the limit of the method itself if the table records one (0 = the method
                    // sets none), the flat warning for tables from before it or from EMC32.
                    // After its limit a level setting is not evidence of anything: refused, not warned.
                    if (cal.ValidityDays is { } validDays && validDays > 0 && cal.AgeDays > validDays)
                        Error($"Segment '{segment.Name}': cal table '{cal.Name}' is {cal.AgeDays} days old — its method permits " +
                              $"{validDays} (valid until {cal.PerformedAt.AddDays(validDays):yyyy-MM-dd}). Calibrate again before the run.");
                    else if (cal.ValidityDays is null or 0 && cal.AgeDays > CalAgeWarningDays)
                        Warn($"Segment '{segment.Name}': cal table '{cal.Name}' is {cal.AgeDays} days old" +
                             (cal.ValidityDays is null ? " and records no validity period" : " and its method sets no limit"));
                }

                // a measured gain reference for THIS setup as it is now (the same hash guard as for a cal
                // table): the newest one wins. It replaces the value with which the run compares forward
                // power, never the level. See GainReference.
                var setupHash = setup.ContentHash();
                // the reference that covers the MOST frequencies of this segment, the newest among equals: a
                // later survey made with a shorter template (a 100-300 MHz grid check) must not replace a
                // full-band reference for the bands that it never visited
                IReadOnlyList<double> segmentGrid;
                try { segmentGrid = segment.Frequencies().PointsHz; }
                catch (ArgumentException) { segmentGrid = Array.Empty<double>(); } // the range is reported as an error below
                var reference = gainReferences?
                    .Where(r => r.SetupHash == setupHash && r.Points.Count > 0)
                    .OrderByDescending(r => segmentGrid.Count(hz => r.GainAt(hz) is not null))
                    .ThenByDescending(r => r.PerformedAt).FirstOrDefault();
                Use(plan.Snapshot.GainReferences, reference);
                var measuredPoints = 0;
                var compressionRisk = new List<(double Hz, double W)>();

                // ── level scaling: the cal was performed AT some level; the test asks for one ──
                // a dB offset that applies to every recorded generator level (and, as power, to the
                // expected forward power). Down is the substitution method; up is refused.
                var scaleDb = 0.0;
                // the level at which this band runs: its own level, or that of the template
                var target = segment.TargetValue ?? template.TargetValue;
                // a level with a typing error must refuse, never continue to "play the cal back as recorded".
                // That would run the full level of the cal for a template that asked for none
                if (!double.IsFinite(target) || target <= 0)
                {
                    Error($"Segment '{segment.Name}': test level {target} is not a positive number — there is no level to which the program can scale the " +
                          $"cal table. Set the target of the template (or the level of this band).");
                    continue;
                }
                if (cal.CalLevel is { } calLevel && calLevel > 0 && target > 0)
                {
                    var dbFactor = template.LeveledKind == LeveledKind.ForwardPower ? 10.0 : 20.0;
                    scaleDb = dbFactor * Math.Log10(target / calLevel);
                    if (scaleDb > 0.01)
                    {
                        Error($"Segment '{segment.Name}': test level {target:G4} is above the {calLevel:G4} " +
                              $"at which cal table '{cal.Name}' was made — scaling up would extrapolate amplifier " +
                              "linearity that the calibration did not show. Calibrate at (or above) the test level.");
                        continue;
                    }
                    if (scaleDb < -0.01 && bindingChecked.Add($"{segment.Name}|{cal.Name}|scale"))
                        Info($"Segment '{segment.Name}': test level {target:G4}: the run uses cal table " +
                             $"'{cal.Name}' ({calLevel:G4}) scaled by {scaleDb:F2} dB");
                }
                else if (bindingChecked.Add($"{segment.Name}|{cal.Name}|nolevel"))
                {
                    Warn($"Segment '{segment.Name}': cal table '{cal.Name}' does not record the level at which it was " +
                         $"made — the run uses its generator levels exactly as recorded, and ignores the " +
                         $"{target:G4} target of the template");
                }
                // the same dB moves the generator and the forward power: for amplitude-like
                // quantities (V/m, mA) scaleDb = 20·log(ratio) = 10·log(ratio²), and power goes
                // with the square of the level; for power-like quantities it is 10·log(ratio) directly
                var powerRatio = Math.Pow(10.0, scaleDb / 10.0);

                var ampLimit = ResolveAmpLimitW(setup, profiles);
                var pathRating = setup.MinPathRatingW;
                var driveCeiling = profiles.TryGetValue(setup.GeneratorProfileId, out var gen) ? gen.Limits.MaxDriveDbm : null;

                // ── the test signal for THIS band (a template can modulate each band differently: ISO
                // 11452-2 runs AM to 800 MHz and pulse above). The cal is at CW; the amplifier must survive
                // the modulated PEAK. That is (1+m)² times the carrier if the carrier is held (IEC
                // 61000-4-3, design-plan §12.3), and the carrier itself if the peak IS the calibrated
                // level (ISO 11452-1 Annex C) or the carrier is only gated (pulse) ──
                var mod = template.ModulationFor(segment);
                var peakFactor = mod.PeakPowerFactor;
                var neededHeadroomDb = mod.PeakHeadroomDb;
                if (bindingChecked.Add($"{segment.Name}|modulation"))
                {
                    foreach (var problem in mod.Problems())
                        Error($"Segment '{segment.Name}': modulation — {problem}");
                    if (mod.IsPulse && gen is not null && !gen.HasPulseModulator)
                        Error($"Segment '{segment.Name}' specifies pulse modulation but the profile of generator '{gen.Name}' does not show a " +
                              "pulse modulator — on an R&S SML03 that is option SML-B3, on an SMR its pulse option. When PULM:STAT? " +
                              "answers on the unit, add the quirk pulseModulator=true to its profile in Device List. Without it the " +
                              "band would run CW with a pulse name.");
                    if (mod.IsFm && gen is not null && !gen.HasFmModulator)
                        Error($"Segment '{segment.Name}' specifies FM but the profile of generator '{gen.Name}' does not show an FM modulator — " +
                              "standard on an R&S SML, option SMR-B5 on an SMR. When FM:STAT? answers on the unit, add the quirk " +
                              "fmModulator=true to its profile in Device List. Without it the band would run CW with an FM name.");
                    // a dwell shorter than one cycle of the signal never shows the full signal to the EUT:
                    // an 18 Hz pulse is 56 ms, a 1 Hz on/off pulse is a second
                    if (mod.CycleSeconds > 0 && template.DwellSeconds > 0 && template.DwellSeconds < mod.CycleSeconds)
                        Error($"Segment '{segment.Name}': the dwell ({template.DwellSeconds:G3} s) is shorter than one cycle of " +
                              $"{mod.Describe()} ({mod.CycleSeconds:G3} s) — the EUT would not get the full signal. Increase the dwell.");
                    // how the run sets the level during the test: on forward power (substitution), or replayed
                    if (template.Levelling == PlaybackLevelling.GeneratorLevel)
                        Warn($"Segment '{segment.Name}': the template REPLAYS the calibrated generator level and only does a check of forward power. " +
                             "IEC 61000-4-3 8.3 says that forward power should be the reference for the test. ISO 11452-2 8.3.1 says that it shall be. " +
                             "The report records the selection.");
                    else if (cal.ForwardPowerIsNominal)
                        Warn($"Segment '{segment.Name}': cal table '{cal.Name}' has a COMPUTED forward-power column (generator level + one gain " +
                             "figure), thus there is no measured power to level to — the run replays the generator level. To level on forward power, " +
                             "calibrate with Caffeinated EMC (or import a table with measured forward power).");
                    else
                        Info($"Segment '{segment.Name}': at each frequency the generator is levelled on the power meter to the forward power " +
                             $"that cal table '{cal.Name}' recorded (substitution), within the ±{template.Margins.OverExpectationTripDb:0.0#} dB " +
                             "trip margin of the calibrated drive. The run records the drive that it used.");
                    if (mod.CarrierOffsetDb != 0)
                        Info($"Segment '{segment.Name}': {mod.Describe()} — the calibrated level is the modulated PEAK (ISO 11452-1 " +
                             $"Annex C): the carrier is {-mod.CarrierOffsetDb:F1} dB below the CW level during each dwell, thus no AM " +
                             "headroom is necessary and the calibration is done at the test level.");
                }
                // ── S-2: the saturation check that this cal table recorded (IEC 61000-4-3 6.3.2 step 5). Where it
                // failed, the standard says that the system is not suitable for testing: refused, unless the table
                // was saved with a recorded reason. Then it is a warning, with the reason, into the record ──
                if (bindingChecked.Add($"{segment.Name}|{cal.Name}|saturation"))
                {
                    var lo = segment.LowestHz * (1 - CalTable.SamePointTolerance);
                    var hi = segment.HighestHz * (1 + CalTable.SamePointTolerance);
                    var failed = cal.SaturationFailures().Where(p => p.FrequencyHz >= lo && p.FrequencyHz <= hi).ToList();
                    if (failed.Count > 0)
                    {
                        var first = failed[0];
                        var detail = $"{failed.Count} frequenc{(failed.Count == 1 ? "y" : "ies")} (first {first.FrequencyHz / 1e6:F3} MHz, " +
                                     (first.SaturationDropDb is { } d ? $"drop {d:F2} dB" : "not checked") +
                                     $", window {cal.SaturationCheck!.MinDropDb:0.#}..{cal.SaturationCheck.MaxDropDb:0.#} dB)";
                        if (cal.SaturationOverride.Length == 0)
                            Error($"Segment '{segment.Name}': cal table '{cal.Name}' failed the saturation check at {detail} — IEC 61000-4-3 " +
                                  "6.3.2 step 5: the test system is not suitable for testing there. Calibrate again (lower level, another " +
                                  "amplifier), or save the table with a recorded reason on the Calibrate tab.");
                        else
                            Warn($"Segment '{segment.Name}': cal table '{cal.Name}' failed the saturation check at {detail}. The run uses it with the " +
                                 $"override that is recorded with it: {cal.SaturationOverride}");
                    }
                }

                // ── a uniform-field table says where the criterion was NOT met (IEC 61000-4-3 6.3.1: fewer than 75 % of
                // the positions, or fewer than five, in the window): the field is not usable for testing there. The
                // table keeps a point so that the picture is complete; the run must not ──
                if (bindingChecked.Add($"{segment.Name}|{cal.Name}|uniformity"))
                {
                    var lo = segment.LowestHz;
                    var hi = segment.HighestHz;
                    var nonUniform = cal.NonUniformIn(lo, hi);
                    if (nonUniform.Count > 0)
                        Error($"Segment '{segment.Name}': cal table '{cal.Name}' did NOT meet the uniformity criterion at {nonUniform.Count} " +
                              $"frequenc{(nonUniform.Count == 1 ? "y" : "ies")} in this band ({string.Join(", ", nonUniform.Take(6).Select(f => (f / 1e6).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)))}" +
                              $"{(nonUniform.Count > 6 ? ", …" : "")} MHz) — IEC 61000-4-3 6.3.1: the field is not sufficiently uniform for a test there. " +
                              "Calibrate the area again (another antenna position, a smaller area, another amplifier), or remove those frequencies from the band.");
                }

                // ── S-4: carrier-held AM runs at a maximum of E_L / 1,8 (IEC 61000-4-3 6.3.1): the calibration proved that
                // the amplifier is linear up to E_L, and the modulation peak of a test at E_L / 1,8 is exactly E_L ──
                if (mod.IsAm && !mod.PeakConserving && mod.PeakHeadroomDb > 0 && bindingChecked.Add($"{segment.Name}|{cal.Name}|el"))
                {
                    var elFactor = template.LeveledKind == LeveledKind.ForwardPower ? 10.0 : 20.0;
                    var peakFactorLinear = Math.Pow(10.0, mod.PeakHeadroomDb / elFactor);
                    if (cal.LevelSettingField is not { } el || !(el > 0))
                        Error($"Segment '{segment.Name}': {mod.Describe()} with the carrier held must have E_T ≤ E_L / {peakFactorLinear:0.0#} " +
                              $"(IEC 61000-4-3 6.3.1), and cal table '{cal.Name}' does not record the level it was set at. Calibrate with " +
                              "Caffeinated EMC, or import a table that records its level.");
                    else if (elFactor * Math.Log10(target / el) > -mod.PeakHeadroomDb + 0.01)
                        Error($"Segment '{segment.Name}': test level {target:G4} with {mod.Describe()} and the carrier held must have a level " +
                              $"setting of {target * peakFactorLinear:G4} or more — cal table '{cal.Name}' was set at {el:G4}. IEC 61000-4-3 " +
                              $"6.3.1: E_T shall not exceed E_L / {peakFactorLinear:0.0#}. Calibrate at {peakFactorLinear:0.0#} × the test level " +
                              "(the level factor of the method does this), or do the test at a lower level.");
                }

                var overDrive = new List<(double Hz, double Dbm)>();
                var shortHeadroom = new List<(double Hz, double Db)>();
                var unusableCalPoints = new List<double>();

                FrequencyList freqs;
                try
                {
                    freqs = segment.Frequencies();
                }
                catch (ArgumentException ex)
                {
                    // a malformed segment range is a validation error, not a crash
                    Error($"Segment '{segment.Name}': {ex.Message}");
                    continue;
                }
                foreach (var hz in freqs.PointsHz)
                {
                    CalPoint calPoint;
                    try
                    {
                        calPoint = cal.PointAt(hz, template.AllowCalInterpolation);
                    }
                    catch (TableRangeException ex)
                    {
                        Error(ex.Message);
                        continue;
                    }
                    // no forward power, no expectation. And without an expectation the over-exposure and
                    // the under-exposure trips are both off for the point
                    if (!(calPoint.ForwardPowerW > 0) || !double.IsFinite(calPoint.ForwardPowerW) ||
                        !double.IsFinite(calPoint.GeneratorLevelDbm) || !double.IsFinite(calPoint.HeadroomDb))
                    {
                        unusableCalPoints.Add(hz);
                        continue;
                    }

                    var levelDbm = calPoint.GeneratorLevelDbm + scaleDb;
                    // the expectation: the planned drive through the MEASURED chain where a reference
                    // has this frequency, the forward-power column of the cal itself where it does not
                    var measuredGainDb = reference?.GainAt(hz);
                    var expectedW = measuredGainDb is { } gainDb ? Rf.DbmToW(levelDbm + gainDb) : calPoint.ForwardPowerW * powerRatio;
                    if (measuredGainDb is not null)
                    {
                        measuredPoints++;
                        // small-signal gain says nothing about compression: far above the surveyed
                        // power and near the rating, the real forward power will read LOW
                        if (ampLimit is { } rating && expectedW > rating / 2 && expectedW > reference!.MaxSurveyedForwardW * 10)
                            compressionRisk.Add((hz, expectedW));
                    }
                    // with levelling on forward power, the run makes the recorded power of the cal (scaled), whatever
                    // the expectation from a gain survey says: the peak check takes the larger of the two
                    var levelTo = template.Levelling == PlaybackLevelling.ForwardPower && !cal.ForwardPowerIsNominal
                        ? calPoint.ForwardPowerW * powerRatio : (double?)null;
                    var peakW = Math.Max(expectedW, levelTo ?? 0) * peakFactor;

                    if (driveCeiling is { } ceiling && levelDbm > ceiling) overDrive.Add((hz, levelDbm));
                    if (ampLimit is { } amp && peakW > amp)
                        Error($"{hz / 1e6:F3} MHz: modulated peak {peakW:F1} W exceeds amplifier rating {amp:F1} W " +
                              $"(CW {expectedW:F1} W × {peakFactor:F2} modulation peak factor)");
                    if (pathRating is { } path && peakW > path)
                        Error($"{hz / 1e6:F3} MHz: modulated peak {peakW:F1} W exceeds weakest path element rating {path:F1} W");
                    // a cal played back below the level that it demonstrated gives that quantity of headroom
                    if (neededHeadroomDb > 0 && calPoint.HeadroomDb - scaleDb < neededHeadroomDb)
                        shortHeadroom.Add((hz, calPoint.HeadroomDb - scaleDb));

                    plan.Points.Add(new PlannedPoint(hz, levelDbm, expectedW, peakW, segment.Name, position)
                        { SetupId = setup.Id, TargetValue = target, ExpectedIsNominal = measuredGainDb is null && cal.ForwardPowerIsNominal,
                          Modulation = mod, LevelToForwardW = levelTo });
                }

                if (unusableCalPoints.Count > 0 && bindingChecked.Add($"{segment.Name}|{cal.Name}|unusable"))
                    Error($"Segment '{segment.Name}': cal table '{cal.Name}' has {unusableCalPoints.Count} point(s) with no usable forward " +
                          $"power or level (first at {unusableCalPoints[0] / 1e6:F3} MHz) — the watchdog would have no expectation " +
                          "for those points. Calibrate again.");

                // the value with which the run compares forward power, said one time for each segment and cal
                if (bindingChecked.Add($"{segment.Name}|{cal.Name}|expectation"))
                {
                    var all = freqs.PointsHz.Count;
                    var nominalLeft = cal.ForwardPowerIsNominal && measuredPoints < all;
                    if (reference is not null)
                    {
                        var text = $"Segment '{segment.Name}': the run compares forward power with the MEASURED gain reference " +
                                   $"'{reference.Name}' ({reference.PerformedAt.LocalDateTime:yyyy-MM-dd}, surveyed at {reference.DriveDbm:0.0#} dBm) " +
                                   $"at {measuredPoints} of {all} frequencies. The drive levels continue to come from cal table '{cal.Name}'.";
                        if (measuredPoints < all)
                            Warn(text + $" The other {all - measuredPoints} were not in the survey and use the cal table's " +
                                 (cal.ForwardPowerIsNominal ? "NOMINAL figure" : "own figure") + " — do the gain survey again with this template to include them.");
                        else Info(text);
                        if (reference.AgeDays > GainReferenceAgeWarningDays)
                            Warn($"Segment '{segment.Name}': gain reference '{reference.Name}' is {reference.AgeDays} days old — the gain control " +
                                 "and the warm-up of an amplifier change it. Do the gain survey again before you use it.");
                    }
                    else if (gainReferences?.FirstOrDefault(r => r.SetupName == setup.Name) is { } outdated)
                        Warn($"Segment '{segment.Name}': gain reference '{outdated.Name}' was surveyed against a different version of setup " +
                             $"'{setup.Name}' (hash mismatch) and is NOT used — do the gain survey again.");

                    if (nominalLeft)
                        Warn($"Segment '{segment.Name}': cal table '{cal.Name}' has NOMINAL forward power — computed " +
                             "from one fixed gain figure, not measured. The field comes from the recorded drive levels, and that " +
                             "is correct. But the forward-power comparison is against an assumption. The margins are NOT relaxed " +
                             $"for it: this template trips at +{template.Margins.OverExpectationTripDb:0.0#} dB, halts at " +
                             $"−{template.Margins.UnderExpectationHaltDb:0.0#} dB and marks a point " +
                             $"Degraded beyond ±{template.Margins.ForwardToleranceDb:0.0#} dB. A real chain changes by several dB around " +
                             "a nominal figure (this lab's: −4.5 to +3.9 dB, worst near 150 MHz and 1 GHz). Thus Degraded verdicts are probable, and " +
                             "a trip is possible there on a rack in good condition. To make the margins wider is a deliberate decision (Test Templates → " +
                             "Safety margins). The better correction is a measured reference: Test Run → Survey chain gain.");
                }
                if (compressionRisk.Count > 0 && bindingChecked.Add($"{segment.Name}|{position}|compression"))
                {
                    var worst = compressionRisk.MaxBy(p => p.W);
                    Warn($"Segment '{segment.Name}' / {position}: {compressionRisk.Count} point(s) have an expected forward power of more than half the amplifier's " +
                         $"rating (maximum {LinkedPowerEntry.Both(worst.W)} at {worst.Hz / 1e6:F3} MHz), much higher than the " +
                         $"{LinkedPowerEntry.Both(reference!.MaxSurveyedForwardW)} of the gain survey. A small-signal gain " +
                         "does not show compression: it is possible that forward power reads low there.");
                }

                // ── S-3: a test below its level setting must have the amplifier shown linear in the range that
                // it uses (IEC 61000-4-3 6.3.1, Annex D.4). The saturation check covers the 5.1 dB below E_L;
                // levelling on forward power is the D.4.2.4 remedy; if not, a passing Annex D record for
                // this setup, that covers the output range of this band, is required ──
                var bandPoints = plan.Points.Where(p => p.Segment == segment.Name && p.Position == position).ToList();
                if (bandPoints.Count > 0 && bandPoints.Any(p => p.LevelToForwardW is null) && cal.LevelSettingField is { } elField && elField > 0)
                {
                    var elFactorDb = template.LeveledKind == LeveledKind.ForwardPower ? 10.0 : 20.0;
                    var belowElDb = elFactorDb * Math.Log10(target / elField);
                    var coveredDb = cal.SaturationCheck is { Enabled: true } sc ? sc.StepDb : 0.0;
                    if (belowElDb < -coveredDb - 0.05 && bindingChecked.Add($"{segment.Name}|{position}|{cal.Name}|linearity"))
                    {
                        var (minW, maxW) = LinearityRecord.OutputRange(bandPoints.Select(p => (p.ExpectedForwardW, p.Modulation)));
                        var hash = setup.ContentHash();
                        var records = (linearity ?? Array.Empty<LinearityRecord>()).Where(r => r.SetupHash == hash).OrderByDescending(r => r.PerformedAt).ToList();
                        var covering = records.FirstOrDefault(r => r.Covers(minW, maxW));
                        // the test runs on the amplifier as it is NOW: a failed check that was made after the
                        // covering check, in any part of this range, overrules the earlier pass
                        var failedSince = covering is null ? null
                            : records.TakeWhile(r => !ReferenceEquals(r, covering))
                                .FirstOrDefault(r => !r.Passed && r.Frequencies.Count > 0 && r.CoveredMinW <= maxW && r.CoveredMaxW >= minW);
                        if (covering is not null && failedSince is null)
                        {
                            Info($"Segment '{segment.Name}' / {position}: the test runs {-belowElDb:F2} dB below the level setting. Linearity record " +
                                 $"'{covering.Name}' shows the amplifier linear in that range ({covering.Summary}).");
                            if ((DateTimeOffset.UtcNow - covering.PerformedAt).TotalDays > CalAgeWarningDays)
                                Warn($"Segment '{segment.Name}': linearity record '{covering.Name}' is {(int)(DateTimeOffset.UtcNow - covering.PerformedAt).TotalDays} days old");
                        }
                        else
                        {
                            var why = failedSince is not null
                                    ? $"record '{covering!.Name}' passed, but the later check '{failedSince.Name}' ({failedSince.PerformedAt.LocalDateTime:yyyy-MM-dd}) FAILED in this range: {failedSince.Summary}"
                                : records.Count == 0 ? "there is no linearity record for this setup"
                                : records[0].Passed ? $"the newest record ('{records[0].Name}') covers {LinkedPowerEntry.Both(Math.Max(records[0].CoveredMinW, 1e-15))} to {LinkedPowerEntry.Both(records[0].CoveredMaxW)}, not all of it"
                                : $"the newest record ('{records[0].Name}') FAILED: {records[0].Summary}";
                            Error($"Segment '{segment.Name}' / {position}: {LinearityGapMarker} — the test runs {-belowElDb:F2} dB below the level " +
                                  $"setting (the saturation check covers {coveredDb:0.#} dB) with the generator level replayed, in the range " +
                                  $"{LinkedPowerEntry.Both(minW)} to {LinkedPowerEntry.Both(maxW)} of forward power, and {why}. Run Test → Linearity " +
                                  "check (Annex D) with this template, level on forward power (a cal table with measured forward power), or do the test nearer E_L.");
                        }
                    }
                }

                // one line for each segment, not one for each point: an imported EMC32 cal demonstrates no
                // headroom anywhere, and 255 identical warnings would hide everything else
                if (shortHeadroom.Count > 0)
                {
                    var worst = shortHeadroom.MinBy(p => p.Db);
                    Warn($"Segment '{segment.Name}' / {position}: {shortHeadroom.Count} of {freqs.PointsHz.Count} point(s) have less " +
                         $"demonstrated headroom than the {neededHeadroomDb:F1} dB that is necessary for the modulation peak (minimum " +
                         $"{worst.Db:F1} dB at {worst.Hz / 1e6:F3} MHz) — it is possible that the amplifier compresses with AM. An EMC32 cal " +
                         "records no headroom. A Caffeinated EMC calibration measures it, and a test below the cal level gives it.");
                }

                // the plan checks every drive level against the ceiling of the generator BEFORE RF (§8.3):
                // the driver would refuse the command during the sweep in any case. It is much better to know now
                if (overDrive.Count > 0)
                {
                    var worst = overDrive.MaxBy(p => p.Dbm);
                    Error($"Segment '{segment.Name}' / {position}: {overDrive.Count} point(s) use more drive than the " +
                          $"generator ceiling {driveCeiling:F1} dBm permits (highest {worst.Dbm:F2} dBm at {worst.Hz / 1e6:F3} MHz, " +
                          $"first at {overDrive[0].Hz / 1e6:F3} MHz) — cal table '{cal.Name}' gives the amplifier more drive " +
                          "than this bench permits there. Decrease the test level, calibrate again, or remove that range.");
                }
            }
        }

        // the pre-test check (IEC 61000-4-3:2020 8.3, roadmap S-15): before testing, the system is
        // verified. Null = not evaluated here (the survey and the linearity check are system checks
        // themselves, and the plan of the check itself must not require a check). The same day, by the clock of this PC
        if (preChecks is not null)
        {
            var labDay = DateTimeOffset.Now.Date;
            foreach (var s in plan.Snapshot.Setups)
            {
                var todays = preChecks.Where(r => r.PerformedAt.ToLocalTime().Date == labDay && r.Covers(s))
                    .OrderBy(r => r.PerformedAt).ToList();
                if (todays.Count == 0)
                {
                    var message = $"Setup '{s.Name}': no pre-test check today (Test → Pre-test check) — IEC 61000-4-3 8.3: before the test, " +
                                  "do a check of the system, for example with the field at a point of the uniform field area.";
                    if (family == StandardFamily.Iec61000_4_3) Warn(message); else Info(message);
                }
                else if (todays[^1] is var last && !last.PassedFor(s))
                    Error($"Setup '{s.Name}': today's pre-test check FAILED at {last.PerformedAt.ToLocalTime():HH:mm} ({last.Describe(s)}). " +
                          "The system does not operate as calibrated. Find the cause, then do the check again (Test → Pre-test check).");
                else
                    Info($"Setup '{s.Name}': pre-test check passed at {todays[^1].PerformedAt.ToLocalTime():HH:mm} by {todays[^1].Operator} — " +
                         $"{todays[^1].Describe(s)} (record {todays[^1].SessionId}).");
            }
        }

        // the calibration of the instruments themselves (ISO/IEC 17025 6.4.13 e, roadmap R-9): a calibration
        // after its due date is a warning that the record keeps; the plan says when a measuring instrument has no recorded date
        // a due DATE is the calendar day of the lab, the same as for the pre-test check above: after 19:00 EST a UTC
        // "today" was already tomorrow, and an instrument due today read as out of calibration
        var today = DateOnly.FromDateTime(DateTime.Now);
        foreach (var p in plan.Snapshot.Profiles.Where(p => p.TouchesHardware))
        {
            if (p.CalibrationDue is { } due)
            {
                if (due < today)
                    Warn($"Instrument '{p.Name}': its calibration was due {due:yyyy-MM-dd} — out of calibration. Examine the certificate " +
                         "before an accredited test (ISO/IEC 17025 6.4.13), then set the new due date in Device List.");
                else if (due <= today.AddDays(30))
                    Info($"Instrument '{p.Name}': calibration due {due:yyyy-MM-dd}, within 30 days.");
            }
            else if (p.Class is DeviceClass.PowerMeter or DeviceClass.FieldProbe)
                Info($"Instrument '{p.Name}': no calibration due date recorded (Device List) — the record cannot show it.");
        }

        if (plan.IsRunnable && plan.Points.Count == 0)
            Error($"Template '{template.Name}' has no points in its plan — the run would test nothing");
        return plan;
    }

    /// <summary>
    /// Position naming convention: the last token separated by '/' decides the polarization
    /// ("Face 1 / H" → horizontal). The plan treats anything else as vertical.
    /// </summary>
    public static bool IsHorizontal(string position)
    {
        var last = position.Split('/').Last().Trim();
        return last.Equals("H", StringComparison.OrdinalIgnoreCase);
    }

    private static double? ResolveAmpLimitW(HardwareSetup setup, IReadOnlyDictionary<string, DeviceProfile> profiles)
    {
        var amp = setup.Elements.FirstOrDefault(e => e.Role == PathRole.Amplifier && e.DeviceProfileId is not null);
        if (amp?.DeviceProfileId is null) return null;
        return profiles.TryGetValue(amp.DeviceProfileId, out var profile)
            ? profile.Limits.MaxForwardPowerW
            : null;
    }
}
