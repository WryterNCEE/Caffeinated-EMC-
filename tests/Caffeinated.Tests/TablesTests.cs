using Caffeinated.Core;

namespace Caffeinated.Tests;

public class TablesTests
{
    [Fact]
    public void LogSteps_are_monotonic_and_include_endpoints()
    {
        var list = FrequencyList.LogSteps("t", 80e6, 1e9, 1.0);
        Assert.Equal(80e6, list.PointsHz[0]);
        Assert.Equal(1e9, list.PointsHz[^1]);
        for (var i = 1; i < list.PointsHz.Count; i++)
            Assert.True(list.PointsHz[i] > list.PointsHz[i - 1]);
        // 1 % log steps from 80 MHz to 1 GHz ≈ log(12.5)/log(1.01) ≈ 254 steps
        Assert.InRange(list.PointsHz.Count, 250, 260);
    }

    [Fact]
    public void Am_peak_headroom_for_80_percent_is_5_1_dB()
    {
        Assert.Equal(3.24, Rf.AmPeakPowerFactor(80), 10);
        Assert.Equal(5.105, Rf.AmPeakHeadroomDb(80), 3);
    }

    [Fact]
    public void Correction_interpolates_linear_dB_over_log_frequency()
    {
        var table = new CorrectionTable
        {
            Name = "c",
            Points = { new(100e6, 10), new(1e9, 20) }
        };
        var logMid = Math.Sqrt(100e6 * 1e9); // geometric mean = log-domain midpoint
        Assert.Equal(15.0, table.DbAt(logMid), 6);
        Assert.Equal(10.0, table.DbAt(100e6), 6);
        Assert.Equal(20.0, table.DbAt(1e9), 6);
    }

    [Fact]
    public void Correction_refuses_extrapolation()
    {
        var table = new CorrectionTable { Name = "c", Points = { new(100e6, 10), new(1e9, 20) } };
        Assert.Throws<TableRangeException>(() => table.DbAt(50e6));
        Assert.Throws<TableRangeException>(() => table.DbAt(2e9));
    }

    [Fact]
    public void CalTable_honours_interpolation_policy()
    {
        var cal = new CalTable
        {
            Name = "cal",
            Points =
            {
                new(100e6, 5.0, 100, 6),
                new(200e6, 7.0, 120, 4)
            }
        };

        Assert.Equal(5.0, cal.PointAt(100e6, allowInterpolation: false).GeneratorLevelDbm, 9);
        Assert.Throws<TableRangeException>(() => cal.PointAt(150e6, allowInterpolation: false));

        var mid = cal.PointAt(Math.Sqrt(100e6 * 200e6), allowInterpolation: true);
        Assert.Equal(6.0, mid.GeneratorLevelDbm, 6);          // linear in log-f
        Assert.Equal(4.0, mid.HeadroomDb, 9);                 // conservative: min of neighbours

        Assert.Throws<TableRangeException>(() => cal.PointAt(50e6, allowInterpolation: true));
    }
}
