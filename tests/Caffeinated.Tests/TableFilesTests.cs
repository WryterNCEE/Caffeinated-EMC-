using Caffeinated.Core;
using Caffeinated.Data;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap A-4: the program finds the file of a table by the name inside it, and keeps a deleted table
/// in Tables\Deleted — never overwritten there, never loaded again, logged at both paths.
/// </summary>
public class TableFilesTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-tables-" + Guid.NewGuid().ToString("N"));
    private readonly CaffeinatedDataLayout _data;
    private readonly AuditLog _audit;

    public TableFilesTests()
    {
        _data = new CaffeinatedDataLayout(_root);
        _audit = new AuditLog(_data);
    }

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private string SaveCal(string file, string name)
    {
        var path = Path.Combine(_data.Tables, file);
        JsonStore.Save(path, new CalTable { Name = name, Points = { new CalPoint(80e6, -20, 10, 3) } });
        return path;
    }

    [Fact]
    public void A_table_is_found_by_the_name_inside_its_file_not_by_the_file_name()
    {
        var imported = SaveCal("emc32 import 1.cal.json", "Chamber 3 V/m");
        SaveCal("Other.cal.json", "Other");

        Assert.Equal(new[] { imported }, TableFiles.Named(_data.Tables, "*.cal.json", "chamber 3 v/m"));
        Assert.Empty(TableFiles.Named(_data.Tables, "*.corr.json", "Chamber 3 V/m"));
        Assert.Empty(TableFiles.Named(Path.Combine(_root, "missing"), "*.cal.json", "x"));
    }

    [Fact]
    public void Two_tables_deleted_in_the_same_second_are_both_kept_and_neither_is_loaded()
    {
        var a = SaveCal("a.cal.json", "Same");
        var b = SaveCal("A copy.cal.json", "Same B");
        // two files with one file name, deleted with a moment between them
        var first = TableFiles.MoveToDeleted(_data, a, "cal-table", "Same", _audit);
        var again = SaveCal("a.cal.json", "Same");
        var second = TableFiles.MoveToDeleted(_data, again, "cal-table", "Same", _audit);
        TableFiles.MoveToDeleted(_data, b, "cal-table", "Same B", _audit);

        Assert.NotEqual(first, second);
        Assert.Equal(3, Directory.GetFiles(TableFiles.DeletedRoot(_data)).Length);
        var store = LabStore.Load(_data);
        Assert.Empty(store.Cals);
        Assert.Empty(store.Problems);

        var entries = _audit.ReadChecked().Entries;
        Assert.Equal(3, entries.Count(e => e.Action == "cal-table.deleted"));
        Assert.Equal(3, entries.Count(e => e.Action == "cal-table.kept"));
        Assert.All(entries.Where(e => e.Action == "cal-table.kept"), e => Assert.Equal("-", e.Before));
    }

    [Fact]
    public void Deleting_a_file_that_is_gone_is_an_error_not_a_silent_log_line()
    {
        Assert.Throws<FileNotFoundException>(() =>
            TableFiles.MoveToDeleted(_data, Path.Combine(_data.Tables, "gone.cal.json"), "cal-table", "gone", _audit));
        Assert.Empty(_audit.ReadChecked().Entries);
    }
}
