using System.Globalization;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-4, checked without the CAFFEINATED_TEST_CULTURE run. Some items must not change with the
/// region settings of a PC: the setup hash that binds cal tables, the recorded messages of the plan,
/// the report, points.csv, a typed spot list. These items are the same with de-DE as with the invariant culture.
/// </summary>
public class CultureTests
{
    private static T Under<T>(string culture, Func<T> f)
    {
        var previous = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = CultureInfo.GetCultureInfo(culture);
        try { return f(); }
        finally { CultureInfo.CurrentCulture = previous; }
    }

    [Fact]
    public void The_setup_hash_does_not_depend_on_the_region_settings()
    {
        var setup = new HardwareSetup
        {
            Name = "s", GeneratorProfileId = "g", PowerMeterProfileId = "m", ForwardCorrectionDb = 60.15,
            Elements = { new PathElement { Name = "amp", Role = PathRole.Amplifier, MaxPowerW = 150.5 } }
        };
        Assert.Equal(Under("", setup.ContentHash), Under("de-DE", setup.ContentHash));
    }

    [Fact]
    public void Plan_messages_the_report_and_the_csv_are_the_same_under_de_DE()
    {
        var world = new TestWorld();
        world.Template.TargetValue = 3.5; // plays the 10 V/m cal back scaled: a message with a decimal in it
        string Messages() => string.Join("\n", world.BuildPlan().Issues.Select(i => i.Message));
        var invariantMessages = Under("", Messages);
        Assert.Contains("-14.22 dB", invariantMessages); // 3.5 V/m on the 18 V/m level setting
        Assert.Equal(invariantMessages, Under("de-DE", Messages));

        var plan = world.BuildPlan();
        var session = new TestSession { Id = "S-CULTURE", Operator = "t", Outcome = "completed", StartedAt = DateTimeOffset.UnixEpoch };
        session.Points.Add(new PointResult(80.5e6, "Face 1 / V", "seg", -10.25, 35.5, 34.75, 0.5, PointVerdict.Pass));
        Assert.Equal(Under("", () => SessionReport.Html(session, plan.Snapshot)), Under("de-DE", () => SessionReport.Html(session, plan.Snapshot)));
        Assert.Equal(Under("", () => SessionExport.PointsCsv(session)), Under("de-DE", () => SessionExport.PointsCsv(session)));
        Assert.Contains("80500000,", SessionExport.PointsCsv(session));
    }

    [Fact]
    public void A_typed_list_is_read_with_a_decimal_point_whatever_the_region()
    {
        Assert.True(Under("de-DE", () => FrequencyList.TryParseMhzList("1720.5 2450", out var hz, out _) && hz[0] == 1720.5e6));
        // "3,5" is two frequencies, never 35 or 3.5 as the German format reads it
        Assert.True(Under("de-DE", () => FrequencyList.TryParseMhzList("3,5", out var hz, out _) && hz.SequenceEqual(new[] { 3e6, 5e6 })));
    }
}
