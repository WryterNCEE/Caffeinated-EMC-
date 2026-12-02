using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;

namespace Caffeinated.Tests;

public class BusScannerTests
{
    [Fact]
    public void Virtual_scan_identifies_scpi_instruments_via_idn()
    {
        var hits = BusScanner.ScanVirtual(new VirtualBench());

        Assert.Equal(7, hits.Count); // gen, meter, probe, switch, tsrsp (relay panel), lsprobe, nrvd2 (coupled meter)
        // the relay panel answers *IDN? the same as the real TS-RSP - without EOI. Thus the scanner finds it
        // only with reads that end at a line feed, and records that address (T-6)
        Assert.Contains(hits, h => h.TransportUri == "virtual://tsrsp?termchar=lf" && h.Idn!.Contains("IEC-TTL-INTERFACE") && h.Note.Contains("without EOI"));
        Assert.Contains(hits, h => h.TransportUri == "virtual://lsprobe" && h.Idn!.Contains("LSProbe"));
        Assert.Contains(hits, h => h.Idn!.Contains("SML03-SIM") && h.IdSource == "*IDN?");
        Assert.Contains(hits, h => h.Idn!.Contains("NRVD-SIM") && h.IdSource == "*IDN?");
        Assert.All(hits, h => Assert.StartsWith("virtual://", h.TransportUri));
    }

    [Fact]
    public void Legacy_id_ladder_identifies_pre_4882_switch()
    {
        var hits = BusScanner.ScanVirtual(new VirtualBench());

        var sw = hits.Single(h => h.TransportUri == "virtual://switch");
        Assert.True(sw.Identified);
        Assert.Equal("SWITCH-SIM", sw.Idn);
        Assert.Equal("ID?", sw.IdSource);
        Assert.True(sw.LegacyIdentity); // → the profile gets the noIdn quirk
        Assert.Contains("pre-488.2", sw.Note);
    }

    [Fact]
    public void Scan_reports_progress_lines()
    {
        var lines = new List<string>();
        BusScanner.ScanVirtual(new VirtualBench(), progress: lines.Add);

        Assert.Contains(lines, l => l.Contains("*IDN?") && l.Contains("SML03-SIM"));
        Assert.Contains(lines, l => l.Contains("switch") && l.Contains("no reply")); // *IDN? attempt
        Assert.Contains(lines, l => l.Contains("ID?") && l.Contains("SWITCH-SIM"));
    }

    [Fact]
    public void Deep_probe_fingerprints_suggest_classes_from_read_only_dialect()
    {
        var bench = new VirtualBench();

        var gen = BusScanner.DeepProbe("virtual://gen", bench: bench);
        Assert.Contains(gen, m => m.Fingerprint.SuggestsClass == DeviceClass.Generator && m.Fingerprint.Query == "FREQ?");

        var meter = BusScanner.DeepProbe("virtual://meter", bench: bench);
        Assert.Contains(meter, m => m.Fingerprint.SuggestsClass == DeviceClass.PowerMeter && m.Fingerprint.Query == "FETC1?");

        // the pre-488.2 switch answers no SCPI dialect — there is no match, and the class stays manual
        var sw = BusScanner.DeepProbe("virtual://switch", bench: bench);
        Assert.Empty(sw);
    }

    [Fact]
    public void Deep_probe_never_uses_state_changing_queries()
    {
        // MEAS? changes the configuration of NRVD-class meters (proven on the bench); READ? starts acquisition.
        // The curated library must never contain them.
        Assert.DoesNotContain(BusScanner.Fingerprints, f => f.Query.StartsWith("MEAS"));
        Assert.DoesNotContain(BusScanner.Fingerprints, f => f.Query.StartsWith("READ"));
        Assert.All(BusScanner.Fingerprints, f => Assert.EndsWith("?", f.Query));
    }

    [Fact]
    public void Idn_parse_prefills_model_and_serial_and_refuses_garbage()
    {
        var parsed = BusScanner.ParseIdn("ROHDE&SCHWARZ,SML03,102030,2.06");
        Assert.NotNull(parsed);
        Assert.Equal("ROHDE&SCHWARZ SML03", parsed!.Value.Model);
        Assert.Equal("102030", parsed.Value.Serial);

        // the 488.2 minimum is maker,model — serial "0" means not reported
        var noSerial = BusScanner.ParseIdn("CaffeinatedEMC-VIRTUAL,PROBE-SIM,0,1.0");
        Assert.Equal("", noSerial!.Value.Serial);

        Assert.Null(BusScanner.ParseIdn(null));
        Assert.Null(BusScanner.ParseIdn(""));
        Assert.Null(BusScanner.ParseIdn("SWITCH-SIM")); // bare legacy ID word → the raw text is used with no change
    }
}
