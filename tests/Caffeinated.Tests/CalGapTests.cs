using Caffeinated.Core;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>A calibration that failed at a frequency leaves a gap that the table records, and interpolation never goes across it.</summary>
public class CalGapTests
{
    private sealed class SyncProgress<T> : IProgress<T>
    {
        private readonly Action<T> _action;
        public SyncProgress(Action<T> action) => _action = action;
        public void Report(T value) => _action(value);
    }

    private static CalTable Table(params double[] mhz) => new()
    {
        Name = "cal",
        Points = mhz.Select(m => new CalPoint(m * 1e6, 0, 1, 6)).ToList()
    };

    [Fact]
    public void Interpolation_refuses_a_span_that_holds_a_failed_frequency_and_names_it()
    {
        var table = Table(80, 90, 100);
        table.FailedFrequenciesHz.Add(95e6);
        // the clean span still interpolates
        Assert.Equal(85e6, table.PointAt(85e6, allowInterpolation: true).FrequencyHz);
        // the failed span does not, in either half of it
        var ex = Assert.Throws<TableRangeException>(() => table.PointAt(92e6, allowInterpolation: true));
        Assert.Contains("FAILED at 95.000 MHz", ex.Message);
        Assert.Contains("90.000 and 100.000 MHz", ex.Message);
        Assert.Throws<TableRangeException>(() => table.PointAt(98e6, allowInterpolation: true));
        // the recorded points themselves are still exact hits
        Assert.Equal(100e6, table.PointAt(100e6, allowInterpolation: true).FrequencyHz);
    }

    [Fact]
    public void An_older_table_without_the_record_interpolates_as_before()
    {
        var table = Table(80, 100);
        Assert.Equal(90e6, table.PointAt(90e6, allowInterpolation: true).FrequencyHz);
    }

    [Fact]
    public async Task A_calibration_records_the_frequencies_it_could_not_reach_and_the_gap_survives_a_save()
    {
        var world = new TestWorld();
        var freqs = FrequencyList.LogSteps("cal", 80e6, 100e6, 5);
        // a ceiling slightly above the level that is necessary for the band. After the second point the virtual
        // amplifier loses 10 dB of gain (a dip in the middle of the band), and gets it back after that point failed
        var gain = world.Bench.AmpGainDb;
        var options = new CalibrationOptions
        {
            Progress = new SyncProgress<CalPointProgress>(p => { if (p.Index == 2) world.Bench.AmpGainDb = gain - 10; }),
            EventSink = (type, _) => { if (type == "cal.point.failed") world.Bench.AmpGainDb = gain; }
        };
        var runner = new CalibrationRunner(world.NewGenerator(), world.NewMeter(), world.NewProbe(), world.Setup,
            maxDriveDbm: world.GenLevelDbm + TestWorld.LevelFactorDb + 0.5, options);
        var cal = await runner.RunAsync(freqs, targetFieldVm: TestWorld.CalLevelVm, calName: "GAP-CAL", probeSerial: "000003");

        Assert.False(cal.Complete);
        Assert.NotEmpty(cal.Table.FailedFrequenciesHz);
        Assert.Equal(freqs.PointsHz.Count, cal.Table.Points.Count + cal.Table.FailedFrequenciesHz.Count);
        var failed = cal.Table.FailedFrequenciesHz[0];
        var below = cal.Table.Points.Where(p => p.FrequencyHz < failed).Max(p => p.FrequencyHz);
        var ex = Assert.Throws<TableRangeException>(() => cal.Table.PointAt((below + failed) / 2, allowInterpolation: true));
        Assert.Contains("FAILED", ex.Message);

        var json = System.Text.Json.JsonSerializer.Serialize(cal.Table);
        var back = System.Text.Json.JsonSerializer.Deserialize<CalTable>(json)!;
        Assert.Equal(cal.Table.FailedFrequenciesHz, back.FailedFrequenciesHz);
    }
}
