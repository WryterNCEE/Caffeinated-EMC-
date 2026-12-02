using Caffeinated.Core;

namespace Caffeinated.Engine;

public enum TripLevel
{
    None,
    Warning,
    RfOff,
    Halt
}

/// <summary>
/// The safety monitor. It is outside the sequencer on purpose (design-plan §1.4): the runner
/// gives it readings and obeys its trips. A test template cannot disable it.
/// The trip ladder obeys §8.4: there is no automatic resume after a trip.
///
/// There are four independent trips. Each trip sets RF to off and latches:
///  • reflected power that is more than the limit of the amplifier (with a warning band below it);
///  • forward power that is more than the rating of the amplifier. The drive ceiling of the
///    generator cannot see a manual-gain amp that has more gain than on cal day;
///  • forward power far above the value that the cal table expects at this point. This is the
///    alarm of the substitution method itself: the field is over in proportion, whatever the
///    ratings permit;
///  • forward power far BELOW the value that the cal table expects. Nothing is in danger, and
///    that is the problem: the field does not expose the EUT (a switch unit that is not routed, an
///    amplifier in standby or with a fault, a disconnected cable). A sweep that continues records
///    "EUT ok" for no field.
///    Bench, 2026-09-21: a full low band measured dead and nothing in the software reported it.
/// </summary>
public sealed class Watchdog
{
    /// <summary>Forward power that is this far above the cal expectation is an over-field, not a drift.
    /// This is the tight default. A template can contain a different, bounded value (<see cref="SafetyMargins"/>).</summary>
    public const double DefaultOverExpectationTripDb = SafetyMargins.DefaultOverExpectationTripDb;

    /// <summary>A "power" that is less than this value is a misread, not a noise floor (see <see cref="Feed"/>).</summary>
    public const double ImplausibleNegativeW = -1.0;

    public double MaxReflectedW { get; private set; }

    /// <summary>The forward rating of the amplifier; null = unknown (the plan validator gives a warning about that).</summary>
    public double? MaxForwardW { get; private set; }

    public double OverExpectationTripDb { get; }
    public double UnderExpectationHaltDb { get; }
    public double WarningFraction { get; } = 0.8;

    public TripLevel State { get; private set; } = TripLevel.None;
    public string? TripReason { get; private set; }

    public event Action<TripLevel, string>? Tripped;

    public Watchdog(double maxReflectedW, double? maxForwardW = null,
                    double overExpectationTripDb = DefaultOverExpectationTripDb,
                    double underExpectationHaltDb = SafetyMargins.DefaultUnderExpectationHaltDb)
    {
        // the same bounds that the plan applies: a watchdog with a margin that makes no sense is a
        // watchdog that is silently off
        if (!double.IsFinite(overExpectationTripDb) ||
            overExpectationTripDb < SafetyMargins.MinOverExpectationTripDb ||
            overExpectationTripDb > SafetyMargins.MaxOverExpectationTripDb)
            throw new ArgumentOutOfRangeException(nameof(overExpectationTripDb), overExpectationTripDb,
                $"over-expectation trip must be {SafetyMargins.MinOverExpectationTripDb}–{SafetyMargins.MaxOverExpectationTripDb} dB");
        if (!double.IsFinite(underExpectationHaltDb) ||
            underExpectationHaltDb < SafetyMargins.MinUnderExpectationHaltDb ||
            underExpectationHaltDb > SafetyMargins.MaxUnderExpectationHaltDb)
            throw new ArgumentOutOfRangeException(nameof(underExpectationHaltDb), underExpectationHaltDb,
                $"under-expectation halt must be {SafetyMargins.MinUnderExpectationHaltDb}–{SafetyMargins.MaxUnderExpectationHaltDb} dB");
        OverExpectationTripDb = overExpectationTripDb;
        UnderExpectationHaltDb = underExpectationHaltDb;
        SetLimits(maxReflectedW, maxForwardW);
    }

