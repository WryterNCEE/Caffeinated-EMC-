using Caffeinated.Core;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// A consistent virtual world: bench physics, a cal table that agrees with them, profiles and setup.
/// Target 10 V/m with field constant 0.9 → forward ≈ 123.46 W; amp gain 45 dB
/// → generator level ≈ 5.92 dBm. The cal table is made to agree with the
/// bench model exactly. Thus a playback run without a disturbance passes every point.
/// </summary>
public sealed class TestWorld
{
    public VirtualBench Bench { get; } = new();

    public DeviceProfile GenProfile { get; }
    public DeviceProfile MeterProfile { get; }
    public DeviceProfile AmpProfile { get; }
    public DeviceProfile ProbeProfile { get; }

    public HardwareSetup Setup { get; }
    public CalTable Cal { get; }
    public TestTemplate Template { get; }

    public double TargetForwardW { get; }

    /// <summary>E_L / E_T for 80 % AM with the carrier held (IEC 61000-4-3 6.3.1): the cal is made at 18 V/m.</summary>
    public const double LevelFactor = 1.8;
    public const double CalLevelVm = 10.0 * LevelFactor;
    public static readonly double LevelFactorDb = 20 * Math.Log10(LevelFactor);
    public double GenLevelDbm { get; }

    public TestWorld(double ampMaxForwardW = 500, double calHeadroomDb = 6.0)
    {
        TargetForwardW = Math.Pow(10.0 / Bench.FieldKPerSqrtW, 2);          // ≈123.46 W for 10 V/m
        GenLevelDbm = Rf.WToDbm(TargetForwardW) - Bench.AmpGainDb;           // ≈5.92 dBm

        GenProfile = new DeviceProfile
        {
            Name = "SIM-GEN-1",
            Class = DeviceClass.Generator,
            Model = "SML03-SIM",
            SerialNumber = "000001",
            TransportUri = "virtual://gen",
            Limits = new SafetyLimits { MaxDriveDbm = 15 },
            Quirks =
            {
                ["settleMs"] = "0",
                ["drainErrorQueueOnConnect"] = "true",
                // the virtual SML03 has its pulse option installed. A test for the
                // case without the option removes this
                ["pulseModulator"] = "true"
            }
        };

        MeterProfile = new DeviceProfile
        {
            Name = "SIM-METER-1",
            Class = DeviceClass.PowerMeter,
            Model = "NRVD-SIM",
            SerialNumber = "000002",
            TransportUri = "virtual://meter",
            Quirks =
            {
                ["settleMs"] = "0",
                // the virtual NRVD reproduces a fact that was found on the bench:
                // MEAS1? works, MEAS2? is rejected — channel 2 uses this dialect
                ["meterCh2Read"] = "SENS2:DATA?"
            }
        };

        AmpProfile = new DeviceProfile
        {
            Name = "SIM-AMP-150W",
            Class = DeviceClass.Amplifier,
            Model = "150W1000-SIM",
            SerialNumber = "000004",
            Limits = new SafetyLimits { MaxForwardPowerW = ampMaxForwardW }
        };

        ProbeProfile = new DeviceProfile
        {
            Name = "SIM-PROBE-1",
            Class = DeviceClass.FieldProbe,
            Model = "PROBE-SIM",
            SerialNumber = "000003",
            TransportUri = "virtual://probe",
            Quirks = { ["settleMs"] = "0" }
        };

        Setup = new HardwareSetup
        {
            Name = "SIM-80M-1G",
            StationId = "SIM-STATION",
            GeneratorProfileId = GenProfile.Id,
            PowerMeterProfileId = MeterProfile.Id,
            ForwardChannel = 1,
            ReflectedChannel = 2,
            Elements =
            {
                new PathElement { Name = "SIM-AMP-150W", Role = PathRole.Amplifier, DeviceProfileId = AmpProfile.Id },
                new PathElement { Name = "SIM-COUPLER", Role = PathRole.Coupler, MaxPowerW = 1000 },
                new PathElement { Name = "SIM-ANTENNA", Role = PathRole.Antenna }
            }
        };

        Template = new TestTemplate
        {
            Name = "SIM 61000-4-3 subset",
            // a fixture: 10 ms dwells and 5 % steps are not IEC 61000-4-3, and must not have that label
            Standard = "Caffeinated EMC simulation (not a standard test)",
            TargetValue = 10.0,
            DwellSeconds = 0.01,
            Segments =
            {
                new BandSegment
                {
                    Name = "seg-80-100M",
                    StartHz = 80e6,
                    StopHz = 100e6,
                    StepPercent = 5,
                    HardwareSetupId = "SIM-80M-1G",
                    CalTableName = "SIM-CAL"
                }
            }
        };

        // calibrated by the IEC 61000-4-3 method: level setting at E_L = 1.8 × the 10 V/m test level (6.3.1). Thus the
        // 80 % AM test at 10 V/m has its modulation peak at E_L. In playback at 10 V/m, the table scales down by
        // 5.1 dB, to exactly GenLevelDbm and TargetForwardW.
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
        Cal = new CalTable
        {
            Name = "SIM-CAL",
            SetupHash = Setup.ContentHash(),
            ProbeSerial = "000003",
            TargetDescription = "18 V/m",
            CalLevel = CalLevelVm,
            PerformedAt = DateTimeOffset.UtcNow.AddDays(-10),
            // and with the saturation check done (6.3.2 step 5): a linear amplifier decreases 5.1 dB for 5.1 dB
            SaturationCheck = new LinearityCheck(),
            Points = freqs.PointsHz
                .Select(hz => new CalPoint(hz, GenLevelDbm + LevelFactorDb, TargetForwardW * LevelFactor * LevelFactor, calHeadroomDb,
                                           SaturationDropDb: LevelFactorDb))
                .ToList()
        };
    }

