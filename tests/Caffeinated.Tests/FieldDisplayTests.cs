using Caffeinated.Core;

namespace Caffeinated.Tests;

/// <summary>
/// The unit picker of the field readout. V/m is the default because the standards and the daily
/// work of the lab are written in V/m; every other unit is a way to LOOK at the same V/m.
/// </summary>
public class FieldDisplayTests
{
    [Fact]
    public void Volts_per_meter_is_the_first_and_default_unit() =>
        Assert.Equal(FieldUnit.VoltsPerMeter, Enum.GetValues<FieldUnit>()[0]);

    [Theory]
    [InlineData(10.0, FieldUnit.VoltsPerMeter, "10.00 V/m")]
    [InlineData(3.0, FieldUnit.VoltsPerMeter, "3.00 V/m")]
    [InlineData(10.0, FieldUnit.DbMicrovoltsPerMeter, "140.0 dBµV/m")]
    [InlineData(1.0, FieldUnit.DbVoltsPerMeter, "0.0 dBV/m")]
    [InlineData(10.0, FieldUnit.DbVoltsPerMeter, "20.0 dBV/m")]
    [InlineData(10.0, FieldUnit.WattsPerSquareMeter, "0.265 W/m² (far-field eq.)")]
    [InlineData(10.0, FieldUnit.MilliwattsPerSquareCm, "0.0265 mW/cm² (far-field eq.)")]
    public void A_reading_is_shown_in_the_unit_the_operator_picked(double vm, FieldUnit unit, string expected) =>
        Assert.Equal(expected, FieldDisplay.Format(vm, unit));

    [Theory]
    [InlineData(FieldUnit.VoltsPerMeter)]
    [InlineData(FieldUnit.DbMicrovoltsPerMeter)]
    [InlineData(FieldUnit.MilliwattsPerSquareCm)]
    public void No_reading_is_words_in_every_unit_never_a_number(FieldUnit unit)
    {
        Assert.Equal(FieldDisplay.NoReading, FieldDisplay.Format(null, unit));
        Assert.Equal(FieldDisplay.NoReading, FieldDisplay.Format(double.NaN, unit)); // the NAN of the LSProbe
        Assert.DoesNotContain("0", FieldDisplay.Format(double.NaN, unit));
    }

    [Fact]
    public void A_true_zero_has_no_logarithm_and_says_so()
    {
        Assert.Equal("0.00 V/m", FieldDisplay.Format(0.0, FieldUnit.VoltsPerMeter));
        Assert.Equal(FieldDisplay.NoReading, FieldDisplay.Format(0.0, FieldUnit.DbMicrovoltsPerMeter));
    }

    [Theory]
    [InlineData(3.0, 3.0, "0.0 dB re 3 V/m")]
    [InlineData(4.24, 3.0, "+3.0 dB re 3 V/m")]   // inside the range that a uniform-field cal promises (0..+6 dB)
    [InlineData(2.0, 3.0, "-3.5 dB re 3 V/m")]
    [InlineData(10.0, 10.0, "0.0 dB re 10 V/m")]
    public void The_operator_sees_the_field_against_the_level_the_test_asked_for(double vm, double target, string expected) =>
        Assert.Equal(expected, FieldDisplay.DeltaToTarget(vm, target));

    [Fact]
    public void No_comparison_is_offered_without_both_a_reading_and_a_target()
    {
        Assert.Equal("", FieldDisplay.DeltaToTarget(null, 3.0));
        Assert.Equal("", FieldDisplay.DeltaToTarget(double.NaN, 3.0));
        Assert.Equal("", FieldDisplay.DeltaToTarget(3.0, 0.0));
    }
}