    /// <summary>
    /// The limits go with the amplifier in the path (§8.4), so a change of band segment
    /// loads the numbers of the new amp. It is possible to replace the limits, but never to
    /// remove them: the reflected limit is always a positive number.
    /// </summary>
    public void SetLimits(double maxReflectedW, double? maxForwardW)
    {
        if (maxReflectedW <= 0) throw new ArgumentOutOfRangeException(nameof(maxReflectedW));
        if (maxForwardW is <= 0) throw new ArgumentOutOfRangeException(nameof(maxForwardW));
        MaxReflectedW = maxReflectedW;
        MaxForwardW = maxForwardW;
    }

    /// <summary>
    /// The peak envelope of the modulated dwell compared with the amplifier rating. It comes from the CW forward
    /// power at which the point was verified: held-carrier AM has its peak at (1+m)² times the carrier (3.24× at
    /// 80 %). The plan checks the EXPECTED forward power this way before RF. This is the MEASURED power, a moment
    /// before the modulation goes on. Thus this check, and not the amplifier, catches a chain that delivers more
    /// than its calibration said. It trips RF off; the runner never modulates past it.
    /// </summary>
    public void FeedModulatedPeak(double cwForwardW, double peakPowerFactor)
    {
        if (State >= TripLevel.RfOff || peakPowerFactor <= 1.0 || MaxForwardW is not { } max) return;
        if (!double.IsFinite(cwForwardW) || cwForwardW <= 0) return;   // Feed already made its decision about a reading that is not a power
        var peak = cwForwardW * peakPowerFactor;
        if (peak > max)
            Trip(TripLevel.RfOff,
                $"Modulation peak {LinkedPowerEntry.Both(peak)} (CW forward {LinkedPowerEntry.Both(cwForwardW)} × {peakPowerFactor.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)}) exceeds the " +
                $"amplifier rating {LinkedPowerEntry.Both(max)} — RF off before modulation; the chain delivers more than its calibration said");
    }

    public void Feed(double forwardW, double reflectedW)
    {
        if (State >= TripLevel.RfOff) return; // latched until a person does a reset

        // The watchdog cannot compare a reading that is not a power with a limit. And every
        // comparison below is FALSE for NaN and for a large negative number, so without this check
        // the watchdog becomes blind and gives no sign. That is not hypothetical: on 2026-09-21 the
        // program read a meter that was silently in dBm as watts. The −63.6 "W" (×10⁶ through the
        // coupler) stayed below every trip for a full run. A slightly negative reading is a zeroed
        // sensor at its noise floor and is satisfactory. A reading of a watt or more below zero is
        // a misread.
        if (!double.IsFinite(forwardW) || !double.IsFinite(reflectedW) ||
            forwardW < ImplausibleNegativeW || reflectedW < ImplausibleNegativeW)
        {
            Trip(TripLevel.RfOff,
                $"The power meter returned a reading that is not a power (forward {forwardW:G5} W, reflected {reflectedW:G5} W) — " +
                "the limits cannot be evaluated, so RF is off. Check the meter's unit against its device profile " +
                "(quirk meterChNUnit), the sensor, and the coupler correction");
            return;
        }

        if (reflectedW > MaxReflectedW)
        {
            Trip(TripLevel.RfOff,
                $"Reflected power {LinkedPowerEntry.Both(reflectedW)} exceeds limit {LinkedPowerEntry.Both(MaxReflectedW)} " +
                $"(fwd {LinkedPowerEntry.Both(forwardW)})");
        }
        else if (MaxForwardW is { } maxFwd && forwardW > maxFwd)
        {
            Trip(TripLevel.RfOff,
                $"Forward power {LinkedPowerEntry.Both(forwardW)} exceeds the amplifier rating {LinkedPowerEntry.Both(maxFwd)} — " +
                "check the amplifier gain setting against the one used for calibration");
        }
        else if (reflectedW > MaxReflectedW * WarningFraction && State < TripLevel.Warning)
        {
            Trip(TripLevel.Warning,
                $"Reflected power {LinkedPowerEntry.Both(reflectedW)} above {WarningFraction:P0} of limit {LinkedPowerEntry.Both(MaxReflectedW)}");
        }
    }

