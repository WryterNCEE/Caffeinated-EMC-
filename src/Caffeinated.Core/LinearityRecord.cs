using System.Text.Json.Serialization;

namespace Caffeinated.Core;

/// <summary>One step of the ladder: the output of the generator and the forward power that it made.</summary>
public sealed record LinearityStep(double DriveDbm, double ForwardW)
{
    [JsonIgnore] public double GainDb => Rf.WToDbm(ForwardW) - DriveDbm;
}

/// <summary>The ladder at one frequency, and its verdict against the ±1 dB criterion.</summary>
public sealed class LinearityFrequency
{
    public double FrequencyHz { get; set; }
    public List<LinearityStep> Steps { get; set; } = new();

    /// <summary>The largest gain deviation from the first (smallest-signal) step, dB, positive or negative.</summary>
    [JsonIgnore] public double MaxDeviationDb => Steps.Count < 2 ? 0 : Steps.Max(s => Math.Abs(s.GainDb - Steps[0].GainDb));

    /// <summary>The forward power range that the ladder spanned, W.</summary>
    [JsonIgnore] public double MinForwardW => Steps.Count == 0 ? 0 : Steps.Min(s => s.ForwardW);
    [JsonIgnore] public double MaxForwardW => Steps.Count == 0 ? 0 : Steps.Max(s => s.ForwardW);
}

/// <summary>
/// The amplifier linearity record of IEC 61000-4-3:2020 Annex D.4.2 (roadmap S-3). At the lowest,
/// middle and highest frequency at which the setup is used, the run steps the generator in 1 dB
/// steps from the lowest output that is necessary for the test (the carrier less the modulation
/// trough) to the highest (the carrier plus the modulation peak), and records the forward power.
/// The gain is permitted to deviate by a maximum of ±1 dB in the range (D.4.2.3). IEC 6.3.1 permits
/// a test at a level that is different from the level setting only if linearity is shown. The
/// saturation check covers the 5.1 dB below E_L, and this record covers the remainder. If the
/// record fails, the test levels on forward power (D.4.2.4).
/// The record is bound to the hardware setup by its content hash, the same as a cal table.
/// </summary>
public sealed class LinearityRecord
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Name { get; set; } = "";
    public string SetupHash { get; set; } = "";
    public string SetupName { get; set; } = "";
    public DateTimeOffset PerformedAt { get; set; } = DateTimeOffset.UtcNow;
    public string Operator { get; set; } = "";
    public string SoftwareVersion { get; set; } = "";

    /// <summary>The criterion (D.4.2.3: ±1 dB).</summary>
    public double CriterionDb { get; set; } = 1.0;
    public double StepDb { get; set; } = 1.0;

    public List<LinearityFrequency> Frequencies { get; set; } = new();

    /// <summary>The range that the ladders were intended to cover, W (the output range of the test); the result says if they reached it.</summary>
    public double RequestedMinW { get; set; }
    public double RequestedMaxW { get; set; }

    /// <summary>Instruments, route and events as logged — the provenance of the numbers.</summary>
    public List<string> Provenance { get; set; } = new();

    [JsonIgnore] public bool Passed => Frequencies.Count > 0 && Frequencies.All(f => f.Steps.Count >= 2 && f.MaxDeviationDb <= CriterionDb + 1e-9);

    /// <summary>The output range that each ladder spanned: this record shows linearity in this range.</summary>
    [JsonIgnore] public double CoveredMinW => Frequencies.Count == 0 ? double.PositiveInfinity : Frequencies.Max(f => f.MinForwardW);
    [JsonIgnore] public double CoveredMaxW => Frequencies.Count == 0 ? 0 : Frequencies.Min(f => f.MaxForwardW);

    /// <summary>Passed, and the evaluated output range contains [<paramref name="minW"/>, <paramref name="maxW"/>] (with a tolerance of 0.5 dB at each end: the ladder's own step).</summary>
    public bool Covers(double minW, double maxW) =>
        Passed && CoveredMinW <= minW * Math.Pow(10, 0.05) && CoveredMaxW >= maxW / Math.Pow(10, 0.05);

    public string Summary => Invariant.Run(() =>
        $"{(Passed ? "PASSED" : "FAILED")}: {Frequencies.Count} frequenc{(Frequencies.Count == 1 ? "y" : "ies")}, worst gain deviation " +
        $"{(Frequencies.Count == 0 ? 0 : Frequencies.Max(f => f.MaxDeviationDb)):0.00} dB (criterion ±{CriterionDb:0.#} dB) over " +
        $"{LinkedPowerEntry.Both(Math.Max(CoveredMinW, 1e-15))} to {LinkedPowerEntry.Both(Math.Max(CoveredMaxW, 1e-15))}");

    /// <summary>
    /// The output range in which linearity is necessary for a band of a test (D.4.2.1): from the lowest
    /// carrier less the modulation trough to the highest carrier plus the modulation peak. For 80 % AM
    /// with the carrier held, the standard counts 5,1 dB in each direction. With the calibrated level
    /// as the peak, the carrier goes 5,1 dB below it and the peak is the calibrated level. CW, FM and
    /// pulse have no trough and no peak.
    /// </summary>
    public static (double MinW, double MaxW) OutputRange(IEnumerable<(double ForwardW, Modulation Signal)> points)
    {
        var min = double.PositiveInfinity;
        var max = 0.0;
        foreach (var (w, m) in points)
        {
            var troughDb = m.IsAm ? Rf.AmPeakHeadroomDb(m.DepthPercent) : 0.0;
            var peakDb = m.IsAm && !m.PeakConserving ? Rf.AmPeakHeadroomDb(m.DepthPercent) : 0.0;
            min = Math.Min(min, w / Math.Pow(10, troughDb / 10));
            max = Math.Max(max, w * Math.Pow(10, peakDb / 10));
        }
        return (min, max);
    }
}
