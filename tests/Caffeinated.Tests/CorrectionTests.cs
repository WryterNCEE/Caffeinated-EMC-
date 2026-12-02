using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class CorrectionTests
{
    /// <summary>Profile for the honest coupled meter (nrvd2): ch1 = coupler port in W, ch2 = volts.</summary>
    private static DeviceProfile CoupledMeterProfile() => new()
    {
        Name = "SIM-NRVD-COUPLED",
        Class = DeviceClass.PowerMeter,
        Model = "NRVD-SIM-COUPLED",
        TransportUri = "virtual://nrvd2",
        Quirks =
        {
            ["settleMs"] = "0",
            ["meterCh1Read"] = "MEAS1?",
            ["meterCh1Unit"] = "W",
            ["meterCh2Read"] = "SENS2:DATA?",
            ["meterCh2Unit"] = "V", // URV5-Z4-style insertion unit
            ["init1"] = "@10@*CLS;*RST",
            ["init2"] = "AMPL:ATT 0",
            ["init3"] = "CORR:FREF:STAT OFF"
        }
    };

    private static HardwareSetup CorrectedSetup(TestWorld world, DeviceProfile meter) => new()
    {
        Name = "SIM-CORRECTED",
        StationId = "SIM-STATION",
        GeneratorProfileId = world.GenProfile.Id,
        PowerMeterProfileId = meter.Id,
        ForwardChannel = 1,
        ReflectedChannel = 2,
        ForwardCorrectionDb = VirtualBench.CouplerDb,   // coupler nominal, "from the datasheet"
        ReflectedCorrectionDb = VirtualBench.CouplerDb,
        Elements =
        {
            new PathElement { Name = "SIM-AMP-150W", Role = PathRole.Amplifier, DeviceProfileId = world.AmpProfile.Id },
            new PathElement { Name = "SIM-COUPLER", Role = PathRole.Coupler, MaxPowerW = 1000 }
        }
    };

    [Fact]
    public void Init_commands_reach_the_wire_in_order_on_connect()
    {
        var world = new TestWorld();
        var meter = new ScpiPowerMeter(CoupledMeterProfile(),
            TransportFactory.Create("virtual://nrvd2", world.Bench));
        meter.Connect();

        var log = world.Bench.GetInstrument("nrvd2").CommandLog;
        Assert.Equal(new[] { "*CLS;*RST", "AMPL:ATT 0", "CORR:FREF:STAT OFF" }, log);
    }

    [Fact]
    public void Coupled_meter_readings_recover_line_power_through_corrections()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        gen.Connect();
        gen.SetFrequencyHz(100e6);
        gen.SetLevelDbm(world.GenLevelDbm); // line forward ≈ 123.46 W
        gen.SetRf(true);

        using var meter = new ScpiPowerMeter(CoupledMeterProfile(),
            TransportFactory.Create("virtual://nrvd2", world.Bench));
        meter.Connect();

        // raw ch1 reads the coupler PORT: ~60 dB down — the trap is visible
        var port = meter.ReadChannelW(1);
        Assert.InRange(port, 1e-5, 1e-3);

        // ch2 is a voltage probe: the driver converts V → W (V²/50) at the choke point
        var reflPort = meter.ReadChannelW(2);
        Assert.InRange(reflPort, 1e-7, 1e-4);

        // corrections put both back at the reference plane
        var setup = CorrectedSetup(world, CoupledMeterProfile());
        var corr = PathCorrections.Resolve(setup, null);
        Assert.InRange(corr.ForwardW(port, 100e6), world.TargetForwardW * 0.98, world.TargetForwardW * 1.02);
        Assert.InRange(corr.ReflectedW(reflPort, 100e6),
            world.TargetForwardW * 0.03 * 0.98, world.TargetForwardW * 0.03 * 1.02); // the bench reflects 3 %
    }

    [Fact]
    public async Task Calibration_through_the_coupler_still_lands_the_analytic_answer()
    {
        var world = new TestWorld();
        var meterProfile = CoupledMeterProfile();
        var setup = CorrectedSetup(world, meterProfile);
        var meter = new ScpiPowerMeter(meterProfile, TransportFactory.Create("virtual://nrvd2", world.Bench));

        var runner = new CalibrationRunner(
            world.NewGenerator(), meter, world.NewProbe(), setup, maxDriveDbm: 15,
            corrections: PathCorrections.Resolve(setup, null));
        var cal = await runner.RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5),
            10.0, "COUPLED-CAL", "000003");

        Assert.True(cal.Complete, string.Join("; ", cal.Issues));
        foreach (var p in cal.Table.Points)
        {
            // the recorded forward power is at the REFERENCE PLANE, not at the coupler port
            Assert.InRange(p.ForwardPowerW, world.TargetForwardW * 0.95, world.TargetForwardW * 1.05);
            Assert.InRange(p.SaturationDropDb!.Value, Rf.AmPeakHeadroomDb(80) - 0.3, Rf.AmPeakHeadroomDb(80) + 0.3);
        }
    }

    [Fact]
    public void Plan_refuses_a_missing_or_short_correction_table()
    {
        var world = new TestWorld();
        world.Setup.ForwardCorrectionName = "NO-SUCH-TABLE";
        var plan = world.BuildPlan();
        Assert.False(plan.IsRunnable);
        Assert.Contains(plan.Issues, i => i.Message.Contains("NO-SUCH-TABLE"));
    }

    [Fact]
    public void Resolve_throws_on_a_named_but_missing_table()
    {
        var setup = new HardwareSetup { Name = "X", ForwardCorrectionName = "GHOST" };
        Assert.Throws<InvalidOperationException>(() => PathCorrections.Resolve(setup, null));
    }

    [Fact]
    public void Pack_applies_personality_but_never_clobbers_bench_facts()
    {
        var pack = new DevicePack
        {
            Name = "R&S NRVD",
            Match = { "NRVD" },
            Class = DeviceClass.PowerMeter,
            Model = "R&S NRVD",
            Quirks = { ["meterCh2Read"] = "SENS2:DATA?", ["settleMs"] = "50" }
        };

        Assert.True(pack.Matches("ROHDE&SCHWARZ,NRVD,123,1.0"));
        Assert.False(pack.Matches("ROHDE&SCHWARZ,SML03,123,1.0"));

        var profile = new DeviceProfile
        {
            Name = "bench meter",
            Quirks = { ["meterCh2Read"] = "FETC2?" } // found on the bench → must stay
        };
        var report = pack.ApplyTo(profile);

        Assert.Equal(DeviceClass.PowerMeter, profile.Class);
        Assert.Equal("FETC2?", profile.Quirks["meterCh2Read"]); // the existing key stays
        Assert.Equal("50", profile.Quirks["settleMs"]);          // the new key is added

        // the Device List shows the operator exactly what changed — no change is hidden
        Assert.True(report.ChangedAnything);
        Assert.Equal("Generator → PowerMeter", report.ClassChange);
        Assert.Equal("R&S NRVD", report.ModelFilled);
        Assert.Equal(new[] { "settleMs=50" }, report.QuirksAdded);
        Assert.Equal(new[] { "meterCh2Read=FETC2? (the pack gives SENS2:DATA?)" }, report.QuirksKept);

        // a second apply changes nothing — and says so
        var again = pack.ApplyTo(profile);
        Assert.False(again.ChangedAnything);
    }

    [Fact]
    public void Shipped_packs_load_and_include_the_nrvd()
    {
        // packs are Content-copied beside the test assembly? no — load from the repo source
        var repoPacks = Path.Combine(AppContext.BaseDirectory, "packs");
        var packs = PackLibrary.LoadFrom(Path.GetFullPath(repoPacks));
        Assert.True(packs.Count >= 4, $"expected >=4 packs, found {packs.Count}");
        var nrvd = packs.Single(p => p.Match.Contains("NRVD"));
        Assert.Equal("V", nrvd.Quirks["meterCh2Unit"]); // the URV5-Z4 fact, shipped
        Assert.NotEmpty(nrvd.VerifyAtBench);            // honesty list present
    }
}
