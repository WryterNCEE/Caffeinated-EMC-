using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap S-2 and S-4: the saturation check as IEC 61000-4-3 6.3.2 step 5 writes it. Step the
/// drive DOWN 5.1 dB from P_L: forward power must decrease 3.1..7.1 dB. The check is recorded for
/// each point. The program refuses where the check failed unless a reason was recorded. Carrier-held
/// AM is never more than E_L / 1.8.
/// </summary>
public class SaturationCheckTests
{
    private static double PowOf(string command) => double.Parse(command[4..], CultureInfo.InvariantCulture);

    private static Task<CalibrationResult> Calibrate(TestWorld world, double vm, LinearityCheck? check = null) =>
        new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15,
                new CalibrationOptions { SaturationCheck = check ?? new LinearityCheck() }, watchdog: new Watchdog(20, maxForwardW: 1000))
            .RunAsync(FrequencyList.LogSteps("cal", 80e6, 100e6, 5), vm, "SAT", "000003");

    [Fact]
    public async Task A_linear_amplifier_passes_and_the_check_only_ever_steps_the_drive_down()
    {
        var world = new TestWorld();
        var result = await Calibrate(world, 18.0);

        Assert.Empty(result.SaturationFailures);
        Assert.All(result.Table.Points, p => Assert.InRange(p.SaturationDropDb!.Value, 5.0, 5.2));
        Assert.NotNull(result.Table.SaturationCheck);
        Assert.All(result.Table.Points, p => Assert.Equal(0, p.HeadroomDb)); // the table claims no headroom above E_L

        // no drive is more than the level-setting drive that the loop found (+ its tolerance): the old check pushed +5.1 dB UP
        var levelled = result.Table.Points.Max(p => p.GeneratorLevelDbm);
        var log = world.Bench.GetInstrument("gen").CommandLog.Where(c => c.StartsWith("POW ")).Select(PowOf).ToList();
        Assert.Contains(log, dbm => dbm < levelled - 5.0); // the step down occurred
        Assert.All(log, dbm => Assert.True(dbm <= levelled + 0.5, $"{dbm} dBm"));
    }

    [Fact]
    public async Task A_saturating_amplifier_fails_the_check_and_the_plan_refuses_the_table_without_a_reason()
    {
        var world = new TestWorld();
        world.Bench.AmpSaturationW = 410; // 400 W is necessary for 18 V/m: this is deep in the knee, 2.2 dB of drop for 5.1 dB of drive
        world.Bench.AmpGainDb = 50;       // sufficient gain to have the knee in the +13 dBm of the generator (T-6: it refuses more)
        var result = await Calibrate(world, 18.0);

        Assert.NotEmpty(result.SaturationFailures);
        Assert.All(result.Table.Points, p => Assert.True(p.SaturationDropDb < 3.1, $"{p.SaturationDropDb} dB"));

        // the template plays the table of the fixture: give it the check results of this calibration
        world.Cal.SaturationCheck = new LinearityCheck();
        world.Cal.Points = world.Cal.Points.Select((p, i) => p with { SaturationDropDb = result.Table.Points[i].SaturationDropDb }).ToList();
        var refused = world.BuildPlan();
        Assert.False(refused.IsRunnable);
        Assert.Contains(refused.Issues, i => i.Severity == IssueSeverity.Error && i.Message.Contains("6.3.2 step 5"));

        world.Cal.SaturationOverride = "EUT test at 3 V/m only; amplifier replaced next week — J. Tester, 2026-09-23";
        var allowed = world.BuildPlan();
        Assert.True(allowed.IsRunnable, string.Join("; ", allowed.Issues.Select(i => i.Message)));
        Assert.Contains(allowed.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("amplifier replaced next week"));
    }

    [Fact]
    public void A_table_without_a_check_or_that_passed_is_not_held_up()
    {
        var world = new TestWorld();
        world.Cal.SaturationCheck = null; // no check recorded: an import, or a table from before the check
        world.Template.Modulation = Modulation.Cw();
        world.Template.TargetValue = TestWorld.CalLevelVm; // CW at E_L: nothing below the level setting to show linear
        Assert.True(world.BuildPlan().IsRunnable, string.Join("; ", world.BuildPlan().Issues.Select(i => i.Message)));
        world = new TestWorld();
        world.Cal.SaturationCheck = new LinearityCheck();
        world.Cal.Points = world.Cal.Points.Select(p => p with { SaturationDropDb = 5.1 }).ToList();
        Assert.True(world.BuildPlan().IsRunnable);
        world.Cal.Points[2] = world.Cal.Points[2] with { SaturationDropDb = null }; // claimed but not made
        Assert.Single(world.Cal.SaturationFailures());
    }

    [Fact]
    public void Between_two_checked_points_a_failing_neighbour_stands()
    {
        var table = new CalTable
        {
            SaturationCheck = new LinearityCheck(),
            Points =
            {
                new CalPoint(80e6, 0, 1, 0, SaturationDropDb: 5.1),
                new CalPoint(100e6, 0, 1, 0, SaturationDropDb: 2.0)
            }
        };
        Assert.Equal(2.0, table.PointAt(90e6, allowInterpolation: true).SaturationDropDb);
    }

    [Fact]
    public void Combining_positions_carries_their_checks_and_the_field_they_were_set_at()
    {
        CalTable Position(string name, double drop) => new()
        {
            Name = name, CalLevel = 18, SetupHash = "h", SaturationCheck = new LinearityCheck(),
            Points = { new CalPoint(80e6, 0, 400, 0, 18, SaturationDropDb: drop), new CalPoint(90e6, 0, 400, 0, 18, SaturationDropDb: drop) }
        };
        var combined = UniformFieldCombiner.Combine(new[] { Position("P01", 5.1), Position("P02", 5.0) }, 10.0, "AREA",
            UniformityRule.Iec61000_4_3(2)).Table;

        Assert.Equal(10.0, combined.CalLevel);
        Assert.Equal(18.0, combined.LevelSettingLevel); // E_L: the field that the positions were set at
        Assert.NotNull(combined.SaturationCheck);
        Assert.All(combined.Points, p => Assert.NotNull(p.SaturationDropDb));
        Assert.Empty(combined.SaturationFailures());

        // an 80 % AM test at 10 V/m on this 10 V/m table: E_L is 18, so 10 ≤ 18 / 1.8 is true
        Assert.Equal(18.0, combined.LevelSettingField);
    }

    [Fact]
    public async Task Every_calibration_point_records_reflected_power_beside_forward()
    {
        // ISO 11452-1 6.2.2: the calibration records forward and reflected power (the virtual antenna reflects 3 %)
        var world = new TestWorld();
        var result = await Calibrate(world, 18.0);
        Assert.All(result.Table.Points, p => Assert.InRange(p.ReflectedPowerW!.Value / p.ForwardPowerW, 0.029, 0.031));

        // a path with no reflected sensor records none — never a zero that looks the same as a perfect match
        world.Setup.ReflectedChannel = 0;
        var blind = await Calibrate(world, 18.0);
        Assert.All(blind.Table.Points, p => Assert.Null(p.ReflectedPowerW));
    }
}
