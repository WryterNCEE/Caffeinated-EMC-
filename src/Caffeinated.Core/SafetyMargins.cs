namespace Caffeinated.Core;

/// <summary>
/// The dB margins that a test runs with. TIGHT BY DEFAULT, ADJUSTABLE ON PURPOSE (lab decision,
/// 2026-09-21): the software never loosens a margin from its own decision, also not when it can
/// see a reason. A person does that, for each template, in a bounded range. The readiness card
/// shows the selection before RF, and the program writes it into the session that ran with it.
///
/// The reason for that rule: the first version of the nominal-cal handling increased the
/// over-expectation trip to +6 dB automatically. The reason was that EMC32's computed forward power
/// is up to 3.9 dB from the real chain, and a +3 dB trip occurs on a rack in good condition at
/// 150 MHz. That is true, and the design is still incorrect. No person chose a margin that moves
/// by itself, and the next unexpected condition that it silently absorbs can be a real one.
/// </summary>
public sealed class SafetyMargins
{
    /// <summary>Forward power that is this far above the expectation is an over-field, not a drift: the run sets RF to off.</summary>
    public const double DefaultOverExpectationTripDb = 3.0;

    /// <summary>Forward power can be this far from the expectation before a point is Degraded.</summary>
    public const double DefaultForwardToleranceDb = 1.0;

    /// <summary>
    /// Forward power that is this far BELOW the expectation is also not a drift: the field does not
    /// expose the EUT. A sweep that continues records "EUT ok" for a field that was never there.
    /// 6 dB is the uniformity window of IEC 61000-4-3 itself (0 to +6 dB), reversed. A point that is
    /// lower than the variation of the field that the standard permits is not a test point.
    /// The run sets RF to off and stops.
    /// </summary>
    public const double DefaultUnderExpectationHaltDb = 6.0;

    // These are bounds, not suggestions. At more than 10 dB the trip does not distinguish "a bit hot"
    // from "the wrong amplifier". At less than 1 dB it trips on meter noise and coupler ripple.
    public const double MinOverExpectationTripDb = 1.0;
    public const double MaxOverExpectationTripDb = 10.0;
    public const double MinForwardToleranceDb = 0.2;
    public const double MaxForwardToleranceDb = 10.0;
    // At less than 3 dB the halt occurs on the usual chain ripple. At more than 20 dB it only catches
    // a path that is fully dead, and an amplifier that lost most of its output causes no halt.
    public const double MinUnderExpectationHaltDb = 3.0;
    public const double MaxUnderExpectationHaltDb = 20.0;

    public double OverExpectationTripDb { get; set; } = DefaultOverExpectationTripDb;
    public double ForwardToleranceDb { get; set; } = DefaultForwardToleranceDb;
    public double UnderExpectationHaltDb { get; set; } = DefaultUnderExpectationHaltDb;

    /// <summary>True if any margin is wider than its default: that is, a person decided to do that.</summary>
    public bool IsLoosened =>
        OverExpectationTripDb > DefaultOverExpectationTripDb + 1e-9 ||
        ForwardToleranceDb > DefaultForwardToleranceDb + 1e-9 ||
        UnderExpectationHaltDb > DefaultUnderExpectationHaltDb + 1e-9;

    /// <summary>The reasons why a run cannot use these margins (empty = no problem). A value out of range is an error.
    /// The program never clamps it: if the program silently clamps a safety number, the operator believes a number
    /// that the software does not use.</summary>
    public IReadOnlyList<string> Problems()
    {
        var problems = new List<string>();
        if (!double.IsFinite(OverExpectationTripDb) ||
            OverExpectationTripDb < MinOverExpectationTripDb || OverExpectationTripDb > MaxOverExpectationTripDb)
            problems.Add($"over-expectation trip {OverExpectationTripDb:G4} dB is outside the permitted range of " +
                         $"{MinOverExpectationTripDb:G3}–{MaxOverExpectationTripDb:G3} dB");
        if (!double.IsFinite(ForwardToleranceDb) ||
            ForwardToleranceDb < MinForwardToleranceDb || ForwardToleranceDb > MaxForwardToleranceDb)
            problems.Add($"forward tolerance {ForwardToleranceDb:G4} dB is outside the permitted range of " +
                         $"{MinForwardToleranceDb:G3}–{MaxForwardToleranceDb:G3} dB");
        if (!double.IsFinite(UnderExpectationHaltDb) ||
            UnderExpectationHaltDb < MinUnderExpectationHaltDb || UnderExpectationHaltDb > MaxUnderExpectationHaltDb)
            problems.Add($"under-expectation halt {UnderExpectationHaltDb:G4} dB is outside the permitted range of " +
                         $"{MinUnderExpectationHaltDb:G3}–{MaxUnderExpectationHaltDb:G3} dB");
        if (problems.Count == 0 && ForwardToleranceDb > OverExpectationTripDb)
            problems.Add($"forward tolerance {ForwardToleranceDb:G4} dB is wider than the over-expectation trip " +
                         $"{OverExpectationTripDb:G4} dB. A point would trip before the program could mark it Degraded");
        if (problems.Count == 0 && ForwardToleranceDb > UnderExpectationHaltDb)
            problems.Add($"forward tolerance {ForwardToleranceDb:G4} dB is wider than the under-expectation halt " +
                         $"{UnderExpectationHaltDb:G4} dB. A point would stop the run before the program could mark it Degraded");
        return problems;
    }

    public string Describe() => Invariant.Run(() =>
        $"over-expectation trip +{OverExpectationTripDb:0.0#} dB (default +{DefaultOverExpectationTripDb:0.0}), " +
        $"under-expectation halt −{UnderExpectationHaltDb:0.0#} dB (default −{DefaultUnderExpectationHaltDb:0.0}), " +
        $"forward tolerance ±{ForwardToleranceDb:0.0#} dB (default ±{DefaultForwardToleranceDb:0.0})");
}
