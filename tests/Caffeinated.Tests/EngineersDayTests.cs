using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The engineer's day of 2026-10-27 (a walk through the software as a test engineer would do it): a TDK set-up that names a
/// table that the lab renamed later is pointed at that table; the plan gives a warning about an analyzer band left to Sweep
/// Time Auto; a witness probe that stops answering causes the loss of its readings, not of the run.
/// </summary>
public partial class EmissionsRunTests
{
    [Fact]
    public void A_table_the_lab_renamed_is_found_by_its_words_not_its_prefix()
    {
        // the names that the lab uses (CaffeinatedData of 2026-10-27) compared with the names that TDK's set-ups still use for them
        var limits = new[]
        {
            "FCC 15 Radiated 30 MHz-100 GHz 3m PK (non-Class A)", "FCC 15 Radiated 30 MHz-100 GHz 3m (non-Class A)", "FCC 15 Radiated 30 MHz-100 GHz 3m Class A AVG",
            "CISPR12_2007 Radiated EMI 3 M Class B Average 30 MHz-1 GHz (2dB Down)", "CISPR12 Radiated EMI 3 M Class B QP 30 MHz-1 GHz (2dB Down)",
            "ISO 14982 Radiated  BB  Limit at 10m (2dB down) PEAK", "CISPR 25 Broadcast Digital Daimler Peak FULL", "emco3141"
        };
        Assert.Equal("FCC 15 Radiated 30 MHz-100 GHz 3m (non-Class A)", EmissionsPlan.Nearest("FCC Part 15 Radiated 30 MHz-100 GHz 3m (non-Class A)", limits)[0]);
        Assert.Equal("CISPR12_2007 Radiated EMI 3 M Class B Average 30 MHz-1 GHz (2dB Down)", EmissionsPlan.Nearest("CISPR12 Radiated EMI 3 M Class B Average 30 MHz-1 GHz (2dB Down)", limits)[0]);
        Assert.Equal("ISO 14982 Radiated  BB  Limit at 10m (2dB down) PEAK", EmissionsPlan.Nearest("ISO 14982 Radiated  BB  Limit at 10m", limits)[0]);
        Assert.Equal("CISPR 25 Broadcast Digital Daimler Peak FULL", EmissionsPlan.Nearest("CISPR 25 Broadcast Digital Daimler Peak", limits)[0]);

        var factors = new[] { "10m Cable Loss Storm Cable, RE002 + (100200-001), 2025-01-21, Input 2, 4m mast", "3m Cable Loss Storm Cable, RE002 + (100200-001), 2025-01-20, 4m mast", "918-1 SUNARJB1 - 2019", "Cable" };
        Assert.Equal("10m Cable Loss Storm Cable, RE002 + (100200-001), 2025-01-21, Input 2, 4m mast",
                     EmissionsPlan.Nearest("10m Cable Loss Storm Cable, RE002 + (100200-001), 2025-01-21, 4m mast", factors)[0]);
        Assert.Equal("918-1 SUNARJB1 - 2019", EmissionsPlan.Nearest("918-1 SUNARJB1", factors).Single());

        // TDK's placeholders and a stub of a name find nothing: no guess is better than an incorrect guess
        Assert.Empty(EmissionsPlan.Nearest("XXXX", factors));
        Assert.Empty(EmissionsPlan.Nearest("Cab", factors));
        Assert.Equal(3, EmissionsPlan.Nearest("FCC 15 Radiated 30 MHz-100 GHz 3m", limits).Count); // a maximum of three
    }

    [Fact]
    public void An_analyzer_band_left_to_Sweep_Time_Auto_is_warned_about_before_the_run()
    {
        var auto = EmissionsPlan.Check(Analyzer(), Factors, Limits);
        Assert.True(auto.Ok, string.Join("; ", auto.Problems));
        Assert.Contains(auto.Warnings, w => w.Contains("Sweep Time Auto") && w.Contains("Set the band's sweep time"));

        var set = EmissionsPlan.Check(Analyzer(b => b.SweepTimeS = 3), Factors, Limits);
        Assert.DoesNotContain(set.Warnings, w => w.Contains("Sweep Time Auto"));
        // a swept EMI scan has its own time: nothing is said about the time of the analyzer
        var swept = EmissionsPlan.Check(Template(), Factors, Limits);
        Assert.DoesNotContain(swept.Warnings, w => w.Contains("Sweep Time Auto"));
    }
}

public partial class FieldProbeTests
{
    [Fact]
    public async Task A_witness_that_stops_answering_mid_run_costs_its_readings_not_the_run()
    {
        var world = new TestWorld();
        var reads = 0;
        var probe = new ScriptedProbe(() => ++reads <= 2 ? 10.0 : throw new BusFaultException("LSProbe", ":MEAS:MAG?", "the connection was closed"), () => world.Bench.RfOn);

        var session = await Runner(world, probe).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.True(session.Points.Count > 2);
        Assert.NotNull(session.Points[0].FieldVm);
        Assert.All(session.Points.Skip(2), p => Assert.Null(p.FieldVm));
        Assert.Single(session.Events, e => e.Type == "probe.lost" && e.Detail.Contains("connection was closed"));
    }
}
