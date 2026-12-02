using System.Globalization;

namespace Caffeinated.Core;

/// <summary>The units that a field-strength readout can SHOW. The record is always V/m.</summary>
public enum FieldUnit
{
    VoltsPerMeter,          // the unit of IEC 61000-4-3 and of the daily work of the lab — the default
    DbMicrovoltsPerMeter,
    DbVoltsPerMeter,
    WattsPerSquareMeter,    // far-field equivalent
    MilliwattsPerSquareCm   // far-field equivalent
}

/// <summary>
/// Changes a V/m reading into the text that a screen shows. By rule, this is for display only:
/// sessions, points.csv and logs stay V/m, whatever unit the operator selected. Two operators
/// must never make two records of the same test with different units.
///
/// A missing reading (null or NaN — a probe that is off, that starts up, or that is outside its
/// calibrated range) shows as words, never as 0.00: a field that looks dead can be at full level.
/// </summary>
public static class FieldDisplay
{
    private static readonly CultureInfo Inv = CultureInfo.InvariantCulture;

    /// <summary>Free-space wave impedance, ohms: S = E² / Z0 applies to a plane wave only.</summary>
    public const double FreeSpaceImpedance = 376.730313668;

    public const string NoReading = "no reading";

    public static string Label(FieldUnit unit) => unit switch
    {
        FieldUnit.VoltsPerMeter => "V/m",
        FieldUnit.DbMicrovoltsPerMeter => "dBµV/m",
        FieldUnit.DbVoltsPerMeter => "dBV/m",
        FieldUnit.WattsPerSquareMeter => "W/m² (far-field eq.)",
        FieldUnit.MilliwattsPerSquareCm => "mW/cm² (far-field eq.)",
        _ => "V/m"
    };

    /// <summary>The number in the selected unit; null if there is no reading or if the unit cannot show it (log of 0).</summary>
    public static double? Convert(double? voltsPerMeter, FieldUnit unit)
    {
        if (voltsPerMeter is not { } e || double.IsNaN(e) || double.IsInfinity(e) || e < 0) return null;
        return unit switch
        {
            FieldUnit.VoltsPerMeter => e,
            FieldUnit.DbMicrovoltsPerMeter => e > 0 ? 20.0 * Math.Log10(e) + 120.0 : null,
            FieldUnit.DbVoltsPerMeter => e > 0 ? 20.0 * Math.Log10(e) : null,
            FieldUnit.WattsPerSquareMeter => e * e / FreeSpaceImpedance,
            FieldUnit.MilliwattsPerSquareCm => e * e / FreeSpaceImpedance * 0.1, // 1 W/m² = 0.1 mW/cm²
            _ => e
        };
    }

    public static string Format(double? voltsPerMeter, FieldUnit unit)
    {
        if (Convert(voltsPerMeter, unit) is not { } value) return NoReading;
        var text = unit switch
        {
            FieldUnit.VoltsPerMeter => value.ToString("0.00", Inv),
            FieldUnit.DbMicrovoltsPerMeter or FieldUnit.DbVoltsPerMeter => value.ToString("0.0", Inv),
            _ => value.ToString("G3", Inv)
        };
        return $"{text} {Label(unit)}";
    }

    /// <summary>"+1.1 dB re 3 V/m" — the value that an operator monitors during a run. Empty if one of the two sides is unknown.</summary>
    public static string DeltaToTarget(double? voltsPerMeter, double targetVoltsPerMeter)
    {
        if (voltsPerMeter is not { } e || !(e > 0) || double.IsInfinity(e) || !(targetVoltsPerMeter > 0)) return "";
        var db = 20.0 * Math.Log10(e / targetVoltsPerMeter);
        return $"{db.ToString("+0.0;-0.0;0.0", Inv)} dB re {targetVoltsPerMeter.ToString("0.##", Inv)} V/m";
    }
}
