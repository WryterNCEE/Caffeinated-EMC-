using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-9 (second part): the record keeps the calibration method and the uniformity report
/// behind each cal table. A record rebuilt from its journal after a crash has its snapshot
/// and its completed header, the same as any other record.
/// </summary>
public class SnapshotContentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-snap-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    [Fact]
    public void The_method_file_and_uniformity_report_go_into_the_record_and_read_back()
    {
        var data = new CaffeinatedDataLayout(Path.Combine(_root, "CaffeinatedData"));
        var method = CalMethodLibrary.All(data).First();   // a shipped preset
        var cal = new CalTable { Name = "UFA 18 V/m", Method = method.Name, Points = { new CalPoint(80e6, -20, 10, 0) } };
        Directory.CreateDirectory(data.Tables);
        var stem = CaffeinatedDataLayout.SafeFile(cal.Name);
        File.WriteAllText(Path.Combine(data.Tables, stem + ".uniformity.json"), "{\"Name\":\"UFA 18 V/m\"}");
        File.WriteAllText(Path.Combine(data.Tables, stem + ".uniformity.csv"), "frequency_hz,position\n80000000,P01\n");

        var snapshot = new SessionSnapshot { Template = new TestTemplate { Name = "T" }, CalTables = { cal } };
        SnapshotAttachments.AddFor(snapshot, data);

        Assert.Single(snapshot.CalibrationMethods, m => m.Id == method.Id);
        Assert.Equal(2, snapshot.Attachments.Count);

        var dir = SessionExport.Write(new TestSession { Id = "S-SNAP", Operator = "t" }, Path.Combine(_root, "Results"), snapshot);
        var back = SessionSnapshotFiles.Load(Path.Combine(dir, "snapshot"))!;
        Assert.Single(back.CalTables);                       // "method-" files are not read as cal tables
        Assert.Equal(method.Name, back.CalibrationMethods.Single().Name);
        Assert.Contains("P01", back.Attachments[SnapshotAttachments.UniformityPrefix + stem + ".csv"]);
        Assert.True(SessionIntegrity.Verify(dir).Ok);        // the new files are in the manifest

        var report = File.ReadAllText(Path.Combine(dir, "report.html"));
        Assert.Contains("method file and uniformity report in snapshot/", report);
    }

    [Fact]
    public void A_cal_table_with_no_method_or_report_adds_nothing()
    {
        var data = new CaffeinatedDataLayout(Path.Combine(_root, "CaffeinatedData"));
        var snapshot = new SessionSnapshot { CalTables = { new CalTable { Name = "EMC32 import" } } };
        SnapshotAttachments.AddFor(snapshot, data);
        Assert.Empty(snapshot.CalibrationMethods);
        Assert.Empty(snapshot.Attachments);
    }

    [Fact]
    public void A_record_rebuilt_after_a_crash_has_its_snapshot_and_completed_header()
    {
        var results = Path.Combine(_root, "Results");
        var session = new TestSession { Id = "S-CRASH", Operator = "t", Details = new RunDetails { Eut = "Widget" } };
        var snapshot = new SessionSnapshot
        {
            Template = new TestTemplate { Name = "T crash" },
            Setups = { new HardwareSetup { Name = "Setup A" } }
        };

        using (var journal = new SessionJournal(results, session, snapshot))
        {
            // what the runner fills in after the instruments answer
            session.StartedAt = new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero);
            session.SetupHash = "0123456789abcdef";
            session.PlanIssues = new List<string> { "Warning: the cal is old" };
            session.InstrumentManifest = new List<string> { "ROHDE&SCHWARZ,SML03,123,1.0" };
            journal.OnHeader(session);
            journal.OnPoint(new PointResult(80e6, "Face 1 / V", "seg", -20, 10, 10, 0, PointVerdict.Pass));
        } // no Complete(): the process died here

        var dir = SessionJournal.RecoverAll(results).Recovered.Single();
        var back = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
        Assert.Equal(new DateTimeOffset(2026, 9, 23, 12, 0, 0, TimeSpan.Zero), back.StartedAt);
        Assert.Equal("0123456789abcdef", back.SetupHash);
        Assert.Equal("Warning: the cal is old", back.PlanIssues.Single());
        Assert.Equal("ROHDE&SCHWARZ,SML03,123,1.0", back.InstrumentManifest.Single());
        Assert.Equal("Widget", back.Details.Eut);
        Assert.Single(back.Points);

        var snap = SessionSnapshotFiles.Load(Path.Combine(dir, "snapshot"));
        Assert.NotNull(snap);                                // the recovered record repeats the same as any other record
        Assert.Equal("T crash", snap!.Template.Name);
        Assert.Equal("Setup A", snap.Setups.Single().Name);
    }
}
