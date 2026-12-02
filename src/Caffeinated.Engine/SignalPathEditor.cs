using Caffeinated.Core;

namespace Caffeinated.Engine;

/// <summary>A part of the signal-path picture that the operator can click: a box, or one of the four switched links.</summary>
public enum SignalPathPart
{
    Generator, Amplifier, Antenna, Probe, ForwardMeter, ReflectedMeter, SwitchUnit,
    SourceToAmplifier, AmplifierToAntenna, ForwardTap, ReflectedTap
}

public enum PathChoiceKind
{
    /// <summary>Bind the role of the part to the device profile in Value.</summary>
    BindDevice,
    /// <summary>The role is empty (no amplifier, no probe, not routed).</summary>
    Unbind,
    /// <summary>The meter channel is in Value; "0" is "not measured" on the reflected side.</summary>
    SetChannel,
    /// <summary>Put the path of the switch unit that Value names on this link.</summary>
    AssignPath,
    /// <summary>Remove the path from this link and from the route.</summary>
    ClearPath,
    /// <summary>Open the path editor of the switch unit (the UI does this).</summary>
    DefinePath,
    /// <summary>Make a new device of the class in Value and go to it (the UI does this).</summary>
    NewDevice,
    /// <summary>Ask for a name (the UI does this); Value is the current name.</summary>
    Rename,
    /// <summary>A line of explanation. It never has an action.</summary>
    Note,
    Separator
}

/// <summary>One entry of the menu that opens when the operator clicks a part of the picture.</summary>
public sealed record PathChoice(PathChoiceKind Kind, string Label, string Value = "", bool IsCurrent = false, bool IsEnabled = true)
{
    public static readonly PathChoice Separator = new(PathChoiceKind.Separator, "");
}

/// <summary>
/// The things that a click on the signal-path picture can do, and their effect on the setup. It is
/// pure and has no UI: the menu is a list of <see cref="PathChoice"/>. When the program applies a
/// choice, it edits the <see cref="HardwareSetup"/> exactly as the form below the picture does: the
/// same fields, no second source of truth. When a path goes on a link, the program records it in
/// <see cref="HardwareSetup.SwitchPathLinks"/>. Thus a path with a name that does not obey the
/// SOURCE-DESTINATION convention of EMC32 still goes where the operator put it.
/// </summary>
public static class SignalPathEditor
{
    public static bool IsLink(SignalPathPart part) => part is SignalPathPart.SourceToAmplifier or SignalPathPart.AmplifierToAntenna
        or SignalPathPart.ForwardTap or SignalPathPart.ReflectedTap;

    public static string LinkId(SignalPathPart part) => part switch
    {
        SignalPathPart.SourceToAmplifier => SwitchLink.SourceToAmplifier,
        SignalPathPart.AmplifierToAntenna => SwitchLink.AmplifierToAntenna,
        SignalPathPart.ForwardTap => SwitchLink.ForwardTap,
        SignalPathPart.ReflectedTap => SwitchLink.ReflectedTap,
        _ => throw new ArgumentException($"{part} is not a switched link", nameof(part))
    };

    /// <summary>The device class that a box binds, or null for the antenna and the links.</summary>
    public static DeviceClass? ClassOf(SignalPathPart part) => part switch
    {
        SignalPathPart.Generator => DeviceClass.Generator,
        SignalPathPart.Amplifier => DeviceClass.Amplifier,
        SignalPathPart.Probe => DeviceClass.FieldProbe,
        SignalPathPart.ForwardMeter or SignalPathPart.ReflectedMeter => DeviceClass.PowerMeter,
        SignalPathPart.SwitchUnit => DeviceClass.SwitchUnit,
        _ => null
    };

    public static PathSwitch? OnLink(SignalPathView view, SignalPathPart part) => part switch
    {
        SignalPathPart.SourceToAmplifier => view.SourceToAmplifier,
        SignalPathPart.AmplifierToAntenna => view.AmplifierToAntenna,
        SignalPathPart.ForwardTap => view.ForwardTap,
        SignalPathPart.ReflectedTap => view.ReflectedTap,
        _ => null
    };

