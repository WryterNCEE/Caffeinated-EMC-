using System.Globalization;
using System.IO;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers;
using Caffeinated.Drivers.Keysight;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// A conducted-emissions record is a record the same as the others. The walker that every verifier uses finds it one
/// level down. It is closed through the audit log and the anchor, read back in full, amended by a note, and archived
/// in full. <c>caffeinated-selftest --verify</c> reports it by its folder.
/// </summary>
public sealed class ConductedRecordTests
{
    private static readonly Dictionary<string, EmissionsFactor> Factors = new(StringComparer.OrdinalIgnoreCase)
    {
        ["LISN"] = new() { Name = "LISN", Kind = EmissionsFactorKind.CableLoss, Points = { new CorrectionPoint(9e3, 0.3), new CorrectionPoint(40e6, 0.3) } },
        ["Limiter"] = new() { Name = "Limiter", Kind = EmissionsFactorKind.FilterLoss, Points = { new CorrectionPoint(9e3, 10), new CorrectionPoint(40e6, 10) } },
    };

    // invented lines, never a table of a standard
    private static readonly Dictionary<string, LimitLine> Limits = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Test QP"] = new() { Name = "Test QP", Points = { new(100e3, 80), new(600e3, 80), new(600e3, 74), new(40e6, 74) } },
        ["Test AV"] = new() { Name = "Test AV", Points = { new(100e3, 66), new(600e3, 66), new(600e3, 60), new(40e6, 60) } },
    };

    private static ConductedTemplate Template()
    {
        var t = ConductedPresets.All.First(p => p.Id == "fcc-15-207-class-a").Build();
        t.Name = "Record check";
        t.Factors = new List<string> { "LISN", "Limiter" };
        foreach (var r in t.Ranges)
        {
            r.ScanLimitName = "Test QP";
            r.AverageLimitName = "Test AV";
            foreach (var f in r.Finals) f.LimitName = f.Detector == EmissionsDetector.QuasiPeak ? "Test QP" : "Test AV";
        }
        return t;
    }

    private sealed class Operator : IConductedOperator
    {
        public bool ConfirmLine(string line, int index, int count) => true;
        public void Progress(string message) { }
        public bool? AlignFirst(EmiAlignment alignment) => false;
    }

    private static ConductedRun RunOnTheTwin()
    {
        var bench = new VirtualBench();
        var t = Template();
        ConductedRehearsal.Stage(bench.Mxe, t, Factors, Limits);
        bench.Mxe.EmiSetsBit12 = true;
        var profile = new DeviceProfile { Name = "MXE", Class = DeviceClass.EmiReceiver, TransportUri = "virtual://mxe", Quirks = { ["settleMs"] = "0", ["timeoutMs"] = "10000" } };
        using var rx = new MxeConducted(profile, TransportFactory.Create("virtual://mxe", bench));
        rx.Connect();
        return new ConductedRunner(Factors, Limits).Run(t, rx, new Operator(), new ConductedRun { Simulated = true, Eut = "box", Operator = "kb" });
    }

    [Fact]
    public void A_conducted_record_is_found_one_level_down_verified_read_back_whole_noted_and_archived_whole()
    {
        var run = RunOnTheTwin();
        Assert.Equal("PASS", run.Verdict);

        var root = Path.Combine(Path.GetTempPath(), "caffeinated-ce-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var anchor = Path.Combine(root, "anchor");
            var dir = ConductedRecords.Save(data, run, audit, anchor);
            Assert.EndsWith("REHEARSAL", dir);
            Assert.Equal(Path.Combine(data.Results, ConductedRecords.FolderName), Path.GetDirectoryName(dir));

            // the walker that every verifier uses sees the record, not the Conducted folder
            Assert.Equal(new[] { dir }, SessionIntegrity.RecordFoldersIn(data.Results));
            var verified = SessionIntegrity.Verify(dir, audit, anchor);
            Assert.True(verified.Ok, verified.Describe());
            Assert.False(verified.NotInAuditLog);
            Assert.Empty(SessionIntegrity.AnchoredButMissing(anchor, data.Results, SessionArchive.ArchiveRoot(data)));

            // read back in full: the points come from the scan CSVs (conducted.json keeps their count)
            var back = ConductedRecords.Load(dir);
            Assert.Equal(run.Lines.Count, back.Lines.Count);
            Assert.Equal(run.Lines[0].PeakPoints.Count, back.Lines[0].PeakPoints.Count);
            Assert.Equal(run.Lines[0].AveragePoints.Count, back.Lines[0].AveragePoints.Count);
            Assert.Equal(run.Lines[0].PeakPoints[10].CorrectedDb, back.Lines[0].PeakPoints[10].CorrectedDb, 2);
            Assert.Equal(run.Finals.Count, back.Finals.Count);

            // a note: an amended report next to the issued report, and the issued report does not change
            var issued = File.ReadAllText(Path.Combine(dir, "report.html"));
            SessionAmendments.AddNote(dir, "kb", "LISN earth strap re-seated before line N", audit, anchor);
            var amended = Path.Combine(dir, SessionReport.AmendmentName(1));
            Assert.Equal(amended, SessionReport.LatestIn(dir));
            var html = File.ReadAllText(amended);
            Assert.Contains("amendment 1", html);
            Assert.Contains("earth strap re-seated", html);
            Assert.Equal(issued, File.ReadAllText(Path.Combine(dir, "report.html")));
            Assert.True(SessionIntegrity.Verify(dir, audit, anchor).Ok);

            // the verifier of the self-test names it by its folder
            var console = Console.Out;
            var output = new StringWriter();
            Console.SetOut(output);
            try { Assert.Equal(0, Caffeinated.SelfTest.SessionVerifyCommand.Run(data.Results, new AuditLog(data))); }
            finally { Console.SetOut(console); }
            Assert.Contains("[ OK ] " + Path.Combine(ConductedRecords.FolderName, Path.GetFileName(dir)), output.ToString());
            Assert.Contains("1 record(s) verified.", output.ToString());

            // archived in full, one level down as in Results, still verified and still anchored
            var moved = SessionArchive.Archive(data, dir, audit);
            Assert.Equal(Path.Combine(SessionArchive.ArchiveRoot(data), ConductedRecords.FolderName, Path.GetFileName(dir)), moved);
            Assert.Empty(SessionIntegrity.AnchoredButMissing(anchor, data.Results, SessionArchive.ArchiveRoot(data)));
            Assert.Equal(new[] { moved }, SessionIntegrity.RecordFoldersIn(SessionArchive.ArchiveRoot(data)));
            Assert.True(SessionIntegrity.Verify(moved, audit, anchor).Ok);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void The_records_page_and_files_are_invariant_whatever_the_threads_culture_and_a_voided_final_is_void_in_finals_csv()
    {
        var run = RunOnTheTwin();
        var voided = run.Finals[0] with { Integrity = "input overload" };
        run.Finals[0] = voided;
        var was = CultureInfo.CurrentCulture;
        CultureInfo.CurrentCulture = new CultureInfo("de-DE");
        string html, finals, scan;
        try { html = ConductedReport.Html(run); finals = ConductedRecords.FinalsCsv(run); scan = ConductedRecords.ScanCsv(run.Lines[0]); }
        finally { CultureInfo.CurrentCulture = was; }
        // with de-DE, the point count in the Scans table was "13.268" in a hashed file of the record (the desk pass of 2026-11-05)
        Assert.Contains(">13,268<", html);
        Assert.DoesNotContain("13.268", html);
        Assert.Contains("ANSI C63.4-2014 4.2.3 and 4.2.4.1", html);
        Assert.DoesNotContain("8.3.2", html);
        Assert.DoesNotContain("10.2.8.4", html);
        var row = finals.Split('\n').First(l => l.StartsWith(voided.Line + ",", StringComparison.Ordinal));
        Assert.Contains(",void (decides nothing),", row);
        Assert.DoesNotContain(",pass,", row);
        Assert.Contains("0.150000,", scan);
    }

    [Fact]
    public void A_run_cut_short_is_rebuilt_from_its_journal_at_the_next_start_and_a_journal_beside_a_written_record_is_only_removed()
    {
        var run = RunOnTheTwin();
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-cej-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(root);
            var audit = new AuditLog(data);
            var anchor = Path.Combine(root, "anchor");
            var conductedRoot = ConductedRecords.Root(data);

            // the run in the form that the window writes to the journal after a line: no outcome at this time, one line, and its finals to this point
            var cut = new ConductedRun { Id = run.Id, Template = run.Template, Simulated = true, Eut = "box", Operator = "kb", StartedAt = run.StartedAt };
            cut.Lines.Add(run.Lines[0]);
            cut.Finals.AddRange(run.Finals.Where(f => f.Line == run.Lines[0].Line));
            ConductedJournal.Write(conductedRoot, cut);
            Assert.True(Directory.Exists(ConductedJournal.Folder(conductedRoot, cut)));
            Assert.Empty(SessionIntegrity.RecordFoldersIn(data.Results)); // a journal is not a record

            var startup = SessionClose.RecoverAtStartup(data.Results, audit, anchor);
            var dir = Assert.Single(startup.Recovered).Folder;
            Assert.False(Directory.Exists(ConductedJournal.Folder(conductedRoot, cut)));
            Assert.Equal("session.recovered", Assert.Single(startup.Recovered).Closed.Action);
            var back = ConductedRecords.Load(dir);
            Assert.Equal("recovered", back.Outcome);
            Assert.Equal("RECOVERED", back.Verdict);
            Assert.Single(back.Lines);
            Assert.Equal(run.Lines[0].PeakPoints.Count, back.Lines[0].PeakPoints.Count);
            Assert.Equal(cut.Finals.Count, back.Finals.Count);
            Assert.Contains(back.Warnings, w => w.Contains("rebuilt from the run's journal"));
            Assert.NotNull(back.EndedAt);
            var verified = SessionIntegrity.Verify(dir, audit, anchor);
            Assert.True(verified.Ok, verified.Describe());
            Assert.Contains("RECOVERED", File.ReadAllText(Path.Combine(dir, "report.html")));

            // a second start finds nothing to do; it removes a journal that stayed next to a written record, and does not change the record
            Assert.Empty(SessionClose.RecoverAtStartup(data.Results, audit, anchor).Recovered);
            var whole = RunOnTheTwin();
            var written = ConductedRecords.Save(data, whole, audit, anchor);
            ConductedJournal.Write(conductedRoot, whole);
            var manifest = File.ReadAllText(Path.Combine(written, SessionIntegrity.ManifestName));
            var again = SessionClose.RecoverAtStartup(data.Results, audit, anchor);
            Assert.Empty(again.Recovered);
            Assert.False(Directory.Exists(ConductedJournal.Folder(conductedRoot, whole)));
            Assert.Equal(manifest, File.ReadAllText(Path.Combine(written, SessionIntegrity.ManifestName)));
            Assert.Equal(2, SessionIntegrity.RecordFoldersIn(data.Results).Count());
        }
        finally { Directory.Delete(root, true); }
    }
}
