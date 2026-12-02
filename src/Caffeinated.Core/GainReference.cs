namespace Caffeinated.Core;

/// <summary>One surveyed frequency: the output of the chain for a known drive.</summary>
public sealed record GainPoint(double FrequencyHz, double GainDb, double ForwardW);

/// <summary>
/// The MEASURED gain of the chain of one hardware setup — generator output to the forward reference
/// plane — frequency by frequency, measured at a low CW level through the routed rack.
///
/// Why it exists (bench, 2026-09-21): the lab's live calibration contains NOMINAL forward power —
/// EMC32 calculated it from one gain figure (56.0 dB) — but the real chain has 51.5 to 59.9 dB.
/// With a tight +3 dB trip, a healthy rack trips at 150 MHz. The lab's rule is that margins
/// stay tight and that software never makes them looser. Thus the correction is not a wider
/// margin: it is a better expectation. With a reference for the setup, the plan expects
///     forward = planned drive + measured gain
/// as an alternative to the calculated column of the cal.
///
/// What it never touches: the LEVEL. Drive levels come from the calibration and only from it —
/// that makes the field what the standard says it is. The reference only replaces the value
/// with which the program compares the forward power.
///
/// No interpolation, on purpose: a chain has structure between survey points (this chain has a
/// 5 dB bump at 150 MHz between flat adjacent points at 100 and 200). A survey is done AT the
/// frequencies of a template. For a frequency that the survey does not hold, the plan uses the
/// cal's own figure, and the plan says how many frequencies did so.
/// </summary>
public sealed class GainReference
{
    public const int CurrentSchema = 1;
    public int Schema { get; set; } = CurrentSchema;

    public string Name { get; set; } = "";

    /// <summary>Binds the reference to the exact path that it measured (the same guard as a cal table, §8.3).</summary>
    public string SetupHash { get; set; } = "";
    public string SetupName { get; set; } = "";

    public DateTimeOffset PerformedAt { get; set; }
    public string Operator { get; set; } = "";
    public string SoftwareVersion { get; set; } = "";

    /// <summary>The generator level at which the survey measured each point.</summary>
    public double DriveDbm { get; set; }

    /// <summary>The highest forward power that the survey saw — above this power the reference says nothing about linearity.</summary>
    public double MaxSurveyedForwardW => Points.Count == 0 ? 0 : Points.Max(p => p.ForwardW);

    public List<GainPoint> Points { get; set; } = new();

    /// <summary>
    /// The origin of this reference, in words: the instruments that identified, the route that
    /// was set, the reading of the forward channel with RF off. A reference is a measurement, and
    /// an assessor can ask about it months later. The session that made it is kept in no other place.
    /// </summary>
    public List<string> Provenance { get; set; } = new();

    public int AgeDays => (int)(DateTimeOffset.UtcNow - PerformedAt).TotalDays;

    /// <summary>Frequencies that are not more than 1 ppm apart are the same frequency (a log grid that is calculated again is not bit-identical).</summary>
    public const double MatchPpm = 1.0;

    /// <summary>The measured gain at this frequency, or null if the survey did not measure it.</summary>
    public double? GainAt(double frequencyHz)
    {
        foreach (var p in Points)
            if (Math.Abs(p.FrequencyHz - frequencyHz) <= frequencyHz * MatchPpm * 1e-6)
                return p.GainDb;
        return null;
    }
}
