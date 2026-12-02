using System.IO;
using System.Windows;
using Caffeinated.App;
using Caffeinated.Data;

namespace Caffeinated.App.Tests;

/// <summary>
/// Roadmap A-4, on the data of the simulated bench: a table is read in a read-only view. It is deleted only
/// after the program tells the operator who uses it — and then it is kept in Tables\Deleted, and logged.
/// A calibration never replaces a table of the same name before it asks.
/// </summary>
[Collection(RunSafetyCollection.Name)]
public sealed class TableActionsTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-app-a4-" + Guid.NewGuid().ToString("n"));
    private readonly CaffeinatedDataLayout _data;
    private readonly MainViewModel _vm;

    public TableActionsTests()
    {
        _data = new CaffeinatedDataLayout(_root);
        SampleData.Seed(_data, new AuditLog(_data));
        _vm = new MainViewModel(_data, new AppSettings());
    }

    public void Dispose()
    {
        Dialogs.Handler = null;
        Caffeinated.Drivers.TransportTrace.Current?.Dispose();
        Caffeinated.Drivers.TransportTrace.Current = null;
        try { if (Directory.Exists(_root)) Directory.Delete(_root, true); } catch (IOException) { }
    }

    private TreeNode CalNode() => _vm.Tree.SelectMany(n => n.Children).Single(n => n.Kind == TreeNodeKind.CalTable);

    [Fact]
    public void The_view_shows_every_point_who_uses_the_table_and_its_file()
    {
        var node = CalNode();
        var cal = (Caffeinated.Core.CalTable)node.Item!;
        var view = _vm.ViewOf(node)!;

        Assert.Contains(cal.Name, view.Title);
        Assert.Equal(cal.Points.Count, view.Rows.Count);
        Assert.Equal(view.Columns.Count, view.Rows[0].Length);
        var usedBy = view.Summary.Single(s => s.Label == "Used by").Value;
        Assert.Contains("SIM 61000-4-3", usedBy);
        Assert.Contains("sim-cal-18vm.cal.json", view.Summary.Single(s => s.Label == "File").Value, StringComparison.OrdinalIgnoreCase);

        var csv = view.ToCsv().Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal("MHz,Generator dBm,Forward W,Reflected W,Headroom dB,Achieved,Saturation drop dB", csv[0]);
        Assert.Equal(cal.Points.Count + 1, csv.Length);
        Assert.DoesNotContain("—", csv[1]);                         // a missing value is an empty cell
    }

    [Fact]
    public void Deleting_a_table_in_use_says_so_then_keeps_the_file_in_Deleted_and_logs_both_ends()
    {
        var node = CalNode();
        var cal = (Caffeinated.Core.CalTable)node.Item!;
        var question = _vm.DeleteQuestion(node)!;
        Assert.Contains("in use", question);
        Assert.Contains("SIM 61000-4-3", question);
        Assert.Contains("Tables\\Deleted", question);

        var original = TableFiles.Named(_data.Tables, "*.cal.json", cal.Name).Single();
        var hash = AuditLog.HashOf(original);
        var said = _vm.DeleteTable(node);

        Assert.False(File.Exists(original));
        var kept = Assert.Single(Directory.GetFiles(TableFiles.DeletedRoot(_data)));
        Assert.Equal(hash, AuditLog.HashOf(kept));
        Assert.Contains(Path.GetFileName(kept), said);
        Assert.DoesNotContain(_vm.Cals, c => c.Name == cal.Name);
        Assert.DoesNotContain(_vm.Tree.SelectMany(n => n.Children), n => n.Kind == TreeNodeKind.CalTable);

        var log = new AuditLog(_data).ReadChecked().Entries;
        var deleted = log.Single(e => e.Action == "cal-table.deleted");
        var keptEntry = log.Single(e => e.Action == "cal-table.kept");
        Assert.True(AuditLog.SameHash(deleted.Before, hash));
        Assert.Equal("-", deleted.After);
        Assert.True(AuditLog.SameHash(keptEntry.After, hash));

        // the loader does not see it now; a new start agrees
        Assert.DoesNotContain(LabStore.Load(_data).Cals, c => c.Name == cal.Name);
    }

    [Fact]
    public async Task Delete_is_refused_while_a_run_holds_the_bench()
    {
        var node = CalNode();
        var file = TableFiles.Named(_data.Tables, "*.cal.json", ((Caffeinated.Core.CalTable)node.Item!).Name).Single();
        string? refusal = null;
        Dialogs.Handler = (text, caption, buttons) =>
        {
            if (caption.Contains("Operator action") && refusal is null)
            {
                try { _vm.DeleteTable(node); refusal = "(deleted)"; }
                catch (InvalidOperationException ex) { refusal = ex.Message; }
            }
            return buttons is MessageBoxButton.YesNo or MessageBoxButton.YesNoCancel ? MessageBoxResult.Yes : MessageBoxResult.OK;
        };

        _vm.Run.RunCommand.Execute(null);
        var deadline = DateTime.UtcNow.AddSeconds(60);
        do await Task.Delay(50); while (_vm.Run.IsRunning && DateTime.UtcNow < deadline);

        Assert.NotNull(refusal);
        Assert.Contains("in progress", refusal);
        Assert.True(File.Exists(file));
        Assert.False(Directory.Exists(TableFiles.DeletedRoot(_data)));
    }

    [Fact]
    public async Task A_calibration_under_a_name_already_used_asks_and_No_keeps_the_table()
    {
        var existing = _vm.Cals.Single();
        var file = TableFiles.Named(_data.Tables, "*.cal.json", existing.Name).Single();
        var hash = AuditLog.HashOf(file);
        var asked = new List<string>();
        Dialogs.Handler = (text, caption, _) => { asked.Add(caption); return MessageBoxResult.No; };

        _vm.Calibrate.CalName = existing.Name.ToLowerInvariant();   // the same file on Windows
        _vm.Calibrate.RunCalCommand.Execute(null);
        var deadline = DateTime.UtcNow.AddSeconds(30);
        while ((_vm.Calibrate.IsRunning || asked.Count == 0) && DateTime.UtcNow < deadline) await Task.Delay(20);

        Assert.Contains("Caffeinated EMC — Replace calibration table", asked);
        Assert.StartsWith("Not run", _vm.Calibrate.Status);
        Assert.Equal(hash, AuditLog.HashOf(file));
        Assert.False(_vm.Calibrate.IsRunning);
    }
}