    /// <summary>
    /// Feed for an UNMODULATED reading at a planned point: the normal limits, plus the comparison
    /// with the power that the cal table says this point should deliver. A power that is a little
    /// low is a drift (the runner marks the point Degraded). A high power is an over-field and
    /// trips. A power that is far low means that the field does not expose the EUT at all. It halts
    /// the run and does not let the run record a pass.
    /// </summary>
    /// <param name="expectationIsNominal">The expectation comes from a COMPUTED cal column, not
    /// from a measurement. The margin does NOT move for it: margins are the decision of a person,
    /// for each template (<see cref="SafetyMargins"/>). But the trip reason says so, because the
    /// correct response is different. Power that is more than a measured expectation means that the
    /// rack changed. Power that is more than a nominal expectation can mean only that the assumption
    /// was never true at this frequency.</param>
    public void FeedAgainstExpectation(double forwardW, double reflectedW, double expectedForwardW,
                                       bool expectationIsNominal = false)
    {
        Feed(forwardW, reflectedW);
        if (State >= TripLevel.RfOff || expectedForwardW <= 0) return;

        // zero, or a very small quantity below zero, is a zeroed sensor on a dead line: the power
        // cannot be farther below the expectation
        var overDb = forwardW > 0 ? 10.0 * Math.Log10(forwardW / expectedForwardW) : double.NegativeInfinity;
        if (overDb < -UnderExpectationHaltDb)
        {
            var under = double.IsFinite(overDb) ? $"{-overDb:F1} dB below" : "nothing at all against";
            Trip(TripLevel.RfOff,
                $"Forward power {LinkedPowerEntry.Both(Math.Max(forwardW, 0))} is {under} the {LinkedPowerEntry.Both(expectedForwardW)} " +
                $"the cal table {(expectationIsNominal ? "NOMINALLY " : "")}expects here (halt −{UnderExpectationHaltDb:0.0#} dB): the EUT is not being " +
                "exposed, so the run stops instead of recording a pass against no field. Check, in this order: the signal path " +
                "(Hardware Setups shows what the switch unit is set to — a rack left on the other band measures exactly like this), " +
                "the amplifier (Operate, not Standby; no fault lamp; gain where it was on cal day), then the cables and the " +
                "forward coupler port" +
                (expectationIsNominal ? ". This expectation was computed, not measured; if the rack is right, the margin is a " +
                                        "deliberate choice in Test Templates → Safety margins" : ""));
            return;
        }
        if (overDb <= OverExpectationTripDb) return;

        Trip(TripLevel.RfOff, expectationIsNominal
            ? $"Forward power {LinkedPowerEntry.Both(forwardW)} is {overDb:F1} dB above the {LinkedPowerEntry.Both(expectedForwardW)} this cal table NOMINALLY " +
              $"expects here (trip +{OverExpectationTripDb:0.0#} dB). That expectation was computed from one gain figure, not " +
              "measured, and a real chain ripples several dB around it — so first check the amplifier gain setting and the " +
              "signal path; if the rack is right, this margin is too tight for a nominal reference at this frequency. " +
              "Loosening it is a deliberate choice: Test Templates → Safety margins. A Caffeinated EMC calibration gives a measured reference."
            : $"Forward power {LinkedPowerEntry.Both(forwardW)} is {overDb:F1} dB above the {LinkedPowerEntry.Both(expectedForwardW)} the cal table " +
              $"expects here (trip +{OverExpectationTripDb:0.0#} dB) — the field is over by the same amount. Check the amplifier " +
              "gain setting and the signal path against the calibration; a cal point recorded in compression does this when scaled down");
    }

    /// <summary>An acknowledgment by a person, with a reason. It is never automatic (§8.4).</summary>
    public void Reset(string acknowledgedBy)
    {
        State = TripLevel.None;
        TripReason = $"reset by {acknowledgedBy}";
    }

    private void Trip(TripLevel level, string reason)
    {
        State = level;
        TripReason = reason;
        Tripped?.Invoke(level, reason);
    }
}
