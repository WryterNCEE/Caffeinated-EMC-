using System.Text;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.Emc32Import;

namespace Caffeinated.Tests;

/// <summary>
/// From the 2026-10-05 review: a cal table can never have the name "", which is the word of the
/// editor for "no cal table". This is true for a table from an EMC32 file with no name of its own
/// and for a table from a file in the data folder. The fixtures are hand-written in the EMC32
/// container format; there are no R&amp;S files.
/// </summary>
public class ImportReviewTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "caffeinated-import-review-" + Guid.NewGuid().ToString("n"));

    public void Dispose()
    {
        if (Directory.Exists(_root)) Directory.Delete(_root, true);
    }

    private static string Cal(params string[] rows) =>
        "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n" +
        "[TableHeader]\r\n" +
        "Name=\tFrequency\tGenerator Level\tTransducer Level\tImmunity Level\r\n" +
        "Unit=\tMHz\tdBm\tW\tV/m\r\n\r\n" +
        "[TableValues]\r\n" + string.Concat(rows.Select(r => r + "\r\n"));

    [Fact]
    public void An_EMC32_file_with_no_name_of_its_own_is_named_after_its_folder()
    {
        Assert.Equal("Chamber A", Emc32Importer.NameOf(Path.Combine(_root, "System", "Chamber A.ReferenceCalib")));
        Assert.Equal("Reference Calibrations (ReferenceCalib, unnamed file)",
            Emc32Importer.NameOf(Path.Combine(_root, "System", "Reference Calibrations", ".ReferenceCalib")));

        // After the import, such a file is a table with a name. It is never the "" that an unbound band looks for.
        var dir = Path.Combine(_root, "System", "Reference Calibrations");
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, ".ReferenceCalib");
        File.WriteAllText(path, Cal(
            "80.000000000E+0\t-10.000000000E+0\t50.000000000E+0\t10.000000000E+0",
            "100.00000000E+0\t-9.0000000000E+0\t55.000000000E+0\t10.000000000E+0"), new UnicodeEncoding(false, true));
        var notes = new List<string>();

        var tables = Emc32Importer.ImportCalTables(path, notes.Add);

        Assert.NotEmpty(tables);
        Assert.All(tables, t => Assert.False(string.IsNullOrWhiteSpace(t.Name)));
        Assert.StartsWith("Reference Calibrations (ReferenceCalib, unnamed file)", tables[0].Name);
        Assert.Contains(notes, n => n.Contains("has no name of its own"));
    }

    [Fact]
    public void A_table_without_a_name_in_the_data_folder_is_left_out_and_said()
    {
        var data = new CaffeinatedDataLayout(_root);
        JsonStore.Save(Path.Combine(data.Tables, "good.cal.json"), new CalTable { Name = "good" });
        // An older import left this: Tables\.cal.json, a table with the name "".
        JsonStore.Save(Path.Combine(data.Tables, ".cal.json"), new CalTable { Name = "" });
        JsonStore.Save(Path.Combine(data.Tables, "blank.corr.json"), new CorrectionTable { Name = " " });

        var store = LabStore.Load(data);

        Assert.Equal("good", Assert.Single(store.Cals).Name);
        Assert.Empty(store.Corrections);
        Assert.Contains(store.Problems, p => p.File.EndsWith(".cal.json", StringComparison.Ordinal) && p.Reason.Contains("has no name"));
        Assert.Contains(store.Problems, p => p.File.EndsWith("blank.corr.json", StringComparison.Ordinal) && p.Reason.Contains("has no name"));
        Assert.True(File.Exists(Path.Combine(data.Tables, ".cal.json")));   // the file stays where it is: the program deletes nothing
    }
}
