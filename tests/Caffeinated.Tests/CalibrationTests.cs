using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

public class CalibrationTests
{
    [Fact]
    public void Leveling_converges_to_the_analytic_answer()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        using var probe = world.NewProbe();
        gen.Connect(); probe.Connect();
        gen.SetFrequencyHz(100e6);
        gen.SetRf(true);

        var loop = new LevelingLoop(gen, probe.ReadVm, LeveledKind.FieldStrength, maxDriveDbm: 15);
        var result = loop.Run(target: 10.0, startLevelDbm: -30);

        Assert.True(result.Converged, $"did not converge: {result.AchievedValue} V/m at {result.FinalLevelDbm} dBm");
        Assert.False(result.CeilingLimited);
        // analytic: 10 V/m with k=0.9 → 123.46 W → 5.92 dBm at 45 dB gain
        Assert.InRange(result.FinalLevelDbm, world.GenLevelDbm - 0.3, world.GenLevelDbm + 0.3);
        Assert.InRange(result.AchievedValue, 9.7, 10.3);
    }

    [Fact]
    public void Leveling_reports_ceiling_instead_of_lying()
    {
        var world = new TestWorld();
        using var gen = world.NewGenerator();
        using var probe = world.NewProbe();
        gen.Connect(); probe.Connect();
        gen.SetRf(true);

        // ~5.9 dBm is necessary for 10 V/m; a 0 dBm ceiling makes it impossible to get to the target
        var loop = new LevelingLoop(gen, probe.ReadVm, LeveledKind.FieldStrength, maxDriveDbm: 0);
        var result = loop.Run(target: 10.0, startLevelDbm: -30);

        Assert.False(result.Converged);
        Assert.True(result.CeilingLimited);
        Assert.True(result.AchievedValue < 10.0);
        Assert.True(result.FinalLevelDbm <= 0.001);
    }

    [Fact]
    public async Task Calibration_produces_a_table_that_makes_playback_pass()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);

        var runner = new CalibrationRunner(
            world.NewGenerator(), world.NewMeter(), world.NewProbe(),
            world.Setup, maxDriveDbm: 15);
        // the IEC way: level setting at E_L = 1.8 × the 10 V/m test (IEC 61000-4-3 6.3.1)
        var cal = await runner.RunAsync(freqs, targetFieldVm: TestWorld.CalLevelVm,
            calName: "CaffeinatedEMC-CAL", probeSerial: "000003");

        Assert.True(cal.Complete, string.Join("; ", cal.Issues));
        Assert.Equal(freqs.PointsHz.Count, cal.Table.Points.Count);
        Assert.Equal(world.Setup.ContentHash(), cal.Table.SetupHash);
        Assert.False(world.Bench.RfOn); // RF is off after the cal

        foreach (var p in cal.Table.Points)
        {
            Assert.InRange(p.GeneratorLevelDbm, world.GenLevelDbm + TestWorld.LevelFactorDb - 0.3, world.GenLevelDbm + TestWorld.LevelFactorDb + 0.3);
            Assert.InRange(p.ForwardPowerW, world.TargetForwardW * 3.24 * 0.9, world.TargetForwardW * 3.24 * 1.1);
            // the virtual amp is linear → it shows the full requested headroom
            // IEC 61000-4-3 6.3.2 step 5: −5.1 dB of drive decreases the forward power of a linear amplifier by 5.1 dB
            Assert.InRange(p.SaturationDropDb!.Value, Rf.AmPeakHeadroomDb(80) - 0.2, Rf.AmPeakHeadroomDb(80) + 0.2);
        }

        // the table records the check that it made
        Assert.Equal(5.1, cal.Table.SaturationCheck!.StepDb);
        Assert.Empty(cal.Table.SaturationFailures());

        // THE round trip: a cal that Caffeinated EMC made drives a playback run that passes, 5.1 dB below E_L
        var template = new TestTemplate
        {
            Name = "cal round trip",
            Standard = "Caffeinated EMC simulation (not a standard test)",
            TargetValue = 10.0,
            DwellSeconds = 0.01,
            Segments =
            {
                new BandSegment
                {
                    Name = "seg", StartHz = 80e6, StopHz = 100e6, StepPercent = 5,
                    HardwareSetupId = world.Setup.Name, CalTableName = "CaffeinatedEMC-CAL"
                }
            }
        };
        var plan = SweepPlanBuilder.Build(template, world.Setups,
            new Dictionary<string, CalTable> { ["CaffeinatedEMC-CAL"] = cal.Table }, world.Profiles);
        Assert.True(plan.IsRunnable, string.Join("; ", plan.Issues.Select(i => i.Message)));

        var playback = new PlaybackRunner(world.NewGenerator(), world.NewMeter(), world.Setup,
            new Watchdog(maxReflectedW: 20));
        var session = await playback.RunAsync(plan, new TestSession());

        Assert.Equal("completed", session.Outcome);
        Assert.All(session.Points, p => Assert.Equal(PointVerdict.Pass, p.Verdict));
    }

    [Fact]
    public async Task Unreachable_points_become_issues_not_fabricated_data()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 90e6, 5);

        // a ceiling far below the level that is necessary for 10 V/m
        var runner = new CalibrationRunner(
            world.NewGenerator(), world.NewMeter(), world.NewProbe(),
            world.Setup, maxDriveDbm: -5);
        var cal = await runner.RunAsync(freqs, 10.0, "BAD-CAL", "000003");

        Assert.False(cal.Complete);
        Assert.Equal(freqs.PointsHz.Count, cal.Issues.Count);
        Assert.Empty(cal.Table.Points); // no point is fabricated
        Assert.All(cal.Issues, i => Assert.Contains("ceiling", i));
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task Cancellation_leaves_rf_off()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 1000e6, 1); // many points
        using var cts = new CancellationTokenSource();

        var runner = new CalibrationRunner(
            world.NewGenerator(), world.NewMeter(), world.NewProbe(),
            world.Setup, maxDriveDbm: 15,
            new CalibrationOptions
            {
                Progress = new Progress<CalPointProgress>(),
                EventSink = (_, _) => { if (!cts.IsCancellationRequested) cts.Cancel(); }
            });

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => runner.RunAsync(freqs, 10.0, "X", "000003", cts.Token));
        Assert.False(world.Bench.RfOn);
    }
}
