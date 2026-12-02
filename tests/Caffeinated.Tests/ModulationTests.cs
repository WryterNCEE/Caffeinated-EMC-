using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The test signal as the standards define it: the held carrier of IEC 61000-4-3 (peak +5,1 dB),
/// the constant peak of ISO 11452-1 (carrier −5,1 dB under AM), pulse gating, and a band with a
/// modulation that is different from that of its template.
/// </summary>
public class ModulationTests
{
    private static PlaybackRunner Runner(TestWorld world) =>
        new(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20));

    [Fact]
    public void The_two_readings_of_80_percent_AM_differ_by_the_peak_factor()
    {
        var iec = Modulation.Iec61000_4_3();
        Assert.Equal(3.24, iec.PeakPowerFactor, 6);
        Assert.Equal(0.0, iec.CarrierOffsetDb, 6);
        Assert.Equal("AM 80 % 1 kHz", iec.Describe());

        var iso = Modulation.Iso11452Am();
        Assert.Equal(1.0, iso.PeakPowerFactor, 6);
        Assert.Equal(-20.0 * Math.Log10(1.8), iso.CarrierOffsetDb, 6); // −5.105 dB
        Assert.Contains("peak-conserving", iso.Describe());

        var pm = Modulation.Iso11452Pulse();
        Assert.True(pm.IsPulse);
        Assert.Equal(1.0, pm.PeakPowerFactor, 6);
        Assert.Equal(577.0 / 4600.0, pm.PulseDutyCycle, 6);   // 12.54 %: the "12.5 %" of the standard is nominal
        Assert.Contains("217", pm.Describe());

        // ISO 11452-1:2025 §5.4 c) and d): radar-like and digital-mobile-like pulses, both in the
        // range of an R&S pulse generator (width ≥ 20 ns, period ≤ 85 s)
        Assert.Empty(Modulation.Iso11452PulseType2().Problems());
        Assert.Equal(3.0 / 3333.0, Modulation.Iso11452PulseType2().PulseDutyCycle, 9);
        Assert.Empty(Modulation.Iso11452PulseType3().Problems());
        Assert.Equal(0.5, Modulation.Iso11452PulseType3().PulseDutyCycle, 9);

        Assert.Equal("CW", Modulation.Cw().Describe());
        Assert.False(Modulation.Cw().SameAs(iec));
        Assert.True(iec.SameAs(iec.Clone()));
        Assert.False(iec.SameAs(iso));
        Assert.False(iso.SameAs(pm));
    }

    [Fact]
    public void Problems_name_what_cannot_run()
    {
        Assert.Empty(Modulation.Iso11452Pulse().Problems());
        Assert.Empty(Modulation.Cw().Problems());
        Assert.Contains(new Modulation { DepthPercent = 120 }.Problems(), p => p.Contains("depth"));
        Assert.Contains(new Modulation { Kind = "PM", PulseOnUs = 5000, PulsePeriodUs = 4600 }.Problems(), p => p.Contains("period"));
    }

    [Fact]
    public void Peak_conserving_AM_plans_no_peak_and_needs_no_headroom()
    {
        // 123 W CW into a 200 W amplifier with 2 dB of cal headroom: the plan refuses the IEC peak
        // (400 W) and gives a warning about the headroom. The ISO reading has neither.
        var world = new TestWorld(ampMaxForwardW: 200, calHeadroomDb: 2.0);
        world.Template.Modulation = Modulation.Iso11452Am();
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.All(plan.Points, p => Assert.Equal(p.ExpectedForwardW, p.PeakForwardW, 6));
        Assert.DoesNotContain(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("headroom"));
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("Annex C"));
    }

    [Fact]
    public void A_band_with_its_own_signal_overrides_the_template()
    {
        var world = new TestWorld(ampMaxForwardW: 200);   // the AM peak of the template would be more than this
        world.Template.Segments[0].Modulation = Modulation.Cw();
        var plan = world.BuildPlan();

        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));
        Assert.All(plan.Points, p =>
        {
            Assert.False(p.Modulation.Enabled);
            Assert.Equal(p.ExpectedForwardW, p.PeakForwardW, 6);
        });
    }

    [Fact]
    public void A_pulsed_band_is_refused_on_a_generator_without_a_pulse_modulator()
    {
        var world = new TestWorld();
        world.Template.Modulation = Modulation.Iso11452Pulse();
        world.GenProfile.Quirks.Remove("pulseModulator");
        var plan = world.BuildPlan();

        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("pulse modulator"));

        world.GenProfile.Quirks["pulseModulator"] = "true";
        var again = world.BuildPlan();
        Assert.True(again.IsRunnable, string.Join("; ", again.Issues.Select(i => i.Message)));
    }

    [Fact]
    public async Task Peak_conserving_AM_verifies_CW_at_the_calibrated_level_then_drops_the_carrier()
    {
        var world = new TestWorld();
        world.Template.Modulation = Modulation.Iso11452Am();
        var gen = world.Bench.GetInstrument("gen");

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p =>
        {
            Assert.Equal(PointVerdict.Pass, p.Verdict);
            Assert.Equal(world.TargetForwardW, p.MeasuredForwardW, 2);   // the CW check, at the calibrated level
            Assert.Equal(world.GenLevelDbm, p.SetLevelDbm, 6);
            Assert.Contains("peak-conserving", p.Modulation);
        });

        // per point: POW <cal> → OUTP ON → (CW check) → POW <cal − 5.1> → AM:STAT ON
        var log = gen.CommandLog;
        var rfOns = log.Select((c, i) => (c, i)).Where(x => x.c == "OUTP ON").Select(x => x.i).ToList();
        Assert.Equal(session.Points.Count, rfOns.Count);
        foreach (var on in rfOns)
        {
            var before = log.Take(on).Last(c => c.StartsWith("POW "));
            var after = log.Skip(on).First(c => c.StartsWith("POW "));
            var amOn = log.FindIndex(on, c => c == "AM:STAT ON");
            Assert.Equal(world.GenLevelDbm, double.Parse(before[4..], CultureInfo.InvariantCulture), 3);
            Assert.Equal(world.GenLevelDbm - 5.105, double.Parse(after[4..], CultureInfo.InvariantCulture), 2);
            Assert.True(log.IndexOf(after, on) < amOn, "the carrier must drop before AM goes on");
        }
        Assert.False(world.Bench.AmOn);   // left benign
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task A_pulsed_band_arms_the_pulse_modulator_and_gates_the_calibrated_carrier()
    {
        var world = new TestWorld();
        world.Template.Modulation = Modulation.Iso11452Pulse();
        var gen = world.Bench.GetInstrument("gen");

        var session = await Runner(world).RunAsync(world.BuildPlan(), new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p =>
        {
            Assert.Equal(PointVerdict.Pass, p.Verdict);
            Assert.Equal(world.TargetForwardW, p.MeasuredForwardW, 2);   // verified CW; the pulsed dwell reads 12.5 % of it
            Assert.StartsWith("PM 577", p.Modulation);
        });

        // The R&S syntax (SML manual §6.26/6.27, SMR §6.31/6.32): source, polarity and single pulse
        // are under PULM/PULSe, and timing is under PULSe in seconds. The virtual SML rejects none of it.
        var log = gen.CommandLog;
        Assert.Contains("PULM:SOUR INT", log);
        Assert.Contains("PULM:POL NORM", log);
        Assert.Contains("PULS:DOUB:STAT OFF", log);
        Assert.Contains(log, c => c.StartsWith("PULS:PER ") && Math.Abs(double.Parse(c[9..], CultureInfo.InvariantCulture) - 0.0046) < 1e-9);
        Assert.Contains(log, c => c.StartsWith("PULS:WIDT ") && Math.Abs(double.Parse(c[10..], CultureInfo.InvariantCulture) - 0.000577) < 1e-12);
        Assert.DoesNotContain(log, c => c.StartsWith("PULM:INT"));
        Assert.Empty(gen.Errors);
        Assert.DoesNotContain(session.Events, e => e.Type == "gen.error");
        Assert.Equal(session.Points.Count, log.Count(c => c == "PULM:STAT ON"));
        Assert.DoesNotContain("AM:STAT ON", log);                          // pulse, not AM
        Assert.True(log.IndexOf("OUTP ON") < log.IndexOf("PULM:STAT ON")); // CW check first
        Assert.False(world.Bench.PulseOn);                                 // left benign
        Assert.False(world.Bench.AmOn);
    }

    [Fact]
    public async Task A_template_that_modulates_per_band_re_arms_at_the_band_boundary()
    {
        var world = new TestWorld();
        // Split the one band at a cal-grid frequency: the first band keeps the AM of the template, and
        // the second band is pulsed. This is the ISO 11452-2 shape on the same setup and cal.
        var edge = 80e6 * 1.05 * 1.05 * 1.05;
        world.Template.Segments[0].StopHz = edge;
        world.Template.Segments.Add(new BandSegment
        {
            Name = "seg-pulsed", StartHz = edge, StopHz = 100e6, StepPercent = 5,
            HardwareSetupId = "SIM-80M-1G", CalTableName = "SIM-CAL", Modulation = Modulation.Iso11452Pulse()
        });
        var plan = world.BuildPlan();
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));

        var session = await Runner(world).RunAsync(plan, new TestSession { Operator = "test" });

        Assert.Equal("completed", session.Outcome);
        Assert.Equal(2, session.Events.Count(e => e.Type == "modulation.armed"));
        Assert.Contains(session.Points, p => p.Modulation.StartsWith("AM"));
        Assert.Contains(session.Points, p => p.Modulation.StartsWith("PM"));
        var log = world.Bench.GetInstrument("gen").CommandLog;
        Assert.True(log.IndexOf("AM:STAT ON") < log.IndexOf("PULM:STAT ON"));
        Assert.True(log.LastIndexOf("AM:STAT OFF") < log.IndexOf("PULM:STAT ON"), "AM is switched off before the pulsed band");
        Assert.False(world.Bench.PulseOn);
        Assert.False(world.Bench.AmOn);
    }
}
