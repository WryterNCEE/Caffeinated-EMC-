using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.SelfTest;

public sealed record CheckResult(string Area, string Subject, bool Ok, string Detail);

/// <summary>
/// The bench-smoke tier (design-plan §12.6): a read-only confidence check before a session
/// and a regression check after a change. It runs in minutes against the real bench, or
/// against the virtual bench in CI. The unit tests of this class use the virtual bench.
///
/// READ-ONLY discipline: every interaction with an instrument here is a query (*IDN?,
/// SYST:ERR?) or an open/close. This class must never change the state of an instrument,
/// key RF, or write to the bus more than those queries.
/// </summary>
public static class SelfTestRunner
{
    public static List<CheckResult> Run(
        IReadOnlyCollection<DeviceProfile> devices,
        IReadOnlyCollection<HardwareSetup> setups,
        IReadOnlyCollection<CalTable> cals,
        IReadOnlyCollection<TestTemplate> templates,
        VirtualBench? bench = null,
        IReadOnlyCollection<CorrectionTable>? corrections = null,
        IReadOnlyCollection<GainReference>? gainReferences = null,
        bool probeInstruments = true,
        IReadOnlyCollection<LinearityRecord>? linearity = null,
        IReadOnlyCollection<PreCheckRecord>? preChecks = null)
    {
        var results = new List<CheckResult>();

        // ── Config integrity: setups bind to real profiles ─────────────────
        foreach (var s in setups)
        {
            var issues = s.BindingIssues(devices);
            results.Add(issues.Count == 0
                ? new CheckResult("setup", s.Name, true, "bound")
                : new CheckResult("setup", s.Name, false, string.Join("; ", issues)));
        }

        // ── Config integrity: every cleared template dry-runs to a plan ────
        var setupLookup = new Dictionary<string, HardwareSetup>();
        foreach (var s in setups) { setupLookup[s.Id] = s; setupLookup[s.Name] = s; }
        var calLookup = cals.GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Last());
        var profileLookup = devices.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.Last());
        var correctionLookup = (corrections ?? Array.Empty<CorrectionTable>())
            .GroupBy(c => c.Name).ToDictionary(g => g.Key, g => g.Last());

        foreach (var t in templates)
        {
            if (t.ReviewRequired)
            {
                results.Add(new CheckResult("template", t.Name, true,
                    "review-required (imported) — the program does not do the plan check until the template is cleared"));
                continue;
            }
            // the app gives the plan its correction tables. A self-test that does not do this fails
            // every setup that names one (a real bench setup: the ripple table of the coupler), but
            // the app runs it without a problem. A confidence check that gives false alarms is worse
            // than no check
            var plan = SweepPlanBuilder.Build(t, setupLookup, calLookup, profileLookup, correctionLookup, gainReferences, linearity: linearity, preChecks: preChecks);
            var warnings = plan.Issues.Count(i => i.Severity == IssueSeverity.Warning);
            results.Add(plan.IsRunnable
                ? new CheckResult("template", t.Name, true,
                    $"plan OK ({plan.Points.Count} points{(warnings > 0 ? $", {warnings} warning(s) — refer to the readiness card" : "")})")
                : new CheckResult("template", t.Name, false,
                    // only the items that prevent the run: a long list of warnings hides the one error
                    string.Join("; ", plan.Issues.Where(i => i.Severity == IssueSeverity.Error).Select(i => i.Message))));
        }

        // ── Instrument reachability (read-only) ────────────────────────────
        foreach (var d in devices)
        {
            if (!probeInstruments)
            {
                results.Add(new CheckResult("device", d.Name, true, "offline — not contacted"));
                continue;
            }
            if (d.Class is DeviceClass.Amplifier or DeviceClass.Monitor)
            {
                results.Add(new CheckResult("device", d.Name, true, $"{d.Class}: no transport check"));
                continue;
            }

            var isVirtualUri = d.TransportUri.StartsWith("virtual://", StringComparison.OrdinalIgnoreCase);
            if (d.Mode == DeviceMode.Virtual && (bench is null || !isVirtualUri))
            {
                results.Add(new CheckResult("device", d.Name, true, "virtual — no check"));
                continue;
            }

            results.Add(ProbeDevice(d, bench));
        }

        return results;
    }

    private static CheckResult ProbeDevice(DeviceProfile d, VirtualBench? bench)
    {
        try
        {
            using var t = TransportFactory.Create(d.TransportUri, bench);
            t.Open();

            string identity;
            if (d.NoIdn)
            {
                identity = "opened (no *IDN? — pre-488.2)";
            }
            else
            {
                var idn = t.Query("*IDN?", 3000).Trim();
                if (idn.Length == 0) return new CheckResult("device", d.Name, false, "empty *IDN? reply");
                identity = idn;
            }

            // The program asks a switch unit for its identity and NOTHING else. A relay panel has no
            // error queue; "SYST:ERR?" is only an unknown string to it. The full command set of such
            // a unit is "write this byte to that relay register". A read-only confidence check is not
            // permitted to find out what an unknown string does to such a unit.
            if (d.Class == DeviceClass.SwitchUnit)
            {
                if (d.ExpectedIdn is { } expected && !identity.Contains(expected, StringComparison.OrdinalIgnoreCase))
                    return new CheckResult("device", d.Name, false, $"the instrument identifies as '{identity}', but the program expected '{expected}' — is an incorrect instrument on this address?");
                return new CheckResult("device", d.Name, true, identity + " · identity only (relay panel: the program sends nothing else)");
            }

            // drain and examine the error queue: old errors are facts about the bench, and it is useful to show them
            var stale = 0;
            for (var i = 0; i < 10; i++)
            {
                string err;
                try { err = t.Query("SYST:ERR?", 2000).Trim(); }
                catch { break; } // an instrument without SYST:ERR?: that is satisfactory, the identity check stays valid
                if (err.StartsWith("0", StringComparison.Ordinal)) break;
                stale++;
            }

            var note = stale > 0 ? $" · cleared {stale} old error(s) from the error queue" : "";
            return new CheckResult("device", d.Name, true, identity + note);
        }
        catch (Exception ex)
        {
            return new CheckResult("device", d.Name, false, $"{d.TransportUri}: {ex.Message}");
        }
    }
}
