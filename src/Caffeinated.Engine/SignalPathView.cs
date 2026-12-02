using Caffeinated.Core;

namespace Caffeinated.Engine;

public enum PathNodeState
{
    /// <summary>Bound to a Physical device profile.</summary>
    Bound,
    /// <summary>Bound to a Virtual (simulated) profile.</summary>
    Virtual,
    /// <summary>The role exists (EMC32 named it) but no Caffeinated EMC profile is bound yet.</summary>
    Unbound,
    /// <summary>Absent on purpose. For example, there is no reflected-power sensor on this bench.</summary>
    NotUsed,
    /// <summary>A named passive part (antenna, cable): Caffeinated EMC does not drive it, so it is not physical and not virtual.</summary>
    Passive,
    /// <summary>Something that a run refuses or that makes a run fail.</summary>
    Problem
}

/// <summary>One box of the signal-path picture.</summary>
public sealed record PathNode(string Caption, string Name, string Detail, PathNodeState State);

/// <summary>One switch symbol: the named path on it, the relays that the path sets, and if it has no problem.</summary>
public sealed record PathSwitch(string PathName, string Relays, PathNodeState State, string Note = "");

/// <summary>
/// A hardware setup as a PICTURE: generator → switch → amplifier → switch → antenna, the forward
/// and reflected taps down to the power meter, the field probe, and the switch unit that routes
/// all of it. This is the Hardware Setup dialog of EMC32, and the immunity team already thinks
/// about a rack in this way. It is pure and has no UI, so that a test can examine it; a WPF control
/// only draws it.
///
/// It is a VIEW, never a second source of truth: all the data here comes from the setup and
/// the device profiles. The same <see cref="SwitchRouteComposer"/> that a run uses composes the
/// route that the view shows. Thus the picture cannot say one thing while the runner does a
/// different thing.
///
/// The view infers the switch path of each link for DISPLAY only, from the naming convention of
/// EMC32 itself ("SOURCE-DESTINATION"). A path that ends in the name of the amplifier feeds it. A
/// path that starts with that name leaves it. A path that ends in the name of the meter plus a
/// channel letter ("DC6180-NRVDA") is the tap of that channel. The view still shows a path that the
/// rules cannot place, in the list under the switch unit. The view never drops it, and the route
/// that a run sends never depends on any of this.
/// </summary>
public sealed class SignalPathView
{
    public required string SetupName { get; init; }
    public required PathNode Generator { get; init; }
    public required PathNode Amplifier { get; init; }
    public required PathNode Antenna { get; init; }
    public required PathNode ForwardMeter { get; init; }
    public required PathNode ReflectedMeter { get; init; }
    public required PathNode Probe { get; init; }
    public required PathNode SwitchUnit { get; init; }

    public PathSwitch? SourceToAmplifier { get; init; }
    public PathSwitch? AmplifierToAntenna { get; init; }
    public PathSwitch? ForwardTap { get; init; }
    public PathSwitch? ReflectedTap { get; init; }

    /// <summary>Routed paths that the naming rules could not assign to a link. They are still part of the route.</summary>
    public IReadOnlyList<PathSwitch> Unplaced { get; init; } = Array.Empty<PathSwitch>();

    /// <summary>Exactly the commands that a run sends at the start, with RF off; empty if the setup is not routed or the route cannot be composed.</summary>
    public string Commands { get; init; } = "";

    /// <summary>Every reason for which a run refuses, in words.</summary>
    public IReadOnlyList<string> Problems { get; init; } = Array.Empty<string>();

    public bool IsRouted { get; init; }

    /// <summary>
    /// An EMC32 import divides one hardware setup into one Caffeinated EMC setup for each band and names them
    /// "IEC 61000-4-3 80M-3GHz [80-1000 MHz]", "… [1000-3000 MHz]". The part before the bracket
    /// makes them one rack; the bracket is the band. A name without a bracket is its own base.
    /// </summary>
    public static string BandBaseName(string setupName)
    {
        var name = setupName.Trim();
        var open = name.LastIndexOf('[');
        return name.EndsWith(']') && open > 0 ? name[..open].TrimEnd() : name;
    }

