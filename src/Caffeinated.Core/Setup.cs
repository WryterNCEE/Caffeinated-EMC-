using System.Security.Cryptography;
using System.Text;

namespace Caffeinated.Core;

public enum PathRole
{
    Source,
    Switch,
    Amplifier,
    Coupler,
    Cable,
    Antenna,
    Transducer
}

/// <summary>
/// One element in the signal path. MaxPowerW lets the program validate the rating of the full
/// path (§11.1.3): couplers and cables burn before amplifiers report a problem.
/// </summary>
public sealed class PathElement
{
    public string Name { get; set; } = "";
    public PathRole Role { get; set; }
    public string? DeviceProfileId { get; set; }
    public double? MaxPowerW { get; set; }
}

/// <summary>The four switched links of the signal-path picture, as keys of <see cref="HardwareSetup.SwitchPathLinks"/>.</summary>
public static class SwitchLink
{
    public const string SourceToAmplifier = "source-amplifier";
    public const string AmplifierToAntenna = "amplifier-antenna";
    public const string ForwardTap = "forward-tap";
    public const string ReflectedTap = "reflected-tap";
}

/// <summary>
/// A named signal path: which profiles have which role, how the meter channels map,
/// and what the switch routes. It is the "Hardware Setup" concept of EMC32 (§1.1).
/// </summary>
public sealed class HardwareSetup : SavedObject
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";
    public string StationId { get; set; } = "";

    public string GeneratorProfileId { get; set; } = "";
    public string PowerMeterProfileId { get; set; } = "";
    public string? FieldProbeProfileId { get; set; }

    /// <summary>
    /// The measurement-uncertainty budget for this signal path (<see cref="UncertaintyBudget"/>):
    /// the probe, meter and coupler whose figures it holds belong to the setup. The program keeps
    /// it with every record and prints it in the report. It is not part of the content hash: it does
    /// not change the measurement plane, and thus it does not invalidate a calibration.
    /// </summary>
    public string? UncertaintyBudgetId { get; set; }

    /// <summary>
    /// The distance from the antenna to the uniform field area (or the reference point), in metres,
    /// as set up in the chamber. IEC 61000-4-3 prefers 3 m, 1 m at least; ISO 11452-2 uses 1 m. The
    /// record shows it for each position (R-9). It is part of the calibrated configuration. Thus it
    /// is in the content hash after it is set; a setup that never set it keeps its old hash.
    /// </summary>
    public double? AntennaDistanceM { get; set; }

    /// <summary>
    /// The check by the lab of the harmonics of the amplifier on this path (roadmap S-10). ISO 11452-1 5.4:
    /// up to the 5th harmonic at most −12 dBc (−6 dBc above 1 GHz), verified at calibration;
    /// IEC 61000-4-3 Annex D.3 (informative): at least 6 dB below the fundamental. Caffeinated EMC has no
    /// receiver to measure them. Thus it records the verification and shows it. It is not in the
    /// content hash: it is a record about the path, not part of the path.
    /// </summary>
    public HarmonicVerification? Harmonics { get; set; }

    public int ForwardChannel { get; set; } = 1;
    public int ReflectedChannel { get; set; } = 2;
    public string? SwitchRoute { get; set; }

    // ── Switch-unit routing (bench, 2026-09-21) ──
    // A setup that does not tell how the rack is routed is not a setup. A full EMC32
    // 80M–3GHz run stops on the 1–3 GHz path and keeps the relays there. Thus software that
    // keys RF and does not command the panel drives the incorrect amplifier, and measures a dead
    // low band. These are the named paths (EMC32's own names: "SMLnew-150W1000M3",
    // "DC6180-NRVDA", …) that the bound switch unit must set. It applies them in this order,
    // with RF off, at run start and at every band boundary.
    public string? SwitchUnitProfileId { get; set; }
    public List<string> SwitchPaths { get; set; } = new();

    /// <summary>
    /// The position of a routed path in the signal-path picture, by link (<see cref="SwitchLink"/>),
    /// set with a click on the picture. Display only: EMC32's naming convention places a path that is
    /// not placed here. The route that a run sends never depends on it, and thus it is not hashed.
    /// </summary>
    public Dictionary<string, string> SwitchPathLinks { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>True if this setup asks a switch unit to route it.</summary>
    public bool IsRouted => !string.IsNullOrEmpty(SwitchUnitProfileId) && SwitchPaths.Count > 0;

    // ── Meter-path corrections (EMC32's AmpFwdPath concept, decoded 2026-07-09) ──
    // A meter reading is NOT forward power: the coupler is ~60 dB below the line.
    // Correction = scalar dB (coupler nominal, from the datasheet) + optional
    // frequency-dependent table (ripple/cal-cert). Power at the reference plane
    //   = reading × 10^((scalarDb + tableDb(f)) / 10).
    public double ForwardCorrectionDb { get; set; }
    public string ForwardCorrectionName { get; set; } = "";
    public double ReflectedCorrectionDb { get; set; }
    public string ReflectedCorrectionName { get; set; } = "";

    public List<PathElement> Elements { get; set; } = new();

    /// <summary>The rated element with the lowest rating in the path, if any element declares a rating.</summary>
    public double? MinPathRatingW
    {
        get
        {
            var rated = Elements.Where(e => e.MaxPowerW.HasValue).Select(e => e.MaxPowerW!.Value).ToList();
            return rated.Count == 0 ? null : rated.Min();
        }
    }

    /// <summary>
    /// The reasons why this setup cannot drive a bench at this time (empty = ready). A setup imported
    /// from EMC32 has role names but no device bindings until a person resolves them in the editor.
    /// </summary>
    public IReadOnlyList<string> BindingIssues(IReadOnlyCollection<DeviceProfile> profiles)
    {
        var issues = new List<string>();
        bool Has(string id, DeviceClass cls) =>
            !string.IsNullOrEmpty(id) && profiles.Any(p => p.Id == id && p.Class == cls);

        if (!Has(GeneratorProfileId, DeviceClass.Generator))
            issues.Add("No generator bound");
        if (!Has(PowerMeterProfileId, DeviceClass.PowerMeter))
            issues.Add("No power meter bound");
        if (ForwardChannel == ReflectedChannel)
            issues.Add("Forward and reflected channels are the same");
        return issues;
    }

    public bool IsBound(IReadOnlyCollection<DeviceProfile> profiles) => BindingIssues(profiles).Count == 0;

    /// <summary>
    /// The content hash that binds cal tables to the exact path that they calibrated (§8.3 validity guards).
    /// It is stable for any property order and ignores cosmetic fields.
    /// </summary>
    /// <summary>"verified 2026-03-13, passed (worst −18 dBc)", or "not recorded".</summary>
    public string DescribeHarmonics() => Harmonics?.Describe() ?? "not recorded";

    /// <summary>The antenna at the end of the path (the Antenna element, or if there is none, the Transducer), or "".</summary>
    public string AntennaName =>
        Elements.FirstOrDefault(e => e.Role == PathRole.Antenna)?.Name ??
        Elements.FirstOrDefault(e => e.Role == PathRole.Transducer)?.Name ?? "";

    public string ContentHash()
    {
        var sb = new StringBuilder();
        sb.Append(GeneratorProfileId).Append('|').Append(PowerMeterProfileId).Append('|')
          .Append(FieldProbeProfileId ?? "").Append('|')
          .Append(ForwardChannel).Append('|').Append(ReflectedChannel).Append('|')
          .Append(SwitchRoute ?? "");
        foreach (var e in Elements.OrderBy(e => e.Role).ThenBy(e => e.Name, StringComparer.Ordinal))
            sb.Append('|').Append(e.Role).Append(':').Append(e.Name).Append(':')
              .Append(e.DeviceProfileId ?? "").Append(':').Append(e.MaxPowerW?.ToString("G17", System.Globalization.CultureInfo.InvariantCulture) ?? "");
        // corrections change the measurement plane, and thus they invalidate cal bindings,
        // but only if they are set, so that setups from before the corrections keep their legacy hash
        if (ForwardCorrectionDb != 0 || ForwardCorrectionName.Length > 0 ||
            ReflectedCorrectionDb != 0 || ReflectedCorrectionName.Length > 0)
            sb.Append('|').Append(ForwardCorrectionDb.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(ForwardCorrectionName)
              .Append(':').Append(ReflectedCorrectionDb.ToString("G17", System.Globalization.CultureInfo.InvariantCulture)).Append(':').Append(ReflectedCorrectionName);
        // the route decides WHICH amplifier and coupler are in the path: a cal made through
        // one route tells nothing about a different route. The same legacy rule: only if set. The
        // order is important (paths are applied in order), and thus it is hashed in order.
        if (IsRouted)
            sb.Append("|route:").Append(SwitchUnitProfileId).Append(':').Append(string.Join('+', SwitchPaths));
        // the distance at which the field was set up: part of the conditions for which a cal is valid (same legacy rule)
        if (AntennaDistanceM is { } distance)
            sb.Append("|distance:").Append(distance.ToString("G17", System.Globalization.CultureInfo.InvariantCulture));
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(sb.ToString()));
        return Convert.ToHexString(hash)[..16].ToLowerInvariant();
    }
}
