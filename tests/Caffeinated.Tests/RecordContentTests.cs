using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-9: the record tells what was tested and against what, where the antenna was, how the
/// EUT did at each position, who reviewed it, and if the instruments were in calibration.
/// </summary>
public class RecordContentTests
{
    [Fact]
    public void The_plan_lists_antenna_distance_and_polarisation_per_position()
    {
        var world = new TestWorld();
        world.Setup.AntennaDistanceM = 3;
        world.Template.Positions = new List<string> { "Face 1 / V", "Face 1 / H", "Face 2" };

        var plan = world.BuildPlan();

        var v = plan.PositionSetups.Single(p => p.Position == "Face 1 / V");
        Assert.Equal("Vertical", v.Polarisation);
        Assert.Equal("SIM-ANTENNA", v.Antenna);
        Assert.Equal(3, v.DistanceM);
        Assert.Equal("Horizontal", plan.PositionSetups.Single(p => p.Position == "Face 1 / H").Polarisation);
        // a position that names no polarisation runs the vertical bands, and the record tells that this was an assumption
        Assert.Equal("Vertical (not named in the position)", plan.PositionSetups.Single(p => p.Position == "Face 2").Polarisation);
    }

    [Fact]
    public void The_distance_is_in_the_setup_hash_only_once_set()
    {
        var setup = new TestWorld().Setup;
        var before = setup.ContentHash();
        setup.AntennaDistanceM = null;
        Assert.Equal(before, setup.ContentHash());   // a setup that never set it keeps its hash
        setup.AntennaDistanceM = 3;
        var at3 = setup.ContentHash();
        Assert.NotEqual(before, at3);
        setup.AntennaDistanceM = 1;
        Assert.NotEqual(at3, setup.ContentHash());   // a cal at 3 m does not bind a test at 1 m
    }

    [Fact]
    public void An_instrument_past_its_calibration_due_date_is_warned_and_one_without_a_date_is_said()
    {
        var world = new TestWorld();
        world.MeterProfile.Mode = DeviceMode.Physical;
        world.MeterProfile.CalibrationDue = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(-1);
        world.MeterProfile.CalibrationCertificate = "C-123";

        var plan = world.BuildPlan();
        Assert.Contains(plan.Issues, i => i.Severity == IssueSeverity.Warning && i.Message.Contains("SIM-METER-1") && i.Message.Contains("out of calibration"));

        world.MeterProfile.CalibrationDue = DateOnly.FromDateTime(DateTime.UtcNow).AddDays(10);
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("within 30 days"));

        world.MeterProfile.CalibrationDue = null;
        Assert.Contains(world.BuildPlan().Issues, i => i.Severity == IssueSeverity.Info && i.Message.Contains("no calibration due date recorded"));

