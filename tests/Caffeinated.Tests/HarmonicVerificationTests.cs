using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap S-10: Caffeinated EMC records the lab's harmonic verification of a signal path with the setup
/// and shows it before a run. Caffeinated EMC has no receiver to measure harmonics itself.
/// </summary>
public class HarmonicVerificationTests
{
    [Fact]
    public void An_iso_test_on_a_path_with_no_harmonic_verification_is_warned()
    {
        var world = new TestWorld();
        world.Template.Standard = "ISO 11452-2:2004";

        var issue = Assert.Single(world.BuildPlan().Issues, i => i.Message.Contains("no harmonic verification recorded"));
        Assert.Equal(IssueSeverity.Warning, issue.Severity);
        Assert.Contains("ISO 11452-1 5.4", issue.Message);
        Assert.Contains("−12 dBc", issue.Message);
    }

    [Fact]
    public void An_iec_test_is_told_as_information_since_the_annex_is_informative()
    {
        var world = new TestWorld();
        world.Template.Standard = "IEC 61000-4-3";
        var issue = Assert.Single(world.BuildPlan().Issues, i => i.Message.Contains("no harmonic verification recorded"));
        Assert.Equal(IssueSeverity.Info, issue.Severity);
        Assert.Contains("Annex D.3", issue.Message);
    }

    [Fact]
    public void A_passed_verification_is_quiet_and_a_failed_one_is_warned()
    {
        var world = new TestWorld();
        world.Template.Standard = "ISO 11452-2:2004";
        world.Setup.Harmonics = new HarmonicVerification
        {
            Date = new DateOnly(2026, 3, 13), Passed = true, Result = "worst −18 dBc, 2nd at 160 MHz",
            Method = "FSV via 30 dB coupler at P_L", Evidence = "HV-2026-03"
        };
        Assert.DoesNotContain(world.BuildPlan().Issues, i => i.Message.Contains("harmonic"));

        world.Setup.Harmonics.Passed = false;
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("harmonic verification FAILED"));
    }

    [Fact]
    public void The_verification_is_not_part_of_the_setup_hash()
    {
        var setup = new TestWorld().Setup;
        var before = setup.ContentHash();
        setup.Harmonics = new HarmonicVerification { Date = new DateOnly(2026, 3, 13), Passed = true };
        Assert.Equal(before, setup.ContentHash()); // a record about the path does not unbind its cal tables
    }

    [Fact]
    public void The_report_shows_each_setups_verification()
    {
        var world = new TestWorld();
        world.Setup.Harmonics = new HarmonicVerification { Date = new DateOnly(2026, 3, 13), Passed = true, Result = "worst −18 dBc", Evidence = "HV-2026-03" };
        var plan = world.BuildPlan();
        var html = SessionReport.Html(new TestSession { Id = "S-HV", Outcome = "completed" }, plan.Snapshot);
        Assert.Contains("verified 2026-03-13, passed, worst −18 dBc, evidence: HV-2026-03", html);

        world.Setup.Harmonics = null;
        Assert.Contains("<td class=''>not recorded</td>", SessionReport.Html(new TestSession { Id = "S-HV2" }, world.BuildPlan().Snapshot));
    }
}
