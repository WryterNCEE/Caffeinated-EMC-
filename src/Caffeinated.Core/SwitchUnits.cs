using System.Globalization;
using System.Text.RegularExpressions;

namespace Caffeinated.Core;

/// <summary>
/// One relay of a register-mapped switch unit. The TS-RSP on this bench is an R&amp;S IEC-TTL
/// interface: relays are bits in 8-bit output registers (decoded 2026-09-21 from an NI I/O
/// Trace capture of EMC32 — register 0x95 bit n-1 is relay Kn).
/// </summary>
public sealed class SwitchRelay
{
    public string Name { get; set; } = "";

    /// <summary>Register address as it appears on the wire, two hex digits ("95").</summary>
    public string Register { get; set; } = "";

    public int Bit { get; set; }

    /// <summary>
    /// True only if a capture (or the interface description of the vendor) proved the register
    /// and bit of this relay. A Physical switch unit refuses to move an unverified relay: a guessed
    /// bit on a rack that routes a 150 W amplifier is not an acceptable guess.
    /// </summary>
    public bool Verified { get; set; }
}

/// <summary>
/// A named route through the switch unit, in EMC32's own vocabulary: relay → state token.
/// "NO"/"NC" for changeover relays, "1"/"2" for transfer switches. "NC" and "1" are the rest
/// state (bit clear, de-energized); "NO" and "2" set the bit.
/// </summary>
public sealed class SwitchPath
{
    public string Name { get; set; } = "";
    public Dictionary<string, string> States { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Parses EMC32's PathCmd form: "K1_NC K2_NO", "K11_1 K12_1 K13_1".</summary>
    public static SwitchPath Parse(string name, string pathCmd)
    {
        var path = new SwitchPath { Name = name.Trim() };
        // DeviceList fields end in U+007F (emc32-format-notes) — treat it as whitespace
        foreach (var token in pathCmd.Split(new[] { ' ', '\t', '' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var sep = token.LastIndexOf('_');
            if (sep <= 0 || sep == token.Length - 1)
                throw new FormatException($"Switch path '{name}': '{token}' is not RELAY_STATE");
            path.States[token[..sep]] = token[(sep + 1)..].ToUpperInvariant();
        }
        return path;
    }

    /// <summary>True = bit set, false = rest state; null = a token this model does not know.</summary>
    public static bool? BitFor(string stateToken) => stateToken.ToUpperInvariant() switch
    {
        "NO" or "2" => true,
        "NC" or "1" => false,
        _ => null
    };
}

/// <summary>
/// The special properties of a switch unit as data (quirks-as-data, §8.2): the wire command template,
/// the commands that the vendor software sends at device init and at run start, the relay-to-bit map
/// and the named paths. It is on the device profile and is supplied in a device pack.
/// </summary>
public sealed class SwitchUnitMap
{
    /// <summary>{data} and {reg} are two uppercase hex digits each. TS-RSP: "WD{data}{reg}10".</summary>
    public string CommandTemplate { get; set; } = "";

    /// <summary>Sent one time at connect, verbatim. After that, every mapped register is known to be zero.</summary>
    public List<string> InitCommands { get; set; } = new();

    /// <summary>Sent verbatim before the paths when a run starts (EMC32 sets 0x92–0x94 to zero again there).</summary>
    public List<string> RunStartCommands { get; set; } = new();

    /// <summary>The pause after every write. EMC32 waits 120–190 ms; it is necessary for the relays, not for the bus.</summary>
    public int InterWriteDelayMs { get; set; } = 150;

    public List<SwitchRelay> Relays { get; set; } = new();
    public List<SwitchPath> Paths { get; set; } = new();

    public string Format(string register, int value)
    {
        // a value of more than 0xFF formats as three digits, and a malformed register formats as
        // anything. Each of them puts a command of the incorrect length on the wire, and the register
        // tracking silently loses the state that it describes
        if (value is < 0 or > 0xFF)
            throw new InvalidOperationException($"switch map: register value {value} is not a byte");
        if (!IsRegister(register))
            throw new InvalidOperationException($"switch map: register '{register}' is not two hex digits");
        return CommandTemplate.Replace("{data}", value.ToString("X2", CultureInfo.InvariantCulture))
                              .Replace("{reg}", register.ToUpperInvariant());
    }

    public static bool IsRegister(string register) => Regex.IsMatch(register ?? "", "^[0-9A-Fa-f]{2}$");

    /// <summary>The problems of the relay map, in words; empty if every relay is a bit 0–7 of a two-digit register.</summary>
    public IReadOnlyList<string> Problems() =>
        Relays.Where(r => r.Bit is < 0 or > 7 || !IsRegister(r.Register))
              .Select(r => $"relay {r.Name}: register '{r.Register}' bit {r.Bit} (two hex digits and a bit 0–7 are necessary)")
              .ToList();

    /// <summary>Reads a command built from the template back into (register, value); null if it is not one.</summary>
    public (string Register, int Value)? TryParse(string command)
    {
        if (CommandTemplate.Length == 0) return null;
        var pattern = "^" + Regex.Escape(CommandTemplate)
            .Replace(Regex.Escape("{data}"), "(?<data>[0-9A-Fa-f]{2})")
            .Replace(Regex.Escape("{reg}"), "(?<reg>[0-9A-Fa-f]{2})") + "$";
        var m = Regex.Match(command.Trim(), pattern);
        return m.Success
            ? (m.Groups["reg"].Value.ToUpperInvariant(), int.Parse(m.Groups["data"].Value, NumberStyles.HexNumber, CultureInfo.InvariantCulture))
            : null;
    }

    public SwitchUnitMap Clone() => new()
    {
        CommandTemplate = CommandTemplate,
        InitCommands = new List<string>(InitCommands),
        RunStartCommands = new List<string>(RunStartCommands),
        InterWriteDelayMs = InterWriteDelayMs,
        Relays = Relays.Select(r => new SwitchRelay { Name = r.Name, Register = r.Register, Bit = r.Bit, Verified = r.Verified }).ToList(),
        Paths = Paths.Select(p => new SwitchPath { Name = p.Name, States = new Dictionary<string, string>(p.States, StringComparer.OrdinalIgnoreCase) }).ToList()
    };
}

/// <summary>The effect that a route will have when it is set, computed before the program sends one byte.</summary>
public sealed class SwitchRoutePlan
{
    /// <summary>Wire commands in send order.</summary>
    public List<string> Commands { get; } = new();

    /// <summary>Register values after the last command (register hex → byte).</summary>
    public Dictionary<string, int> Registers { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Not empty = the program must not send anything.</summary>
    public List<string> Errors { get; } = new();

    /// <summary>Unverified relays that this route will actually MOVE (a Physical unit refuses these).</summary>
    public List<string> UnverifiedMoves { get; } = new();

    /// <summary>Relays that the map cannot place and that are necessary only in their rest state. That is true after init, and thus it is assumed.</summary>
    public List<string> Assumptions { get; } = new();

    public bool IsSendable => Errors.Count == 0;
}

/// <summary>
/// Changes named paths into wire commands in the same way as EMC32 (verified byte-for-byte against
/// the 2026-09-21 capture): paths are applied in the given order, each path writes again only the
/// registers that it changes, one write for each changed register. Relays that a path does not
/// include keep their state. That is how four independent paths share register 0x95.
/// </summary>
public static class SwitchRouteComposer
{
    public static SwitchRoutePlan Compose(
        SwitchUnitMap map,
        IEnumerable<string> pathNames,
        IReadOnlyDictionary<string, int> currentRegisters,
        bool runStart)
    {
        var plan = new SwitchRoutePlan();
        foreach (var (reg, value) in currentRegisters) plan.Registers[reg] = value;

        if (runStart)
        {
            foreach (var cmd in map.RunStartCommands)
            {
                plan.Commands.Add(cmd);
                if (map.TryParse(cmd) is { } parsed) plan.Registers[parsed.Register] = parsed.Value;
            }
        }

        var relays = map.Relays.ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var claimed = new Dictionary<string, (string Token, string Path)>(StringComparer.OrdinalIgnoreCase);

        foreach (var name in pathNames)
        {
            var path = map.Paths.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
            if (path is null)
            {
                plan.Errors.Add($"Switch path '{name}' is not defined on this switch unit");
                continue;
            }

            var touched = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var (relayName, token) in path.States)
            {
                if (claimed.TryGetValue(relayName, out var prior) && prior.Token != token)
                {
                    plan.Errors.Add($"Paths '{prior.Path}' and '{path.Name}' use relay {relayName} in different states " +
                                    $"({prior.Token} and {token}). They cannot be active at the same time.");
                    continue;
                }
                claimed[relayName] = (token, path.Name);

                if (SwitchPath.BitFor(token) is not { } set)
                {
                    plan.Errors.Add($"Path '{path.Name}': relay {relayName} has unknown state '{token}' (use NO/NC or 1/2)");
                    continue;
                }

                if (!relays.TryGetValue(relayName, out var relay))
                {
                    // the map cannot place this relay. Init puts the relay in its rest state, and thus the
                    // program can assume that state. For any other state, a write is necessary that no person can form
                    if (set) plan.Errors.Add($"Path '{path.Name}' must have relay {relayName} as {token}, but the register and bit of the relay " +
                                             "are not known. First capture the commands that the vendor software sends when it sets this path");
                    else if (!plan.Assumptions.Contains(relayName)) plan.Assumptions.Add(relayName);
                    continue;
                }

                var reg = relay.Register.ToUpperInvariant();
                var before = touched.TryGetValue(reg, out var t) ? t : plan.Registers.GetValueOrDefault(reg);
                var after = set ? before | (1 << relay.Bit) : before & ~(1 << relay.Bit);
                if (after != before && !relay.Verified && !plan.UnverifiedMoves.Contains(relayName))
                    plan.UnverifiedMoves.Add(relayName);
                touched[reg] = after;
            }

            foreach (var (reg, value) in touched.OrderByDescending(kv => kv.Key, StringComparer.OrdinalIgnoreCase))
            {
                if (plan.Registers.GetValueOrDefault(reg) == value && plan.Registers.ContainsKey(reg)) continue;
                plan.Commands.Add(map.Format(reg, value));
                plan.Registers[reg] = value;
            }
        }

        if (plan.Errors.Count > 0) plan.Commands.Clear();
        return plan;
    }
}
