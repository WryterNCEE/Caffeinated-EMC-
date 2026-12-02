using System.Text.RegularExpressions;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Drivers;

/// <summary>One listener that the scan found: where it is, what it said, and what the program concludes from it.</summary>
public sealed record ScanHit(string TransportUri, string? Idn, string Note, string IdSource = "")
{
    public bool Identified => Idn is not null;

    /// <summary>True if the identity came from a legacy query (ID?/OI). The instrument is
    /// older than 488.2 and drivers must not expect *IDN? (the noIdn quirk).</summary>
    public bool LegacyIdentity => Identified && IdSource != "*IDN?";
}

/// <summary>A dialect fingerprint: one read-only query and the reply shape that suggests a class.</summary>
public sealed record Fingerprint(string Name, Caffeinated.Core.DeviceClass SuggestsClass, string Query, string ReplyPattern, string Rationale);

public sealed record DeepProbeMatch(Fingerprint Fingerprint, string Reply);

/// <summary>
/// Instrument discovery (P1, "Devices → Scan for instruments"). The probe rules are
/// those of rackmap, and the real bench proved them:
///   - the scan sends queries only, with short timeouts, and never a command that changes a state;
///   - the scan reports a listener that opens but does not identify itself, and does not skip
///     it. The bench TS-RSP (pre-488.2) and the unknown GPIB0::15 both look like this;
///   - identification finds addresses and identities, never safety limits. A person
///     continues to enter those from datasheets.
/// Callers must enforce the §8.2 EMC32 lockout before they scan a live bus.
/// </summary>
public static class BusScanner
{
    /// <summary>
    /// The identity queries, with the newest standard first. *IDN? is IEEE-488.2 (1987+). ID? is
    /// the classic HP/Tektronix form. OI is Wiltron/Anritsu. The ladder stops at the first
    /// answer and does not continue. These are the only words that the program sends to an unknown unit.
    /// </summary>
    private static readonly string[] IdentityLadder = { "*IDN?", "ID?", "OI" };

    /// <summary>
    /// Deep-probe fingerprints. The operator starts them, and they are never part of the default
    /// scan. They are read-only state queries, and the shape of the reply suggests an instrument
    /// class. The list is strictly selected: the bench proved that FREQ?/POW? are read-only on the
    /// SML03, and FETCh reads and does not change the configuration. MEAS? is prohibited (CONF+READ:
    /// it changes the configuration of NRVD-class meters, proven 2026-07-06). READ? is prohibited
    /// (INITiate: it starts an acquisition).
    /// </summary>
    public static readonly IReadOnlyList<Fingerprint> Fingerprints = new[]
    {
        new Fingerprint("SCPI signal generator", Caffeinated.Core.DeviceClass.Generator,
            "FREQ?", NumericReply, "answers a CW frequency query with a number (read-only, proven on the SML03)"),
        new Fingerprint("SCPI power meter", Caffeinated.Core.DeviceClass.PowerMeter,
            "FETC1?", NumericReply, "reads channel 1 and does not trigger the meter or change its configuration")
    };

    private const string NumericReply = @"^[+\-]?\d+(\.\d+)?([eE][+\-]?\d+)?$";

    /// <summary>Scans everything that the VISA installation can list.</summary>
    public static List<ScanHit> ScanVisa(string? dllPath = null, string pattern = "?*INSTR",
        int timeoutMs = 1500, Action<string>? progress = null)
    {
        progress?.Invoke($"The program gets the list of VISA resources ({pattern})…");
        var resources = VisaTransport.FindResources(pattern, dllPath);
        progress?.Invoke($"VISA shows {resources.Count} resource(s).");

        var suffix = dllPath is null ? "" : $"?dll={Uri.EscapeDataString(dllPath)}";
        return resources.Select(res => IsSerialPort(res)
            ? new ScanHit($"visa://{res}{suffix}", null, SerialPortNote)
            : Probe($"visa://{res}{suffix}", timeoutMs, null, progress)).ToList();
    }

    /// <summary>
    /// A COM port can hold the link of the field probe, the remote of an amplifier or the EUT's own serial
    /// monitor. Caffeinated EMC can name none of these, and "*IDN?", "ID?" and "OI" are not words to send
    /// to an EUT. The scan lists these ports, as rackmap lists them, and never opens them.
    /// </summary>
    public static bool IsSerialPort(string visaResource) => visaResource.TrimStart().StartsWith("ASRL", StringComparison.OrdinalIgnoreCase);

    public const string SerialPortNote = "serial port — shown in the list, no query sent (Caffeinated EMC sends nothing to a port that it cannot identify) — assign it manually";

    /// <summary>Scans the simulated bench. This is the offline/demo source, and CI tests this class with it.</summary>
    public static List<ScanHit> ScanVirtual(VirtualBench bench, int timeoutMs = 1500, Action<string>? progress = null)
    {
        progress?.Invoke($"The virtual bench has {bench.InstrumentNames.Count} instrument(s).");
        return bench.InstrumentNames
            .Select(name => Probe($"virtual://{name}", timeoutMs, bench, progress))
            .ToList();
    }

    /// <summary>Probes the given addresses with the same rules (the emissions twins, which are not on the simulated bus).</summary>
    public static List<ScanHit> ScanUris(IEnumerable<string> uris, VirtualBench? bench = null, int timeoutMs = 1500, Action<string>? progress = null) =>
        uris.Select(u => Probe(u, timeoutMs, bench, progress)).ToList();

