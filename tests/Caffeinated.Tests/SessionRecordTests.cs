using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The session folder as an auditable record (ISO/IEC 17025 7.5, 7.11): self-contained,
/// tamper-evident, and honest about the build that made it.
/// </summary>
public class SessionRecordTests
{
    private static string TempRoot() => Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));

    private static PlaybackRunner Runner(TestWorld world) =>
        new(world.NewGenerator(), world.NewMeter(), world.Setup, new Watchdog(20));

    [Fact]
    public async Task A_run_leaves_a_self_contained_record_with_a_manifest()
    {
        var world = new TestWorld();
        world.Template.Margins.OverExpectationTripDb = 5.0; // a loosened-margins warning: something that the operator accepted
        var plan = world.BuildPlan();
        var session = await Runner(world).RunAsync(plan, new TestSession { Operator = "test" });
        var root = TempRoot();
        try
        {
            var dir = SessionExport.Write(session, root, plan.Snapshot);
            var snap = Path.Combine(dir, "snapshot");
            Assert.True(File.Exists(Path.Combine(snap, "template.json")));
            Assert.True(File.Exists(Path.Combine(snap, "setup-SIM-80M-1G.json")));
            Assert.True(File.Exists(Path.Combine(snap, "cal-SIM-CAL.json")));
            Assert.True(File.Exists(Path.Combine(snap, "device-SIM-GEN-1.json")));
            Assert.True(File.Exists(Path.Combine(snap, "device-SIM-AMP-150W.json")));   // the limits go with the record

            // the snapshot repeats the run without the live CaffeinatedData
            var cal = JsonStore.Load<CalTable>(Path.Combine(snap, "cal-SIM-CAL.json"));
            Assert.Equal(world.Cal.Points.Count, cal.Points.Count);
            Assert.Equal(world.Cal.SetupHash, cal.SetupHash);
            var template = JsonStore.Load<TestTemplate>(Path.Combine(snap, "template.json"));
            Assert.Equal(world.Template.Name, template.Name);

            // the warnings that were in effect at the start go with the record
            Assert.Contains(session.PlanIssues, i => i.StartsWith("Warning:") && i.Contains("LOOSENED"));
            var reloaded = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
            Assert.Equal(session.PlanIssues, reloaded.PlanIssues);

            var result = SessionIntegrity.Verify(dir);
            Assert.True(result.Ok, result.Describe());
            var manifest = File.ReadAllText(Path.Combine(dir, SessionIntegrity.ManifestName));
            Assert.Contains("  points.csv", manifest);
            Assert.Contains("  report.html", manifest);
            Assert.Contains("  snapshot/template.json", manifest);
            Assert.DoesNotContain("manifest.sha256", manifest);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Verification_names_what_was_modified_missing_or_added()
    {
        var root = TempRoot();
        try
        {
            var s = new TestSession { Id = "S-REC-1", Operator = "t" };
            s.Points.Add(new PointResult(80e6, "V", "seg", -10, 1, 1, 0, PointVerdict.Pass));
            var dir = SessionExport.Write(s, root);
            Assert.True(SessionIntegrity.Verify(dir).Ok);

            File.AppendAllText(Path.Combine(dir, "points.csv"), "80000001,V,seg,-10,1,1,0,Pass,NotMonitored,\n");
            File.Delete(Path.Combine(dir, "events.log"));
            File.WriteAllText(Path.Combine(dir, "note.txt"), "added later");

            var r = SessionIntegrity.Verify(dir);
            Assert.False(r.Ok);
            Assert.Equal(new[] { "points.csv" }, r.Modified);
            Assert.Equal(new[] { "events.log" }, r.Missing);
            Assert.Equal(new[] { "note.txt" }, r.Unlisted);
            Assert.Contains("MODIFIED: points.csv", r.Describe());
            Assert.Contains("MISSING: events.log", r.Describe());

            Directory.CreateDirectory(Path.Combine(root, "old-record"));
            var old = SessionIntegrity.Verify(Path.Combine(root, "old-record"));
            Assert.True(old.NoManifest);
            Assert.False(old.Ok);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public async Task The_report_says_what_was_run_and_with_which_calibration()
    {
        var world = new TestWorld();
        world.Template.Modulation = Modulation.Iso11452Am();
        var plan = world.BuildPlan();
        var session = await Runner(world).RunAsync(plan, new TestSession { Operator = "test", SoftwareVersion = "0.2.0-dev+abc1234" });

        var html = SessionReport.Html(session, plan.Snapshot);
        Assert.Contains("Test as run", html);
        Assert.Contains("SIM 61000-4-3 subset", html);                                  // the template by name, not id
        Assert.Contains("SIM-CAL", html);                                               // the cal table
        Assert.Contains(world.Cal.PerformedAt.ToString("yyyy-MM-dd"), html);            // and its date
        Assert.Contains("peak-conserving", html);                                       // the signal for each band
        Assert.Contains("forward ≤ 500 W", html);                                       // the limit of the amplifier as configured
        Assert.Contains("SIM-80M-1G", html);                                            // the setup
        Assert.Contains("Unreleased build 0.2.0-dev+abc1234", html);                    // says so at the top
        Assert.Contains("Readiness at start", html);
        Assert.Contains("manifest.sha256", html);
    }

    [Fact]
    public void Only_a_tagged_clean_build_counts_as_a_release()
    {
        Assert.True(SoftwareIdentity.IsRelease("0.3.0+bea947c"));
        Assert.True(SoftwareIdentity.IsRelease("0.3.0"));
        Assert.False(SoftwareIdentity.IsRelease("0.2.0-dev+bea947c"));
        Assert.False(SoftwareIdentity.IsRelease("0.3.0+bea947c.dirty"));
        Assert.False(SoftwareIdentity.IsRelease(""));
        Assert.Equal("", SoftwareIdentity.ReleaseNote("0.3.0+bea947c"));
        Assert.Contains("tagged release", SoftwareIdentity.ReleaseNote("0.2.0-dev+bea947c"));

        // the binary that is running knows which of these it is
        Assert.Contains(SoftwareIdentity.BuildState, new[] { "clean", "dirty", "unknown" });
        // for any version (0.x today, 1.0.0 after the EMC32 comparison is done — roadmap T-2), it starts with X.Y.Z
        Assert.Matches(@"^\d+\.\d+\.\d+", SoftwareIdentity.Version);
        Assert.True(SoftwareIdentity.IsRelease("1.0.0+0123abc"));
        Assert.False(SoftwareIdentity.IsRelease("1.0.0-rc.1+0123abc"));
        Assert.Equal(SoftwareIdentity.Version, new TestSession().SoftwareVersion);

        var release = new TestSession { Id = "S-REL", SoftwareVersion = "0.3.0+abc" };
        Assert.DoesNotContain("Unreleased build", SessionReport.Html(release));
    }
}