    public Dictionary<string, HardwareSetup> Setups => new() { [Setup.Id] = Setup, [Setup.Name] = Setup };
    public Dictionary<string, CalTable> Cals => new() { [Cal.Name] = Cal };
    public Dictionary<string, DeviceProfile> Profiles => new()
    {
        [GenProfile.Id] = GenProfile,
        [MeterProfile.Id] = MeterProfile,
        [AmpProfile.Id] = AmpProfile
    };

    public ScpiGenerator NewGenerator() =>
        new(GenProfile, TransportFactory.Create(GenProfile.TransportUri, Bench));

    public ScpiPowerMeter NewMeter() =>
        new(MeterProfile, TransportFactory.Create(MeterProfile.TransportUri, Bench));

    public ScpiFieldProbe NewProbe() =>
        new(ProbeProfile, TransportFactory.Create(ProbeProfile.TransportUri, Bench));

    /// <summary>The Annex D linearity records that the plan sees (S-3). The list is empty unless a test adds one.</summary>
    public List<LinearityRecord> Linearity { get; } = new();

    public SweepPlan BuildPlan() => SweepPlanBuilder.Build(Template, Setups, Cals, Profiles, linearity: Linearity);

    /// <summary>A record that passes, for this setup, for the range [minW, maxW]. A linearity check on a linear amplifier writes such a record.</summary>
    public LinearityRecord PassingLinearity(double minW, double maxW)
    {
        var record = new LinearityRecord { Name = "SIM linearity", SetupHash = Setup.ContentHash(), SetupName = Setup.Name };
        foreach (var hz in new[] { 80e6, 90e6, 100e6 })
        {
            var f = new LinearityFrequency { FrequencyHz = hz };
            for (var dbm = Rf.WToDbm(minW) - 1; dbm <= Rf.WToDbm(maxW) + 1.001; dbm += 1)
                f.Steps.Add(new LinearityStep(dbm - Bench.AmpGainDb, Rf.DbmToW(dbm)));
            record.Frequencies.Add(f);
        }
        return record;
    }
}
