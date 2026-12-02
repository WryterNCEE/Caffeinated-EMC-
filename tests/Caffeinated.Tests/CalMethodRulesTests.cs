using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The program obeys the rules of the method file; they are not decoration: its largest frequency step (S-8,
/// IEC 61000-4-3 8.4) and its level-setting method — constant power as a runner mode (S-13,
/// IEC 61000-4-3 6.3.3).
/// </summary>
public class CalMethodRulesTests
{
    private static readonly CalibrationMethod Iec = new() { Name = "IEC 61000-4-3 16-point", MaxStepPercent = 1.0 };

    [Fact]
    public void A_log_sweep_wider_than_the_methods_step_is_refused()
    {
        Assert.Equal("", Iec.StepProblem(new BandSegment { StartHz = 80e6, StopHz = 1e9, StepPercent = 1.0 }));
        var problem = Iec.StepProblem(new BandSegment { StartHz = 80e6, StopHz = 1e9, StepPercent = 2.0 });
        Assert.Contains("a maximum of 1 %", problem);
        Assert.Contains("2 % is more", problem);
    }

    [Fact]
    public void A_linear_sweep_is_held_to_the_step_at_its_lowest_frequency()
    {
        // 1 MHz at 80 MHz is 1.25 %: too large; from 100 MHz it is 1 %
        var low = Iec.StepProblem(new BandSegment { Stepping = FrequencyStepping.Linear, StartHz = 80e6, StopHz = 200e6, StepHz = 1e6 });
        Assert.Contains("1.25 % at 80 MHz", low);
        Assert.Contains("Start at 100 MHz or more", low);
        Assert.Equal("", Iec.StepProblem(new BandSegment { Stepping = FrequencyStepping.Linear, StartHz = 100e6, StopHz = 200e6, StepHz = 1e6 }));
    }

    [Fact]
    public void A_spot_list_is_not_a_sweep_and_is_not_held_to_the_step()
    {
        var spots = new BandSegment { Stepping = FrequencyStepping.List, SpotFrequenciesHz = { 80e6, 400e6, 900e6 } };
        Assert.Equal("", Iec.StepProblem(spots));
    }

    [Fact]
    public void A_looser_method_allows_what_its_file_says()
    {
        var loose = new CalibrationMethod { Name = "lab rule 2 %", MaxStepPercent = 2.0 };
        Assert.Equal("", loose.StepProblem(new BandSegment { StartHz = 80e6, StopHz = 1e9, StepPercent = 2.0 }));
    }

    [Fact]
    public async Task Constant_power_applies_the_reference_power_and_records_the_field_it_makes_here()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);

        // the first position: levelled to the target (constant field)
        var reference = await new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15)
            .RunAsync(freqs, 10.0, "UFA · P01", "probe");
        Assert.True(reference.Complete, string.Join("; ", reference.Issues));

        // a weaker position: the same forward power makes two thirds of the field
        world.Bench.FieldKPerSqrtW = 0.6;
        var events = new List<string>();
        var result = await new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15,
                new CalibrationOptions
                {
                    ConstantForwardPowerW = reference.Table.Points.ToDictionary(p => p.FrequencyHz, p => p.ForwardPowerW),
                    ConstantPowerReference = "UFA · P01",
                    EventSink = (t, _) => events.Add(t)
                })
            .RunAsync(freqs, 10.0, "UFA · P02", "probe");

        Assert.True(result.Complete, string.Join("; ", result.Issues));
        Assert.Contains("cal.constant-power", events);
        Assert.Contains("constant power from 'UFA · P01'", result.Table.TargetDescription);
        foreach (var (refPoint, point) in reference.Table.Points.Zip(result.Table.Points))
        {
            Assert.Equal(refPoint.ForwardPowerW, point.ForwardPowerW, refPoint.ForwardPowerW * 0.06); // the reference power, in the 0.2 dB of the loop
            Assert.Equal(10.0 * 0.6 / 0.9, point.AchievedLevel!.Value, 0.3);                        // the field that it made HERE
        }
        Assert.False(world.Bench.RfOn);
    }

    [Fact]
    public async Task Constant_power_without_a_reference_point_at_a_frequency_records_nothing_there()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
        var partial = freqs.PointsHz.Skip(1).ToDictionary(hz => hz, _ => 20.0); // no power for the first frequency

        var result = await new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup, maxDriveDbm: 15,
                new CalibrationOptions { ConstantForwardPowerW = partial, ConstantPowerReference = "UFA · P01" })
            .RunAsync(freqs, 10.0, "UFA · P03", "probe");

        Assert.False(result.Complete);
        Assert.Contains(result.Issues, i => i.Contains("has no point here"));
        Assert.DoesNotContain(result.Table.Points, p => Math.Abs(p.FrequencyHz - freqs.PointsHz[0]) < 1);
        Assert.Equal(freqs.PointsHz.Count - 1, result.Table.Points.Count);
    }
}
