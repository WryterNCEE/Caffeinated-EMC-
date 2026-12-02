using Caffeinated.Core;

namespace Caffeinated.Engine;

/// <summary>
/// All the data that a runner must have and that belongs to ONE hardware setup, that is, one
/// band of the bench: the meter channels to read, how to correct them to the reference plane,
/// and the power limits of the amplifier that is really in that path. A template with segments
/// that cross an amplifier boundary (150 W to 1 GHz, 30 W above) gets one context for each
/// setup, and the runner changes context at the segment boundary (§8.1). The limits come from
/// the amplifier that is bound to THIS setup, never from "some amplifier in the store" (§8.4:
/// the ceiling goes with the profile in the path).
/// </summary>
public sealed record SetupContext(
    HardwareSetup Setup,
    PathCorrections Corrections,
    double MaxReflectedW,
    double? MaxForwardW,
    string LimitsSource)
{
    /// <summary>The reflected-power trip when no amplifier limit is known. It is low on purpose.</summary>
    public const double DefaultMaxReflectedW = 25.0;

    public static SetupContext Resolve(
        HardwareSetup setup,
        IReadOnlyDictionary<string, DeviceProfile> profiles,
        IReadOnlyDictionary<string, CorrectionTable>? corrections)
    {
        var amp = AmplifierOf(setup, profiles);

        // forward limit: the rating of the amplifier, made tighter by the path element with the lowest rating
        double? maxForward = amp?.Limits.MaxForwardPowerW;
        if (setup.MinPathRatingW is { } path) maxForward = maxForward is { } a ? Math.Min(a, path) : path;

        var source = amp is null
            ? $"no amplifier bound — reflected default {DefaultMaxReflectedW:F0} W"
            : $"amplifier '{amp.Name}'" +
              (amp.Limits.MaxReflectedPowerW is null ? $" (no reflected limit set — default {DefaultMaxReflectedW:F0} W)" : "");

        return new SetupContext(
            setup,
            PathCorrections.Resolve(setup, corrections),
            amp?.Limits.MaxReflectedPowerW ?? DefaultMaxReflectedW,
            maxForward,
            source);
    }

    /// <summary>
    /// The reasons why this frequency range cannot go through the instruments of this setup (empty =
    /// no problem). The band of an amplifier (Device List: band min/max) is a hard edge. Below it
    /// there is no gain and the field does not expose the EUT. Above it the output stage sees a load
    /// for which it was not made. The 150W1000M3 stops at 1 GHz where the 30S1G3M3 starts. The
    /// program must refuse a segment on the incorrect setup before RF, and not find it later as a
    /// dead band or a hot amplifier.
    /// </summary>
    public static IReadOnlyList<string> BandProblems(
        HardwareSetup setup, IReadOnlyDictionary<string, DeviceProfile> profiles, double startHz, double stopHz)
    {
        var problems = new List<string>();
        void Check(DeviceProfile? p, string role)
        {
            if (p is null) return;
            var lo = p.Limits.MinFrequencyHz;
            var hi = p.Limits.MaxFrequencyHz;
            if (lo is null && hi is null) return;
            if ((lo is { } l && startHz < l * (1 - 1e-9)) || (hi is { } h && stopHz > h * (1 + 1e-9)))
                problems.Add($"{startHz / 1e6:0.###}–{stopHz / 1e6:0.###} MHz is outside the band of {role} '{p.Name}' " +
                             $"({(lo is { } a ? $"{a / 1e6:0.###}" : "…")}–{(hi is { } b ? $"{b / 1e6:0.###}" : "…")} MHz, from its device profile)");
        }
        Check(AmplifierOf(setup, profiles), "amplifier");
        Check(profiles.GetValueOrDefault(setup.GeneratorProfileId), "generator");
        return problems;
    }

    /// <summary>The amplifier profile that is bound into the signal path of this setup, if there is one.</summary>
    public static DeviceProfile? AmplifierOf(HardwareSetup setup, IReadOnlyDictionary<string, DeviceProfile> profiles) =>
        setup.Elements
            .Where(e => e.Role == PathRole.Amplifier && e.DeviceProfileId is not null)
            .Select(e => profiles.GetValueOrDefault(e.DeviceProfileId!))
            .FirstOrDefault(p => p is not null);

    /// <param name="margins">The margins of the template; null = the tight defaults.</param>
    public Watchdog NewWatchdog(SafetyMargins? margins = null)
    {
        margins ??= new SafetyMargins();
        return new(MaxReflectedW, MaxForwardW, margins.OverExpectationTripDb, margins.UnderExpectationHaltDb);
    }

    public string Describe() => Invariant.Run(() =>
        $"setup '{Setup.Name}' (hash {Setup.ContentHash()}): fwd ch{Setup.ForwardChannel}, refl ch{Setup.ReflectedChannel}, " +
        $"limits from {LimitsSource} — reflected ≤ {MaxReflectedW:F1} W" +
        (MaxForwardW is { } f ? $", forward ≤ {f:F1} W" : ", forward limit unknown"));
}