        // the rule does not apply to a virtual instrument
        world.MeterProfile.Mode = DeviceMode.Virtual;
        Assert.DoesNotContain(world.BuildPlan().Issues, i => i.Message.Contains("calibration due"));
    }

    [Fact]
    public void The_result_scale_follows_the_standard()
    {
        Assert.Same(EutResultScale.Iso, EutResultScale.For("ISO 11452-2:2004"));
        Assert.Same(EutResultScale.Iec, EutResultScale.For("IEC 61000-4-3"));
        Assert.Same(EutResultScale.Iec, EutResultScale.For("EN 55035 (IEC 61000-4-3 method)"));
        Assert.Equal(5, EutResultScale.Iso.Classes.Count);   // ISO 11452-1:2005 Annex A: classes A to E
        Assert.Equal(4, EutResultScale.Iec.Classes.Count);   // IEC 61000-4-3 clause 9: a) to d)
        Assert.Equal("b", EutResultScale.Iec.LabelOf(EutClass.B));
        Assert.StartsWith("not assessed", EutResultScale.Iec.Describe(EutClass.NotAssessed));
    }

    private static TestSession Session() => new()
    {
        Id = "S-R9",
        Operator = "kramer",
        Outcome = "completed",
        StartedAt = DateTimeOffset.UtcNow,
        Details = new RunDetails
        {
            JobReference = "J-2026-117", Eut = "Widget 3000", EutSerial = "W-42", OperatingMode = "streaming video",
            Supply = "13.5 V DC", PerformanceCriterion = "criterion A of the product standard", Chamber = "3 m chamber"
        },
        PositionSetups = { new PositionSetup("Face 1 / V", "80-1000 MHz", "Vertical", "BILOG", 3) },
        ResultScale = EutResultScale.Iec.Name,
        EutResults = { new EutPositionResult("Face 1 / V", EutClass.B, false, "display blanked at 400 MHz, recovered") },
        Points = { new PointResult(80e6, "Face 1 / V", "80-1000 MHz", -20, 10, 10, 0, PointVerdict.Pass, EutVerdict.Fail) }
    };

    [Fact]
    public void The_report_carries_what_was_tested_the_positions_and_the_result()
    {
        var html = SessionReport.Html(Session());

        Assert.Contains("J-2026-117", html);
        Assert.Contains("Widget 3000, s/n W-42", html);
        Assert.Contains("streaming video", html);
        Assert.Contains("13.5 V DC", html);
        Assert.Contains("criterion A of the product standard", html);
        Assert.Contains("3 m chamber", html);
        Assert.Contains("BILOG", html);
        Assert.Contains("<td>3 m</td>", html);
        Assert.Contains("DOES NOT MEET the criterion at 1 of 1 position(s)", html);
        Assert.Contains("b — temporary loss", html);
        Assert.Contains("display blanked at 400 MHz", html);
        Assert.Contains("Fail 1", html);                     // the verdicts of the EUT monitor for the position
        Assert.Contains("not yet reviewed", html);
    }

    [Fact]
    public void A_record_without_details_says_so_instead_of_leaving_blanks()
    {
        var html = SessionReport.Html(new TestSession { Id = "S-BARE", Outcome = "completed" });
        Assert.Contains("<td>EUT</td><td class='warn'>not recorded</td>", html);
        Assert.Contains("not assessed when the run ended", html);
    }

    [Fact]
    public void A_review_is_an_attributed_amendment_on_the_chain()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-review-" + Guid.NewGuid().ToString("N"));
        try
        {
            var audit = new AuditLog(Path.Combine(root, AuditLog.FileName));
            var session = Session();
            var dir = SessionExport.Write(session, root);
            audit.Record("session.closed", session.Id, Path.Combine(dir, SessionIntegrity.ManifestName));

            SessionAmendments.AddReview(dir, "lee", "data checked against the plan", audit);

            var notes = SessionAmendments.ReadNotes(dir);
            var review = Assert.Single(notes);
            Assert.True(review.IsReview);
            Assert.Equal("lee", review.Who);
            Assert.Contains(audit.Read(), e => e.Action == "session.amended" && e.Detail.StartsWith("reviewed by lee"));
            Assert.True(SessionIntegrity.Verify(dir, audit).Ok);

            var amended = File.ReadAllText(SessionReport.LatestIn(dir));
            Assert.Contains($"by lee on {DateTimeOffset.UtcNow:yyyy-MM-dd}: data checked against the plan", amended);
            Assert.Throws<ArgumentException>(() => SessionAmendments.AddReview(dir, " ", "", audit));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    [Fact]
    public void Notes_written_before_kinds_existed_still_read_as_notes()
    {
        var old = SessionNote.Parse("2026-09-01T10:00:00Z\tkramer\tchecked the antenna height");
        Assert.NotNull(old);
        Assert.False(old!.IsReview);
        Assert.Equal(SessionNote.NoteKind, old.Kind);

        var review = SessionNote.Parse(new SessionNote(DateTimeOffset.UtcNow, "lee", "ok", SessionNote.ReviewKind).ToLine());
        Assert.True(review!.IsReview);
    }

    [Fact]
    public void The_details_survive_in_the_journal_header()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-journal-r9-" + Guid.NewGuid().ToString("N"));
        try
        {
            var session = Session();
            session.EutResults.Clear(); // judged at the end; the header is written at the start
            using (new SessionJournal(root, session)) { }  // a crash: the journal stays
            var recovered = SessionJournal.RecoverAll(root).Recovered.Single();
            var back = JsonStore.Load<TestSession>(Path.Combine(recovered, "session.json"));
            Assert.Equal("Widget 3000", back.Details.Eut);
            Assert.Equal("BILOG", back.PositionSetups.Single().Antenna);
            Assert.Equal(EutResultScale.Iec.Name, back.ResultScale);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
