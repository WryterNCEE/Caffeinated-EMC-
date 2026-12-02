using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap S-12: the report contains the items that IEC 61000-4-3 clause 10 and ISO 11452-1 6.1 / 6.5
/// ask for. The items are: associated equipment, monitoring, placement, special conditions, the
/// performance level of the requestor, deviations (stated and noticed), and photos of the setup.
/// </summary>
public class ReportContentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-s12-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static RunDetails Details() => new()
    {
        Eut = "Widget 3000", AssociatedEquipment = "laptop Dell 5420 s/n 7Q2", Monitoring = "camera on the display",
        Placement = "front face on the UFA plane, centred; 0.8 m table; not grounded", SpecialConditions = "shielded USB, 1 m",
        PerformanceLevel = "no reset, display readable", Deviations = "80 % AM at 2 Hz instead of 1 kHz, per the customer's plan"
    };

    [Fact]
    public void The_clause_10_items_are_in_the_report()
    {
        var html = SessionReport.Html(new TestSession { Id = "S-C10", Outcome = "completed", Details = Details() }, new SessionSnapshot());
        Assert.Contains("laptop Dell 5420 s/n 7Q2", html);
        Assert.Contains("camera on the display", html);
        Assert.Contains("front face on the UFA plane", html);
        Assert.Contains("shielded USB, 1 m", html);
        Assert.Contains("no reset, display readable", html);
        Assert.Contains("Stated for this test: 80 % AM at 2 Hz instead of 1 kHz, per the customer&#39;s plan.", html);
        Assert.Contains("Caffeinated EMC noted none", html);
    }

    [Fact]
    public void Deviations_CaffeinatedEMC_can_see_are_listed_beside_what_the_lab_states()
    {
        var world = new TestWorld();
        world.Template.Margins.OverExpectationTripDb = 6;              // loosened
        world.Template.Levelling = PlaybackLevelling.GeneratorLevel;   // replay chosen
        world.Cal.SaturationOverride = "amplifier replaced, check repeated on 2026-09-30";
        world.Cal.SetupHash = "0000000000000000";                      // recorded on another setup
        var html = SessionReport.Html(new TestSession { Id = "S-DEV", Outcome = "completed" }, world.BuildPlan().Snapshot);

        Assert.Contains("Stated for this test: none stated.", html);
        Assert.Contains("safety margins loosened", html);
        Assert.Contains("replayed rather than levelled on forward power", html);
        Assert.Contains("despite saturation-check failures", html);
        Assert.Contains("recorded on a different hardware setup than the one used", html);
    }

    [Fact]
    public void Setup_photos_are_copied_into_the_record_and_shown()
    {
        Directory.CreateDirectory(_root);
        var photo = Path.Combine(_root, "front view.png");
        File.WriteAllBytes(photo, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        var details = Details();
        details.SetupPhotos = new List<string> { photo, Path.Combine(_root, "gone.jpg") };
        var session = new TestSession { Id = "S-PHOTO", Outcome = "completed", Details = details };

        var dir = SessionExport.Write(session, Path.Combine(_root, "Results"));

        Assert.True(File.Exists(Path.Combine(dir, "photos", "front view.png")));
        var back = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
        Assert.Equal(new[] { "photos/front view.png" }, back.Details.SetupPhotos);   // the record names its copy, not the path on this PC
        Assert.Contains(back.Events, e => e.Type == "photo.missing" && e.Detail.EndsWith("gone.jpg"));
        Assert.Contains("<img src='photos/front view.png'", File.ReadAllText(Path.Combine(dir, "report.html")));
        Assert.True(SessionIntegrity.Verify(dir).Ok);                                 // the manifest covers the photo
    }

    [Fact]
    public void A_copy_of_the_details_does_not_share_the_photo_list()
    {
        var d = Details();
        d.SetupPhotos.Add("a.jpg");
        var copy = d.Copy();
        copy.SetupPhotos.Add("b.jpg");
        Assert.Single(d.SetupPhotos);
    }
}
