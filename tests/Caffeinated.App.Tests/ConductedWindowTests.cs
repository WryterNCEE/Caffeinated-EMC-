using System.IO;
using Caffeinated.App;
using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// The model of the Conducted emissions window on the simulated MXE: what it says is necessary for a template, the rehearsal
/// from Run to record, the LISN prompts, the examples edited into the lab's own templates, and the reports made from a record.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class ConductedWindowTests : IDisposable
{
    private readonly string _temp = Path.Combine(Path.GetTempPath(), "caffeinated-app-ce-" + Guid.NewGuid().ToString("n"));
    private readonly CaffeinatedDataLayout _data;

    public ConductedWindowTests()
    {
        _data = new CaffeinatedDataLayout(_temp);
        EmissionsFactor Flat(string name, EmissionsFactorKind kind, double db) => new()
        {
            Name = name, Kind = kind, Points = { new CorrectionPoint(9e3, db), new CorrectionPoint(40e6, db) }
        };
        JsonStore.Save(Path.Combine(_data.Tables, "LISN.factor.json"), Flat("LISN", EmissionsFactorKind.CableLoss, 0.3));
        JsonStore.Save(Path.Combine(_data.Tables, "Limiter.factor.json"), Flat("Limiter", EmissionsFactorKind.FilterLoss, 10));
        JsonStore.Save(Path.Combine(_data.Tables, "Cable.factor.json"), Flat("Cable", EmissionsFactorKind.CableLoss, 0.2));
        // invented limit lines (never a table of a standard): a step at 600 kHz, the same as the mains lines have
        JsonStore.Save(Path.Combine(_data.Tables, "Test QP.limit.json"), new LimitLine
        {
            Name = "Test QP", Points = { new(100e3, 80), new(600e3, 80), new(600e3, 74), new(40e6, 74) }
        });
        JsonStore.Save(Path.Combine(_data.Tables, "Test AV.limit.json"), new LimitLine
        {
            Name = "Test AV", Points = { new(100e3, 66), new(600e3, 66), new(600e3, 60), new(40e6, 60) }
        });
        Template("Bench mains", "Cable");
    }

    public void Dispose()
    {
        try { if (Directory.Exists(_temp)) Directory.Delete(_temp, true); } catch (IOException) { }
    }

    private void Template(string name, params string[] factors)
    {
        var t = ConductedPresets.All.First(p => p.Id == "fcc-15-207-class-a").Build();
        t.Name = name;
        t.Factors = new[] { "LISN", "Limiter" }.Concat(factors).ToList();
        foreach (var r in t.Ranges)
        {
            r.ScanLimitName = "Test QP";
            r.AverageLimitName = "Test AV";
            foreach (var f in r.Finals) f.LimitName = f.Detector == EmissionsDetector.QuasiPeak ? "Test QP" : "Test AV";
        }
        JsonStore.Save(Path.Combine(_data.Templates, CaffeinatedDataLayout.SafeFile(name) + ".conducted.json"), t);
    }

    private ConductedViewModel NewVm() => new(_data, new AppSettings(), new AuditLog(_data));

    [Fact]
    public void A_template_whose_tables_are_all_in_CaffeinatedData_is_ready_and_lists_each_table_found()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Bench mains");

        Assert.True(vm.Plan!.Ok);
        Assert.Empty(vm.PlanProblems);
        Assert.Equal(new[] { "LISN", "Limiter", "Cable", "Test QP", "Test AV" }, vm.Tables.Select(t => t.Name).Distinct());
        Assert.All(vm.Tables, t => Assert.True(t.Found));
        Assert.True(vm.RunCommand.CanExecute(null));
        Assert.Contains("rehearse", vm.Summary);
        // the correction chain: LISN, limiter and cable are each a box with its table, and then the receiver
        var chain = Assert.Single(vm.Chains);
        Assert.Equal(new[] { "LISN +", "LIMITER +", "CABLE +", "RECEIVER" }, chain.Nodes.Select(n => n.Role));
        Assert.All(chain.Nodes, n => Assert.True(n.Ok));
        Assert.Contains(vm.TemplateChips, c => c.Text.StartsWith("✔ ready"));
        Assert.Contains(vm.TemplateChips, c => c.Text == "lines L1, N");
    }

    [Fact]
    public void A_missing_table_is_named_and_the_run_is_not_offered()
    {
        Template("Broken", "No such cable");
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Broken");

        Assert.False(vm.Plan!.Ok);
        Assert.Contains(vm.PlanProblems, p => p.Contains("No such cable"));
        Assert.Contains(vm.Tables, t => t.Name == "No such cable" && !t.Found);
        Assert.False(vm.RunCommand.CanExecute(null));
        Assert.Equal("crit", vm.Severity);
    }

    [Fact]
    public void The_examples_are_listed_after_the_labs_own_and_Edit_on_one_saves_a_copy_as_the_labs()
    {
        var vm = NewVm();
        Assert.Equal("Bench mains", vm.Templates[0].Name);
        Assert.False(vm.Templates[0].IsExample);
        Assert.Equal(ConductedPresets.All.Count, vm.Templates.Count(t => t.IsExample));

        vm.SelectedTemplate = vm.Templates.First(t => t.IsExample);
        var exampleName = vm.SelectedTemplate.Name;
        vm.AskEditTemplate = editor =>
        {
            Assert.Contains("copy of the example", editor.Context);
            Assert.Equal(exampleName, editor.Name);
            return editor.Edited();
        };
        vm.EditTemplate(blank: false);

        Assert.Single(Directory.EnumerateFiles(_data.Templates, "*.conducted.json").Where(f => Path.GetFileName(f).StartsWith(CaffeinatedDataLayout.SafeFile(exampleName))));
        Assert.False(vm.SelectedTemplate!.IsExample);
        Assert.Equal(exampleName, vm.SelectedTemplate.Name);
        Assert.Equal(ConductedPresets.All.Count, vm.Templates.Count(t => t.IsExample)); // the example itself is still offered
        Assert.Contains(vm.LogLines, l => l.Contains("template saved"));
    }

    [Fact]
    public async Task A_rehearsal_scans_each_line_measures_the_finals_records_and_gives_the_window_back()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Bench mains");

        await vm.RunAsync();

        Assert.False(vm.IsRunning);
        Assert.True(vm.IsIdle);
        Assert.Equal("PASS", vm.LastRun!.Verdict);
        Assert.Equal(new[] { "L1", "N" }, vm.Lines.Select(l => l.Line));
        Assert.Equal(24, vm.Finals.Count); // six peaks × quasi-peak + average × two lines
        Assert.All(vm.Finals, f => Assert.True(f.Pass));
        Assert.Equal("good", vm.Severity);
        Assert.StartsWith("PASS (rehearsal)", vm.Summary);
        Assert.True(File.Exists(Path.Combine(vm.LastRecord, "report.html")));
        Assert.True(File.Exists(Path.Combine(vm.LastRecord, "scan L1.csv")));
        Assert.EndsWith("REHEARSAL", vm.LastRecord);
        Assert.Single(vm.Records);
        Assert.Equal("conducted", vm.Records[0].Kind);
        Assert.Equal(1, vm.RunFraction);
        Assert.Equal("N", vm.SelectedLine!.Line); // the chart stops on the last line that the run scanned
        Assert.Equal(12, vm.ChartFinals.Count);
        Assert.Contains(vm.LogLines, l => l.Contains("record:"));
    }

    [Fact]
    public async Task Stop_at_a_LISN_prompt_ends_the_run_aborted_with_its_record()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Bench mains");
        vm.PromptInRehearsal = true;
        var asked = new List<string>();
        vm.PromptLine = text => { asked.Add(text); return asked.Count == 1; }; // Scan for L1, Stop for N

        await vm.RunAsync();

        Assert.Equal(2, asked.Count);
        Assert.Contains("Switch the LISN to line 1 (L1)", asked[0]);
        Assert.Contains("Line 2 of 2", asked[1]);
        Assert.Equal("aborted", vm.LastRun!.Outcome);
        Assert.Single(vm.Lines);
        Assert.True(Directory.Exists(vm.LastRecord));
        Assert.False(vm.IsRunning);
        Assert.StartsWith("ABORTED (rehearsal)", vm.Summary);
    }

    [Fact]
    public async Task A_real_receiver_is_not_touched_without_a_yes()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Bench mains");
        vm.Source = ConductedViewModel.SourceNetwork;
        vm.Address = "192.0.2.10";
        var asked = "";
        vm.Confirm = (text, _) => { asked = text; return false; };

        await vm.RunAsync();

        Assert.Contains("CHANGES the receiver's settings", asked);
        Assert.Contains("switch the LISN", asked);
        Assert.Null(vm.LastRun);
        Assert.Equal("", vm.LastRecord);
        Assert.Equal("visa://TCPIP0::192.0.2.10::inst0::INSTR", vm.ReceiverUri);
    }

    [Fact]
    public async Task A_report_from_a_record_takes_the_windows_chart_for_each_line_when_the_layout_asks()
    {
        var vm = NewVm();
        vm.SelectedTemplate = vm.Templates.First(t => t.Template.Name == "Bench mains");
        await vm.RunAsync();
        var drawn = new List<string>();
        void Render(ConductedRun run, string line, string path)
        {
            drawn.Add(line);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, new byte[] { 0x89, 0x50, 0x4E, 0x47 });
        }
        var template = new ReportTemplate<ConductedReportOptions> { Name = "Results", Options = ConductedReportOptions.Results };
        template.Blocks.AddRange(ReportBlocks.From(template.Options));
        foreach (var b in template.Blocks.Where(b => b.Kind == "chart-line")) b.Settings["png"] = "true";

        var page = ReportGeneration.Conducted(_data, vm.LastRecord, template, new ReportHeader { LabName = "The lab" }, false, Render);

        Assert.Equal(new[] { "L1", "N" }, drawn);
        Assert.True(File.Exists(page));
        var html = File.ReadAllText(page);
        Assert.Contains("charts/L1.png", html);
        Assert.Contains("The lab", html);
        Assert.Equal("conducted", ReportGeneration.KindOf(vm.LastRecord));
        Assert.Equal(vm.LastRecord, ReportGeneration.NewestRecord(_data, ReportKind.Conducted));
    }

    [Fact]
    public void The_template_editor_checks_as_it_is_typed_and_hands_back_what_was_typed()
    {
        var vm = NewVm();
        var start = vm.Templates.First(t => t.Template.Name == "Bench mains").Template;
        var editor = new ConductedTemplateEditorViewModel(start, vm.Factors, vm.Limits, new[] { "Other" }, vm.Equipment);

        Assert.True(editor.CanSave);
        Assert.Equal("Ready to run", editor.Verdict);
        Assert.Empty(editor.PlanProblems);

        var range = editor.Ranges.First(r => r.Enabled);
        range.AttenuationDb = "0";
        Assert.Contains(editor.Problems, p => p.Contains("attenuation", StringComparison.OrdinalIgnoreCase));
        editor.AllowLowAttenuation = true;
        Assert.DoesNotContain(editor.Problems, p => p.Contains("attenuation", StringComparison.OrdinalIgnoreCase));

        range.StopMhz = "thirty";
        Assert.False(editor.CanSave);
        Assert.Contains(editor.Problems, p => p.Contains("'thirty'"));
        range.StopMhz = "30";
        Assert.True(editor.CanSave);

        editor.Name = "Other";
        Assert.True(editor.NameTaken);
        Assert.False(editor.CanSave);
        editor.Name = "Bench mains 2";
        editor.LineL2 = true;

        var edited = editor.Edited();
        Assert.Equal("Bench mains 2", edited.Name);
        Assert.Equal(new[] { "L1", "L2", "N" }, edited.Lines);
        Assert.True(edited.AllowLowAttenuation);
        Assert.Equal(0, edited.Ranges.First(r => r.Enabled).AttenuationDb);
        Assert.Equal(start.Id, edited.Id);
    }
}