    public static string AntennaName(HardwareSetup setup) =>
        setup.Elements.FirstOrDefault(e => e.Role == PathRole.Antenna)?.Name
        ?? setup.Elements.FirstOrDefault(e => e.Role == PathRole.Transducer)?.Name ?? "";

    public static string? AmplifierId(HardwareSetup setup) =>
        setup.Elements.FirstOrDefault(e => e.Role == PathRole.Amplifier)?.DeviceProfileId;

    public static IReadOnlyList<PathChoice> ChoicesFor(HardwareSetup setup, IReadOnlyCollection<DeviceProfile> profiles, SignalPathPart part)
    {
        var list = new List<PathChoice>();
        switch (part)
        {
            case SignalPathPart.Generator:
                Devices(list, profiles, DeviceClass.Generator, setup.GeneratorProfileId, "generator");
                break;
            case SignalPathPart.ForwardMeter:
            case SignalPathPart.ReflectedMeter:
                Devices(list, profiles, DeviceClass.PowerMeter, setup.PowerMeterProfileId, "power meter");
                list.Add(PathChoice.Separator);
                var meter = profiles.FirstOrDefault(p => p.Id == setup.PowerMeterProfileId);
                var current = part == SignalPathPart.ForwardMeter ? setup.ForwardChannel : setup.ReflectedChannel;
                for (var ch = 1; ch <= 4; ch++)
                    list.Add(new PathChoice(PathChoiceKind.SetChannel,
                        $"Channel {ch}" + (meter is null ? "" : $"  ·  reads {meter.MeterChannelUnit(ch)}"),
                        ch.ToString(), IsCurrent: ch == current));
                if (part == SignalPathPart.ReflectedMeter)
                    list.Add(new PathChoice(PathChoiceKind.SetChannel, "Not measured — no reflected sensor on this bench", "0", IsCurrent: current == 0));
                break;
            case SignalPathPart.Amplifier:
                Devices(list, profiles, DeviceClass.Amplifier, AmplifierId(setup), "amplifier", "No amplifier in this path");
                break;
            case SignalPathPart.Probe:
                Devices(list, profiles, DeviceClass.FieldProbe, setup.FieldProbeProfileId, "field probe", "No field probe — playback runs without a witness");
                break;
            case SignalPathPart.Antenna:
                list.Add(new PathChoice(PathChoiceKind.Rename, "Name the antenna…", AntennaName(setup)));
                break;
            case SignalPathPart.SwitchUnit:
                Devices(list, profiles, DeviceClass.SwitchUnit, setup.SwitchUnitProfileId, "switch unit", "Not routed by Caffeinated EMC — you connect the rack cables manually");
                if (!string.IsNullOrEmpty(setup.SwitchUnitProfileId))
                {
                    list.Add(PathChoice.Separator);
                    list.Add(new PathChoice(PathChoiceKind.DefinePath, "Edit its paths and relays…"));
                }
                break;
            default:
                LinkChoices(list, setup, profiles, part);
                break;
        }
        return list;
    }

