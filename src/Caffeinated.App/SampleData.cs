using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App;

/// <summary>
/// A fictional but realistic virtual bench, loaded on demand (Help → Load the simulated bench)
/// so that the app can be shown with zero hardware. A new installation starts empty: the Guide
/// takes the operator through a real rack, and the SIM objects show only when the operator asks
/// for them. It has the same physics as the engine test world: 10 V/m ⇒ ~123 W forward at
/// ~5.9 dBm drive. Real lab data never comes with the app (oss/oss-rollout-plan.md §13.3).
/// </summary>
public static class SampleData
{
    /// <summary>The file names are fixed, thus a second load only writes the same seven files again.</summary>
    public static readonly string[] Files =
    {
        "sim-gen-1.device.json", "sim-meter-1.device.json", "sim-amp-500w.device.json", "sim-probe-1.device.json",
        "sim-80m-230m.setup.json", "sim-cal-18vm.cal.json", "sim-61000-4-3.template.json"
    };

    /// <summary>True if the devices of the simulated bench are already in the data folder.</summary>
    public static bool IsLoaded(CaffeinatedDataLayout data) =>
        File.Exists(Path.Combine(data.Devices, Files[0]));

    public static void Seed(CaffeinatedDataLayout data, AuditLog audit)
    {
        var gen = new DeviceProfile
        {
            Name = "SIM-GEN-1",
            Class = DeviceClass.Generator,
            Model = "SML03-SIM",
            SerialNumber = "000001",
            Mode = DeviceMode.Virtual,
            TransportUri = "virtual://gen",
            Limits = new SafetyLimits { MaxDriveDbm = 15, MinFrequencyHz = 9e3, MaxFrequencyHz = 3.3e9 },
            Quirks = { ["settleMs"] = "5", ["drainErrorQueueOnConnect"] = "true", ["pulseModulator"] = "true" }
        };

        var meter = new DeviceProfile
        {
            Name = "SIM-METER-1",
            Class = DeviceClass.PowerMeter,
            Model = "NRVD-SIM",
            SerialNumber = "000002",
            Mode = DeviceMode.Virtual,
            TransportUri = "virtual://meter",
            Quirks = { ["settleMs"] = "0", ["meterCh2Read"] = "SENS2:DATA?" }
        };

        var amp = new DeviceProfile
        {
            Name = "SIM-AMP-500W",
            Class = DeviceClass.Amplifier,
            Model = "AMP-SIM",
            SerialNumber = "000004",
            Mode = DeviceMode.Virtual,
            Limits = new SafetyLimits { MaxForwardPowerW = 500 }
        };

        var probe = new DeviceProfile
        {
            Name = "SIM-PROBE-1",
            Class = DeviceClass.FieldProbe,
            Model = "PROBE-SIM",
            SerialNumber = "000003",
            Mode = DeviceMode.Virtual,
            TransportUri = "virtual://probe",
            Quirks = { ["settleMs"] = "0" }
        };

        var setup = new HardwareSetup
        {
            Name = "SIM-80M-230M",
            StationId = "SIM-STATION",
            GeneratorProfileId = gen.Id,
            PowerMeterProfileId = meter.Id,
            FieldProbeProfileId = probe.Id,
            // the example budget that comes with the app, so that the simulated bench shows the uncertainty section of a report
            UncertaintyBudgetId = "radiated-field-example",
            ForwardChannel = 1,
            ReflectedChannel = 2,
            Elements =
            {
                new PathElement { Name = "SIM-AMP-500W", Role = PathRole.Amplifier, DeviceProfileId = amp.Id },
                new PathElement { Name = "SIM-COUPLER", Role = PathRole.Coupler, MaxPowerW = 1000 },
                new PathElement { Name = "SIM-ANTENNA", Role = PathRole.Antenna }
            }
        };

        // bench model constants (must match VirtualBench defaults): gain 45 dB, field k = 0.9
        var targetForwardW = Math.Pow(10.0 / 0.9, 2);
        var levelDbm = Rf.WToDbm(targetForwardW) - 45.0;

        // set by the method of IEC 61000-4-3 (6.3.1): at E_L = 1.8 × the 10 V/m test, with the saturation check
        // done (−5.1 dB of drive, −5.1 dB of forward power on the linear virtual amplifier). The 80 % AM test at
        // 10 V/m plays it back 5.1 dB lower, with its modulation peak exactly at E_L.
        var factorDb = 20 * Math.Log10(1.8);
        var freqs = FrequencyList.LogSteps("cal", 80e6, 230e6, 5);
        var cal = new CalTable
        {
            Name = "SIM-CAL-18Vm",
            SetupHash = setup.ContentHash(),
            ProbeSerial = "000003",
            TargetDescription = "18 V/m uniform field (simulated) — E_L for a 10 V/m 80 % AM test",
            CalLevel = 18.0,
            PerformedAt = DateTimeOffset.UtcNow.AddDays(-7),
            SaturationCheck = new LinearityCheck(),
            Points = freqs.PointsHz.Select(hz => new CalPoint(hz, levelDbm + factorDb, targetForwardW * 3.24, 0, 18.0, SaturationDropDb: factorDb)).ToList()
        };

        var template = new TestTemplate
        {
            Name = "SIM 61000-4-3 · 10 Vm · 80-230 MHz",
            // a demo: a 0.25 s dwell and 5 % steps are quick to watch, and not IEC 61000-4-3 (8.3, 8.4)
            Standard = "Caffeinated EMC simulated bench (not a standard test)",
            TargetValue = 10.0,
            DwellSeconds = 0.25,
            Segments =
            {
                new BandSegment
                {
                    Name = "80-230 MHz",
                    StartHz = 80e6,
                    StopHz = 230e6,
                    StepPercent = 5,
                    HardwareSetupId = setup.Name,
                    CalTableName = cal.Name
                }
            },
            // `new`, not a bare { … }: a bare collection initializer APPENDS to the default position
            // of the template, and each seeded SIM run swept two times (found 2026-09-21)
            Positions = new List<string> { "Face 1 / V" }
        };

        // logged the same as each other change to the data of the lab (roadmap R-2)
        void Put<T>(string file, T value, string kind, string name) =>
            audit.Write(file, kind, name, () => JsonStore.Save(file, value), "Help → Load the simulated bench");
        Put(Path.Combine(data.Devices, "sim-gen-1.device.json"), gen, "device", gen.Name);
        Put(Path.Combine(data.Devices, "sim-meter-1.device.json"), meter, "device", meter.Name);
        Put(Path.Combine(data.Devices, "sim-amp-500w.device.json"), amp, "device", amp.Name);
        Put(Path.Combine(data.Devices, "sim-probe-1.device.json"), probe, "device", probe.Name);
        Put(Path.Combine(data.HardwareSetups, "sim-80m-230m.setup.json"), setup, "setup", setup.Name);
        Put(Path.Combine(data.Tables, "sim-cal-18vm.cal.json"), cal, "cal-table", cal.Name);
        Put(Path.Combine(data.Templates, "sim-61000-4-3.template.json"), template, "template", template.Name);
    }
}
