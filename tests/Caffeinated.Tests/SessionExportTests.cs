using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

public class SessionExportTests
{
    private static TestSession MakeSession()
    {
        var s = new TestSession
        {
            Id = "S-TEST-0001",
            TemplateId = "T1",
            Operator = "tester",
            AmbientTempC = "23.1",
            HumidityPct = "44"
        };
        s.Log("run.start", "unit test");
        s.Points.Add(new PointResult(80e6, "V,h=1.5m", "80-1000M", -11.0, 35.0, 34.8, 0.4, PointVerdict.Pass));
        s.Points.Add(new PointResult(81e6, "V,h=1.5m", "80-1000M", -10.9, 35.2, 30.1, 0.5, PointVerdict.Degraded) { FieldVm = 3.127 });
        s.Outcome = "completed";
        return s;
    }

    [Fact]
    public void Writes_documented_session_folder_layout()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var dir = SessionExport.Write(MakeSession(), root);

            Assert.Equal(Path.Combine(root, "S-TEST-0001"), dir);
            Assert.True(File.Exists(Path.Combine(dir, "session.json")));
            Assert.True(File.Exists(Path.Combine(dir, "points.csv")));
            Assert.True(File.Exists(Path.Combine(dir, "events.log")));
            Assert.True(File.Exists(Path.Combine(dir, "report.html")));

            var reloaded = JsonStore.Load<TestSession>(Path.Combine(dir, "session.json"));
            Assert.Equal("23.1", reloaded.AmbientTempC);
            Assert.Equal("44", reloaded.HumidityPct);
            Assert.Equal(2, reloaded.Points.Count);
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void Points_csv_contract_is_frozen()
    {
        // Downstream analysis depends on these exact names in this exact order (design-plan §7.5).
        // v1 ended at `verdict`; `eut_verdict` was APPENDED for P1.5 and `field_vm` for the
        // field-probe witness — the one permitted type of change. If this assertion breaks
        // in a different way, you break the frozen contract — do not do that.
        Assert.Equal(
            "frequency_hz,position,segment,set_level_dbm,expected_forward_w,measured_forward_w,reflected_w,verdict,eut_verdict,field_vm",
            SessionExport.PointsCsvHeader);

        var csv = SessionExport.PointsCsv(MakeSession());
        var lines = csv.TrimEnd().Split('\n').Select(l => l.TrimEnd('\r')).ToArray();

        Assert.Equal(3, lines.Length);
        Assert.Equal(SessionExport.PointsCsvHeader, lines[0]);
        // position contains a comma → must be quoted; numbers invariant-culture
        // no probe reading → an EMPTY field, never 0: an unknown field is not a field of zero
        Assert.Equal("80000000,\"V,h=1.5m\",80-1000M,-11.00,35.000,34.800,0.400,Pass,NotMonitored,", lines[1]);
        Assert.Equal("81000000,\"V,h=1.5m\",80-1000M,-10.90,35.200,30.100,0.500,Degraded,NotMonitored,3.127", lines[2]);
    }

    [Fact]
    public void Html_report_carries_identity_verdicts_and_escapes_content()
    {
        var s = MakeSession();
        s.Log("eut.observation", "display <flicker> & reboot"); // must be HTML-escaped
        var html = SessionReport.Html(s);

        Assert.Contains("S-TEST-0001", html);
        Assert.Contains(s.SoftwareVersion, html);
        Assert.Contains("23.1", html); // the ambient temp is there (the ° itself becomes an entity)
        Assert.Contains(">1<", html); // one Pass, one Degraded in the summary row
        Assert.Contains("display &lt;flicker&gt; &amp; reboot", html);
        Assert.DoesNotContain("display <flicker>", html);
        Assert.Contains("<svg", html); // the inline chart is there for 2+ points
    }

    [Fact]
    public void Events_log_carries_software_identity_header()
    {
        var log = SessionExport.EventsLog(MakeSession());
        Assert.StartsWith("# Caffeinated EMC session S-TEST-0001  software=", log);
        Assert.Contains("run.start\tunit test", log);
    }
}