    private static ScanHit Probe(string uri, int timeoutMs, VirtualBench? bench, Action<string>? progress)
    {
        var label = uri[(uri.IndexOf("://", StringComparison.Ordinal) + 3)..];
        try
        {
            using var t = TransportFactory.Create(uri, bench);
            progress?.Invoke($"{label}: the program opens the connection…");
            t.Open();

            foreach (var query in IdentityLadder)
            {
                try
                {
                    progress?.Invoke($"{label}: {query} …");
                    var reply = t.Query(query, timeoutMs).Trim();
                    if (reply.Length == 0) continue;
                    progress?.Invoke($"{label}: {query} → {reply}");
                    // four fields with commas between them are a 488.2 identity. If such a reply answers a
                    // legacy query, it is the *IDN? reply that arrived late, not a pre-488.2 instrument.
                    // (A pre-488.2 instrument would get the noIdn quirk, and with it no error-queue check at all.)
                    if (query != "*IDN?" && reply.Count(c => c == ',') >= 3)
                        return new ScanHit(uri, reply, "identified (the answer to *IDN? was slow: we recommend a longer timeout for it)", "*IDN?");
                    return new ScanHit(uri, reply,
                        query == "*IDN?" ? "identified" : $"identified through the legacy query {query} (pre-488.2)",
                        query);
                }
                catch (TimeoutException)
                {
                    progress?.Invoke($"{label}: {query} — no reply");
                }
            }

            // an instrument that answers without EOI (the TS-RSP's IEC-TTL interface) times out on
            // every query above, with its reply in the buffer. Ask one more time with reads that end at a
            // line feed, and record the address on which it answered
            if (!uri.Contains("termchar=", StringComparison.OrdinalIgnoreCase))
            {
                var lf = uri + (uri.Contains('?') ? "&" : "?") + "termchar=lf";
                try
                {
                    using var t2 = TransportFactory.Create(lf, bench);
                    t2.Open();
                    var reply = t2.Query("*IDN?", timeoutMs).Trim();
                    if (reply.Length > 0)
                    {
                        progress?.Invoke($"{label}: *IDN? with reads that end at a line feed → {reply}");
                        return new ScanHit(lf, reply, "identified — it answers without EOI, thus its reads end at a line feed (termchar=lf)", "*IDN?");
                    }
                }
                catch (Exception ex) when (ex is TimeoutException or TransportException) { /* there is still nothing to name */ }
            }

            // A SCPI unit that ignored *IDN? can have -113 errors in its queue for ID?/OI. The drivers
            // drain the queue when they connect, and the program sends nothing more to a unit that it cannot name.
            progress?.Invoke($"{label}: listener present, no identity reply");
            return new ScanHit(uri, null, "listener present, no identity reply (*IDN?/ID?/OI) — assign it manually");
        }
        catch (Exception ex)
        {
            progress?.Invoke($"{label}: the connection did not open — {ex.Message}");
            return new ScanHit(uri, null, $"the connection did not open: {ex.Message}");
        }
    }

    /// <summary>
    /// Finds the dialect fingerprint of one listener when the operator starts it. Tries each
    /// selected read-only query. The reply shape suggests a class and never dictates one.
    /// </summary>
    public static List<DeepProbeMatch> DeepProbe(string uri, int timeoutMs = 1500,
        VirtualBench? bench = null, Action<string>? progress = null)
    {
        var label = uri[(uri.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var matches = new List<DeepProbeMatch>();

        using var t = TransportFactory.Create(uri, bench);
        t.Open();
        foreach (var fp in Fingerprints)
        {
            try
            {
                progress?.Invoke($"{label}: {fp.Query} …");
                var reply = t.Query(fp.Query, timeoutMs).Trim();
                if (Regex.IsMatch(reply, fp.ReplyPattern))
                {
                    progress?.Invoke($"{label}: {fp.Query} → {reply}  ← behaves like {fp.Name}");
                    matches.Add(new DeepProbeMatch(fp, reply));
                    continue;
                }
                progress?.Invoke($"{label}: {fp.Query} → {reply} (the reply does not have the expected shape)");
            }
            catch (TimeoutException)
            {
                progress?.Invoke($"{label}: {fp.Query} — no reply");
            }

            // dialect queries that fail put -113 in the queue of SCPI equipment: try one polite drain
            try { t.Query("SYST:ERR?", Math.Min(timeoutMs, 800)); } catch (TimeoutException) { }
        }
        return matches;
    }

    /// <summary>
    /// Splits a 488.2 identification string ("maker,model,serial,firmware") into
    /// the parts that prefill a profile. A string with an incorrect form gives null: the prefill
    /// is a convenience, never a guess. (Legacy ID? replies are frequently only a model word.
    /// Those give null here, and the raw text is used as it is.)
    /// </summary>
    public static (string Model, string Serial)? ParseIdn(string? idn)
    {
        if (string.IsNullOrWhiteSpace(idn)) return null;
        var parts = idn.Split(',', StringSplitOptions.TrimEntries);
        if (parts.Length < 2 || parts[0].Length == 0 || parts[1].Length == 0) return null;
        var serial = parts.Length >= 3 && parts[2].Length > 0 && parts[2] != "0" ? parts[2] : "";
        return ($"{parts[0]} {parts[1]}", serial);
    }
}