    /// <summary>The band in the brackets of a setup name ("80-1000 MHz"), or "" if it has none.</summary>
    public static string BandLabel(string setupName)
    {
        var name = setupName.Trim();
        var open = name.LastIndexOf('[');
        return name.EndsWith(']') && open > 0 ? name[(open + 1)..^1].Trim() : "";
    }

    public static SignalPathView Build(HardwareSetup setup, IReadOnlyDictionary<string, DeviceProfile> profiles)
    {
        var problems = new List<string>();
        DeviceProfile? Profile(string? id) => string.IsNullOrEmpty(id) ? null : profiles.GetValueOrDefault(id);
        string Hint(PathRole role) => setup.Elements.FirstOrDefault(e => e.Role == role)?.Name ?? "";
        static PathNodeState StateOf(DeviceProfile p) => p.Mode == DeviceMode.Physical ? PathNodeState.Bound : PathNodeState.Virtual;

        // ── generator ──
        var gen = Profile(setup.GeneratorProfileId);
        var generator = gen is null
            ? new PathNode("GENERATOR", Hint(PathRole.Source) is { Length: > 0 } g ? g : "—", "click to select one", PathNodeState.Unbound)
            : new PathNode("GENERATOR", gen.Name,
                gen.Limits.MaxDriveDbm is { } ceiling ? $"drive ≤ {LinkedPowerEntry.FormatDb(ceiling)} dBm" : "NO drive ceiling",
                gen.Limits.MaxDriveDbm is null && gen.Mode == DeviceMode.Physical ? PathNodeState.Problem : StateOf(gen));
        if (gen is null) problems.Add("No generator bound");

        // ── amplifier ──
        var ampElement = setup.Elements.FirstOrDefault(e => e.Role == PathRole.Amplifier);
        var amp = Profile(ampElement?.DeviceProfileId);
        var ampName = amp?.Name ?? ampElement?.Name ?? "";
        var amplifier = amp is null
            ? new PathNode("AMPLIFIER", ampName.Length > 0 ? ampName : "—", "no power limits until it is bound", PathNodeState.Unbound)
            : new PathNode("AMPLIFIER", amp.Name,
                amp.Limits.MaxForwardPowerW is { } fwdLimit ? $"fwd ≤ {LinkedPowerEntry.Both(fwdLimit)}" : "NO forward limit",
                amp.Limits.MaxForwardPowerW is null && amp.Mode == DeviceMode.Physical ? PathNodeState.Problem : StateOf(amp));

        // ── antenna / transducer: a name, never a driven device ──
        var antennaName = Hint(PathRole.Antenna) is { Length: > 0 } a ? a : Hint(PathRole.Transducer);
        var antenna = new PathNode("ANTENNA", antennaName.Length > 0 ? antennaName : "—", "",
            antennaName.Length > 0 ? PathNodeState.Passive : PathNodeState.NotUsed);

        // ── power meter, forward and reflected ──
        var meter = Profile(setup.PowerMeterProfileId);
        if (meter is null) problems.Add("No power meter bound");
        static string Correction(double db, string table) =>
            db == 0 && table.Length == 0 ? "no correction" : $"{db:0.##} dB" + (table.Length > 0 ? $" + {table}" : "");
        var forwardMeter = meter is null
            ? new PathNode("FORWARD", "—", "click to select a meter", PathNodeState.Unbound)
            : new PathNode("FORWARD", $"{meter.Name} ch {setup.ForwardChannel}",
                // the unit comes first: it is the part that makes a watchdog blind when it is incorrect
                $"reads {meter.MeterChannelUnit(setup.ForwardChannel)} · {Correction(setup.ForwardCorrectionDb, setup.ForwardCorrectionName)}",
                StateOf(meter));
        var reflectedMeter = setup.ReflectedChannel == 0
            ? new PathNode("REFLECTED", "not measured", "no sensor in this path", PathNodeState.NotUsed)
            : meter is null
                ? new PathNode("REFLECTED", "—", "click to select a meter", PathNodeState.Unbound)
                : new PathNode("REFLECTED", $"{meter.Name} ch {setup.ReflectedChannel}",
                    Correction(setup.ReflectedCorrectionDb, setup.ReflectedCorrectionName), StateOf(meter));
        if (setup.ForwardChannel == setup.ReflectedChannel) problems.Add("Forward and reflected channels are the same");

        // ── field probe ──
        var probeProfile = Profile(setup.FieldProbeProfileId);
        var probe = probeProfile is null
            ? new PathNode("FIELD PROBE", "none", "playback runs without a witness", PathNodeState.NotUsed)
            : new PathNode("FIELD PROBE", probeProfile.Name, "witness · V/m at every point", StateOf(probeProfile));

        // ── switch unit and route ──
        var unit = Profile(setup.SwitchUnitProfileId);
        var commands = "";
        var unverified = new List<string>();
        PathNode switchUnit;
        if (unit is null)
        {
            switchUnit = setup.SwitchPaths.Count > 0
                ? new PathNode("SWITCH UNIT", "—", "paths are named but no switch unit is bound", PathNodeState.Problem)
                : new PathNode("SWITCH UNIT", "not routed by Caffeinated EMC", "the rack stays on the path that the last software set", PathNodeState.NotUsed);
            if (setup.SwitchPaths.Count > 0) problems.Add("Switch paths are named but no switch unit is bound");
        }
        else if (unit.SwitchMap is null || unit.SwitchMap.CommandTemplate.Length == 0)
        {
            switchUnit = new PathNode("SWITCH UNIT", unit.Name, "no relay map — apply its device pack", PathNodeState.Problem);
            problems.Add($"'{unit.Name}' has no relay map — apply its device pack in Device List");
        }
        else if (setup.SwitchPaths.Count == 0)
        {
            switchUnit = new PathNode("SWITCH UNIT", unit.Name, "bound, but no paths named for this band", PathNodeState.Problem);
            problems.Add($"Switch unit '{unit.Name}' is bound but no paths are named");
        }
        else
        {
            var afterInit = unit.SwitchMap.InitCommands.Select(unit.SwitchMap.TryParse).Where(p => p is not null)
                .GroupBy(p => p!.Value.Register, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(grp => grp.Key, grp => grp.Last()!.Value.Value, StringComparer.OrdinalIgnoreCase);
            var route = SwitchRouteComposer.Compose(unit.SwitchMap, setup.SwitchPaths, afterInit, runStart: true);
            problems.AddRange(route.Errors);
            if (unit.TouchesHardware && route.UnverifiedMoves.Count > 0)
            {
                unverified.AddRange(route.UnverifiedMoves);
                problems.Add($"The route would move unverified relay(s) {string.Join(", ", route.UnverifiedMoves)} — a real run refuses this");
            }
            // the view shows bytes only for a route that a run really sends: never adjacent to a refusal
            commands = route.IsSendable && unverified.Count == 0 ? string.Join(" ", route.Commands) : "";
            switchUnit = new PathNode("SWITCH UNIT", unit.Name,
                route.IsSendable && unverified.Count == 0 ? $"{setup.SwitchPaths.Count} path(s), set with RF off at the start of the run and at each band change" : "route cannot be set",
                route.IsSendable && unverified.Count == 0 ? StateOf(unit) : PathNodeState.Problem);
        }

        // ── which path sits on which link (display only) ──
        PathSwitch Describe(string name)
        {
            var defined = unit?.SwitchMap?.Paths.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (defined is null) return new PathSwitch(name, "", PathNodeState.Problem, unit is null ? "no switch unit" : "not defined on this unit");
            var relays = string.Join(" ", defined.States.Select(kv => $"{kv.Key}_{kv.Value}"));
            var moves = defined.States.Keys.Where(k => unverified.Contains(k, StringComparer.OrdinalIgnoreCase)).ToList();
            return moves.Count > 0
                ? new PathSwitch(defined.Name, relays, PathNodeState.Problem, $"unverified: {string.Join(", ", moves)}")
                : new PathSwitch(defined.Name, relays, unit!.Mode == DeviceMode.Physical ? PathNodeState.Bound : PathNodeState.Virtual);
        }

        // EMC32 names a path SOURCE-DESTINATION ("SMLnew-150W1000M3", "DC6180-NRVDA"). A Caffeinated EMC
        // profile rarely has exactly the name that EMC32 gave the device ("AR 150W1000M3"). Thus a device
        // matches its profile name, its model, its imported role name, and any word of those.
        static List<string> Aliases(params string?[] names) => names
            .Where(n => !string.IsNullOrWhiteSpace(n))
            .SelectMany(n => new[] { n!.Trim() }.Concat(n!.Split(' ', StringSplitOptions.RemoveEmptyEntries).Where(word => word.Length >= 4)))
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var ampAliases = Aliases(amp?.Name, amp?.Model, ampElement?.Name);
        var meterAliases = Aliases(meter?.Name, meter?.Model);

        bool Feeds(string path, List<string> device) => device.Any(d => path.EndsWith("-" + d, StringComparison.OrdinalIgnoreCase));
        bool Leaves(string path, List<string> device) => device.Any(d => path.StartsWith(d + "-", StringComparison.OrdinalIgnoreCase));
        // "…-NRVDA" is channel A of the meter: EMC32 gives letters to the channels that Caffeinated EMC numbers
        bool TapsTo(string path, int channel) => channel is >= 1 and <= 26 &&
            meterAliases.Any(m => path.EndsWith("-" + m + (char)('A' + channel - 1), StringComparison.OrdinalIgnoreCase));
        bool Is(string a, string b) => a.Length > 0 && a.Equals(b, StringComparison.OrdinalIgnoreCase);

        // a link that the operator placed manually (a click on the picture) comes first; the naming
        // convention places the others
        var placed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        PathSwitch? Placed(string link)
        {
            if (!setup.SwitchPathLinks.TryGetValue(link, out var wanted)) return null;
            var actual = setup.SwitchPaths.FirstOrDefault(p => p.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (actual is null || !placed.Add(actual)) return null;
            return Describe(actual);
        }
        var sourceToAmp = Placed(SwitchLink.SourceToAmplifier);
        var ampToAntenna = Placed(SwitchLink.AmplifierToAntenna);
        var forwardTap = Placed(SwitchLink.ForwardTap);
        var reflectedTap = Placed(SwitchLink.ReflectedTap);
        var unplaced = new List<PathSwitch>();
        foreach (var name in setup.SwitchPaths)
        {
            if (placed.Contains(name)) continue;
            var sw = Describe(name);
            // taps come before the antenna link: a coupler that is built into the amplifier gives a
            // tap path that also STARTS with the name of the amplifier
            if (forwardTap is null && (Is(name, setup.ForwardCorrectionName) || TapsTo(name, setup.ForwardChannel))) forwardTap = sw;
            else if (reflectedTap is null && (Is(name, setup.ReflectedCorrectionName) || TapsTo(name, setup.ReflectedChannel))) reflectedTap = sw;
            else if (sourceToAmp is null && Feeds(name, ampAliases)) sourceToAmp = sw;
            else if (ampToAntenna is null && Leaves(name, ampAliases)) ampToAntenna = sw;
            else unplaced.Add(sw);
        }

        return new SignalPathView
        {
            SetupName = setup.Name,
            Generator = generator, Amplifier = amplifier, Antenna = antenna,
            ForwardMeter = forwardMeter, ReflectedMeter = reflectedMeter, Probe = probe, SwitchUnit = switchUnit,
            SourceToAmplifier = sourceToAmp, AmplifierToAntenna = ampToAntenna,
            ForwardTap = forwardTap, ReflectedTap = reflectedTap,
            Unplaced = unplaced, Commands = commands, Problems = problems,
            IsRouted = setup.IsRouted
        };
    }
}
