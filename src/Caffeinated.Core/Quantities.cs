namespace Caffeinated.Core;

/// <summary>
/// The quantity that a leveling loop regulates (design-plan §11.1.1). 61000-4-3 levels FieldStrength;
/// BCI levels Current; conducted 61000-4-6 levels Emf; substitution playback levels ForwardPower.
/// </summary>
public enum LeveledKind
{
    FieldStrength,   // V/m
    ForwardPower,    // W
    Current,         // mA
    Emf              // V
}

public enum Unit
{
    Hertz,
    DBm,
    Watts,
    VoltsPerMeter,
    Volts,
    MilliAmps,
    Decibels,
    Percent
}

/// <summary>
/// A value that includes its unit. A bare double with an assumed unit is a forbidden
/// type at Caffeinated.Core boundaries (design-plan §8.3) — it is a demonstrated fact that the
/// NRVD returns different quantities for different sensors and functions.
/// </summary>
public readonly record struct Quantity(double Value, Unit Unit)
{
    public static Quantity Hz(double v) => new(v, Unit.Hertz);
    public static Quantity DBm(double v) => new(v, Unit.DBm);
    public static Quantity W(double v) => new(v, Unit.Watts);
    public static Quantity Vm(double v) => new(v, Unit.VoltsPerMeter);

    public override string ToString() { var (v, u) = (Value, Unit); return Invariant.Run(() => $"{v:G6} {u}"); }
}

public static class Rf
{
    public static double DbmToW(double dbm) => Math.Pow(10.0, (dbm - 30.0) / 10.0);
    public static double WToDbm(double w) => 10.0 * Math.Log10(w) + 30.0;

    /// <summary>dBm to dBµV across 50 Ω: + 90 + 10·log10(50) = +106.99 dB (an EMI receiver's two amplitude units).</summary>
    public static double DbmToDbuv(double dbm) => dbm + 90.0 + 10.0 * Math.Log10(50.0);

    /// <summary>
    /// Peak envelope power factor for AM at the given depth: (1+m)^2.
    /// 80 % AM → 3.24× ≈ +5.1 dB over the CW carrier (design-plan §12.3).
    /// </summary>
    public static double AmPeakPowerFactor(double depthPercent)
    {
        var m = depthPercent / 100.0;
        return (1.0 + m) * (1.0 + m);
    }

    public static double AmPeakHeadroomDb(double depthPercent)
        => 10.0 * Math.Log10(AmPeakPowerFactor(depthPercent));

    /// <summary>
    /// ISO 11452-1 Annex C constant peak test level: the carrier is decreased by 20·log(1+m) so that
    /// the modulated PEAK is equal to the CW (calibrated) level — −5,1 dB at 80 %. The IEC
    /// interpretation keeps the carrier and lets the peak increase by <see cref="AmPeakHeadroomDb"/>.
    /// </summary>
    public static double AmPeakConservingOffsetDb(double depthPercent)
        => -20.0 * Math.Log10(1.0 + depthPercent / 100.0);
}

public sealed class SafetyException : Exception
{
    public SafetyException(string message) : base(message) { }
    public SafetyException(string message, Exception inner) : base(message, inner) { }
}
