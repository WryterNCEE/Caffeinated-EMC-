using System.Text.RegularExpressions;
using Caffeinated.Drivers.Sunol;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Drivers;

/// <summary>The function, in the emissions set-up, of an instrument that was found on the bus.</summary>
public enum EmissionsRole { None, Receiver, Tower, Turntable }

/// <summary>One instrument that a scan found, and the role that Caffeinated EMC suggests for it (only a suggestion: the operator selects).</summary>
public sealed record EmissionsCandidate(ScanHit Hit, string What, EmissionsRole Suggested);

/// <summary>
/// Names what a bus scan found for the emissions chamber: the Keysight MXE receiver and the two channels of the
/// Sunol SC99V. All of it is read-only: identity replies and, for a Sunol channel whose address does not say which
/// channel it is, one "P?" (a mnemonic alone is a read, manual p.14). Only the tower has an antenna that can answer
/// it (p.23).
/// </summary>
public static class EmissionsInstruments
{
    /// <summary>TDK's addresses for the controller of the chamber (its .set state files): tower GPIB 22, turntable GPIB 9.</summary>
    public const int TdkTowerGpib = 22, TdkTurntableGpib = 9;

    public static bool IsMxe(string? idn) => idn is not null && idn.Contains("N9038", StringComparison.OrdinalIgnoreCase);

    /// <summary>A Sunol Sciences controller: "SC,&lt;model&gt;,…" (the example of the SC110V manual is "SC,104V,0,02").</summary>
    public static bool IsSunol(string? idn) => idn is not null && Regex.IsMatch(idn.Trim(), @"^SC\s*,", RegexOptions.IgnoreCase);

    /// <summary>
    /// What the identity of a Sunol channel says that it drives: its third field is "A" on the lab's turntable (azimuth)
    /// and "L" on both masts (lift). Any other value (the "SC,104V,0,02" of the manual) says nothing (None).
    /// </summary>
    public static EmissionsRole SunolKind(string? idn)
    {
        if (!IsSunol(idn)) return EmissionsRole.None;
        var fields = idn!.Split(',', StringSplitOptions.TrimEntries);
        return fields.Length >= 3 ? fields[2].ToUpperInvariant() switch { "A" => EmissionsRole.Turntable, "L" => EmissionsRole.Tower, _ => EmissionsRole.None } : EmissionsRole.None;
    }

    /// <summary>The GPIB primary address in a resource ("visa://GPIB0::22::INSTR" → 22); null for anything else.</summary>
    public static int? GpibAddress(string uri)
    {
        var m = Regex.Match(uri, @"GPIB\d*::(\d+)", RegexOptions.IgnoreCase);
        return m.Success ? int.Parse(m.Groups[1].Value) : null;
    }

    /// <summary>
    /// Names each hit and suggests a role. The first MXE is the receiver. A Sunol channel at TDK's GPIB 22 or 9 is
    /// a tower or the turntable. Any other Sunol channel is asked P? (<paramref name="answersPolarization"/>):
    /// a tower answers, a turntable has no antenna. A station can have several masts (the lab's controller has two,
    /// GPIB 22 and 30) and turntables: every Sunol channel gets its role, and the station names each one.
    /// </summary>
    public static List<EmissionsCandidate> Suggest(IReadOnlyList<ScanHit> hits, Func<ScanHit, bool?> answersPolarization)
    {
        // the receiver is on several resources (GPIB, LAN inst0, LAN hislip0): the LAN VXI-11 resource is first (the form
        // of the docs and of the lab's radio tool), then GPIB, and HiSLIP is last
        static int Preference(ScanHit h) =>
            h.TransportUri.Contains("::inst0::", StringComparison.OrdinalIgnoreCase) ? 0
            : h.TransportUri.Contains("hislip", StringComparison.OrdinalIgnoreCase) ? 2 : 1;
        var receiver = hits.Where(h => IsMxe(h.Idn)).OrderBy(Preference).FirstOrDefault();
        var result = new List<EmissionsCandidate>();
        foreach (var hit in hits)
        {
            if (IsMxe(hit.Idn))
            {
                result.Add(new EmissionsCandidate(hit, "Keysight MXE EMI receiver", ReferenceEquals(hit, receiver) ? EmissionsRole.Receiver : EmissionsRole.None));
                continue;
            }
            // NI MAX knows the MXE by its network name (K-N9038A-…): the list says so, although the MXE does not answer from here
            if (!hit.Identified && hit.TransportUri.Contains("N9038", StringComparison.OrdinalIgnoreCase))
            {
                result.Add(new EmissionsCandidate(hit, $"the MXE by its network name. It does not answer at this time ({hit.Note})", EmissionsRole.None));
                continue;
            }
            if (IsSunol(hit.Idn))
            {
                // the identity says which channel it is: the lab's controller answers "SC,110V,A,06" on the turntable and
                // "SC,110V,L,09" on both masts (2026-10-21): A for azimuth, L for lift. Then TDK's addresses decide, then
                // P? (a mast answers)
                var (role, why) = SunolKind(hit.Idn) switch
                {
                    EmissionsRole.Tower => (EmissionsRole.Tower, "its identity says L: a mast"),
                    EmissionsRole.Turntable => (EmissionsRole.Turntable, "its identity says A: a turntable"),
                    _ => GpibAddress(hit.TransportUri) switch
                    {
                        TdkTowerGpib => (EmissionsRole.Tower, "TDK's address"),
                        TdkTurntableGpib => (EmissionsRole.Turntable, "TDK's address"),
                        _ => answersPolarization(hit) switch
                        {
                            true => (EmissionsRole.Tower, "answers P?: a mast"),
                            false => (EmissionsRole.Turntable, "does not answer P?: a turntable"),
                            _ => (EmissionsRole.None, "the program could not send P?")
                        }
                    }
                };
                result.Add(new EmissionsCandidate(hit, $"Sunol positioner channel ({why})", role));
                continue;
            }
            result.Add(new EmissionsCandidate(hit, hit.Identified ? "not part of the emissions set-up" : hit.Note, EmissionsRole.None));
        }
        return result;
    }

    /// <summary>A name for a positioner channel until the station gives it one: "Mast GPIB 22", "Turntable GPIB 9".</summary>
    public static string DefaultName(EmissionsRole role, string uri)
    {
        var what = role == EmissionsRole.Turntable ? "Turntable" : "Mast";
        if (GpibAddress(uri) is { } n) return $"{what} GPIB {n}";
        var tail = uri.Contains("://", StringComparison.Ordinal) ? uri[(uri.IndexOf("://", StringComparison.Ordinal) + 3)..] : uri;
        return $"{what} {tail}";
    }

    /// <summary>
    /// If a Sunol channel answers P? (0 or 1): true = a tower, false = it does not answer (a turntable), null = the
    /// channel could not be opened. Reads *ESR? afterwards, so that the command error that a turntable causes does not
    /// stay for the next program to find.
    /// </summary>
    public static bool? AnswersPolarization(string uri, VirtualBench? bench = null, int timeoutMs = 1500)
    {
        try
        {
            using var t = TransportFactory.Create(uri, bench);
            t.Open();
            bool answered;
            try { answered = t.Query(Sc99vPositioner.PolarizationQuery, timeoutMs).Trim() is "0" or "1"; }
            catch (TimeoutException) { answered = false; }
            try { t.Query(Sc99vPositioner.EventQuery, timeoutMs); } catch (TimeoutException) { }
            return answered;
        }
        catch (Exception ex) when (ex is TransportException or TimeoutException) { return null; }
    }
}