    private static void Devices(List<PathChoice> list, IReadOnlyCollection<DeviceProfile> profiles, DeviceClass cls,
        string? currentId, string word, string? unbindLabel = null)
    {
        var options = profiles.Where(p => p.Class == cls).OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase).ToList();
        foreach (var p in options)
            list.Add(new PathChoice(PathChoiceKind.BindDevice,
                $"{p.Name}  ·  {(p.Mode == DeviceMode.Physical ? "physical" : "virtual")}", p.Id, IsCurrent: p.Id == currentId));
        if (options.Count == 0)
            list.Add(new PathChoice(PathChoiceKind.Note, $"No {word} profiles yet", IsEnabled: false));
        if (unbindLabel is not null)
            list.Add(new PathChoice(PathChoiceKind.Unbind, unbindLabel, IsCurrent: string.IsNullOrEmpty(currentId)));
        list.Add(PathChoice.Separator);
        var article = "aeiou".Contains(char.ToLowerInvariant(word[0])) ? "an" : "a";
        list.Add(new PathChoice(PathChoiceKind.NewDevice, $"Add {article} {word} in Device List…", cls.ToString()));
    }

    private static void LinkChoices(List<PathChoice> list, HardwareSetup setup, IReadOnlyCollection<DeviceProfile> profiles, SignalPathPart part)
    {
        var unit = profiles.FirstOrDefault(p => p.Id == setup.SwitchUnitProfileId);
        if (unit is null)
        {
            list.Add(new PathChoice(PathChoiceKind.Note, "Bind a switch unit first — click the SWITCH UNIT box", IsEnabled: false));
            return;
        }
        if (unit.SwitchMap is null || unit.SwitchMap.CommandTemplate.Length == 0)
        {
            list.Add(new PathChoice(PathChoiceKind.Note, $"'{unit.Name}' has no relay map — apply its device pack in Device List", IsEnabled: false));
            return;
        }
        var here = OnLink(SignalPathView.Build(setup, Lookup(profiles)), part)?.PathName;
        foreach (var p in unit.SwitchMap.Paths.OrderBy(p => p.Name, StringComparer.OrdinalIgnoreCase))
            list.Add(new PathChoice(PathChoiceKind.AssignPath,
                $"{p.Name}   {string.Join(' ', p.States.Select(kv => $"{kv.Key}_{kv.Value}"))}", p.Name,
                IsCurrent: p.Name.Equals(here, StringComparison.OrdinalIgnoreCase)));
        if (unit.SwitchMap.Paths.Count == 0)
            list.Add(new PathChoice(PathChoiceKind.Note, $"No paths defined on '{unit.Name}' yet", IsEnabled: false));
        list.Add(PathChoice.Separator);
        list.Add(new PathChoice(PathChoiceKind.ClearPath, "No switch on this link", IsCurrent: here is null, IsEnabled: here is not null));
        list.Add(new PathChoice(PathChoiceKind.DefinePath, here is null ? "Define a new path…" : $"Edit '{here}' or define a new path…", here ?? ""));
    }

    /// <summary>Applies a choice that the engine can apply itself; DefinePath, NewDevice and Note belong to the UI.</summary>
    public static void Apply(HardwareSetup setup, IReadOnlyCollection<DeviceProfile> profiles, SignalPathPart part, PathChoice choice)
    {
        switch (choice.Kind)
        {
            case PathChoiceKind.BindDevice: Bind(setup, profiles, part, choice.Value); break;
            case PathChoiceKind.Unbind: Bind(setup, profiles, part, null); break;
            case PathChoiceKind.SetChannel:
                var channel = int.Parse(choice.Value);
                if (part == SignalPathPart.ForwardMeter) setup.ForwardChannel = channel;
                else if (part == SignalPathPart.ReflectedMeter) setup.ReflectedChannel = channel;
                break;
            case PathChoiceKind.AssignPath: AssignPath(setup, profiles, part, choice.Value); break;
            case PathChoiceKind.ClearPath: ClearPath(setup, profiles, part); break;
            case PathChoiceKind.Rename: if (part == SignalPathPart.Antenna) SetAntennaName(setup, choice.Value); break;
        }
    }

    public static void Bind(HardwareSetup setup, IReadOnlyCollection<DeviceProfile> profiles, SignalPathPart part, string? profileId)
    {
        var id = string.IsNullOrEmpty(profileId) ? null : profileId;
        switch (part)
        {
            case SignalPathPart.Generator: setup.GeneratorProfileId = id ?? ""; break;
            case SignalPathPart.ForwardMeter:
            case SignalPathPart.ReflectedMeter: setup.PowerMeterProfileId = id ?? ""; break;
            case SignalPathPart.Probe: setup.FieldProbeProfileId = id; break;
            case SignalPathPart.Amplifier:
                var element = setup.Elements.FirstOrDefault(e => e.Role == PathRole.Amplifier);
                if (element is null)
                {
                    if (id is null) return;
                    element = new PathElement { Role = PathRole.Amplifier, Name = profiles.FirstOrDefault(p => p.Id == id)?.Name ?? "Amplifier" };
                    setup.Elements.Add(element);
                }
                element.DeviceProfileId = id;
                break;
            case SignalPathPart.SwitchUnit:
                // the paths of a different unit mean nothing on this unit; no unit means no route at all
                if (!string.Equals(setup.SwitchUnitProfileId, id, StringComparison.Ordinal))
                {
                    setup.SwitchPaths.Clear();
                    setup.SwitchPathLinks.Clear();
                }
                setup.SwitchUnitProfileId = id;
                break;
        }
    }

    public static void SetAntennaName(HardwareSetup setup, string name)
    {
        var element = setup.Elements.FirstOrDefault(e => e.Role == PathRole.Antenna)
                      ?? setup.Elements.FirstOrDefault(e => e.Role == PathRole.Transducer);
        if (element is null)
        {
            if (string.IsNullOrWhiteSpace(name)) return;
            setup.Elements.Add(new PathElement { Role = PathRole.Antenna, Name = name.Trim() });
        }
        else element.Name = name.Trim();
    }

    /// <summary>Puts the path of the unit on this link: the path that was here goes out of the route, and a path is on one link only.</summary>
    public static void AssignPath(HardwareSetup setup, IReadOnlyCollection<DeviceProfile> profiles, SignalPathPart part, string name)
    {
        var link = LinkId(part);
        var before = OnLink(SignalPathView.Build(setup, Lookup(profiles)), part)?.PathName;
        if (before is not null && !before.Equals(name, StringComparison.OrdinalIgnoreCase))
            RemoveFromRoute(setup, before, exceptLink: link);
        foreach (var other in setup.SwitchPathLinks.Where(kv => kv.Value.Equals(name, StringComparison.OrdinalIgnoreCase) && kv.Key != link).Select(kv => kv.Key).ToList())
            setup.SwitchPathLinks.Remove(other);
        if (!setup.SwitchPaths.Any(p => p.Equals(name, StringComparison.OrdinalIgnoreCase)))
            setup.SwitchPaths.Add(name);
        setup.SwitchPathLinks[link] = name;
    }

    public static void ClearPath(HardwareSetup setup, IReadOnlyCollection<DeviceProfile> profiles, SignalPathPart part)
    {
        var link = LinkId(part);
        var before = OnLink(SignalPathView.Build(setup, Lookup(profiles)), part)?.PathName;
        setup.SwitchPathLinks.Remove(link);
        if (before is not null) RemoveFromRoute(setup, before, exceptLink: null);
    }

    private static void RemoveFromRoute(HardwareSetup setup, string name, string? exceptLink)
    {
        // the path is still on a different link, placed there manually: it stays in the route
        if (setup.SwitchPathLinks.Any(kv => kv.Value.Equals(name, StringComparison.OrdinalIgnoreCase) && kv.Key != exceptLink)) return;
        setup.SwitchPaths.RemoveAll(p => p.Equals(name, StringComparison.OrdinalIgnoreCase));
        foreach (var key in setup.SwitchPathLinks.Where(kv => kv.Value.Equals(name, StringComparison.OrdinalIgnoreCase)).Select(kv => kv.Key).ToList())
            setup.SwitchPathLinks.Remove(key);
    }

    private static Dictionary<string, DeviceProfile> Lookup(IReadOnlyCollection<DeviceProfile> profiles) =>
        profiles.GroupBy(p => p.Id).ToDictionary(g => g.Key, g => g.First());
}
