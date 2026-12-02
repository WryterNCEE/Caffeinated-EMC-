using System.Text;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.Emc32Import;

namespace Caffeinated.Tests;

/// <summary>
/// Roadmap R-12: the importer reads the Unit row of the cal table the same as for every other EMC32 table,
/// refuses an empty table, and counts skipped rows. A second import never replaces the data that is already
/// in CaffeinatedData. Hand-written fixtures in the EMC32 container format; no R&amp;S files.
/// </summary>
public class Emc32ImportHygieneTests
{
    private static string Folder() => Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));

    private static string WriteUtf16(string dir, string name, string content)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        File.WriteAllText(path, content, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        return path;
    }

    private static string Cal(string units, params string[] rows) =>
        "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n" +
        "[TableHeader]\r\n" +
        "Name=\tFrequency\tGenerator Level\tTransducer Level\tImmunity Level\r\n" +
        $"Unit=\t{units}\r\n\r\n" +
        "[TableValues]\r\n" + string.Concat(rows.Select(r => r + "\r\n"));

    [Fact]
    public void The_unit_row_sets_the_frequency_and_power_scale()
    {
        var dir = Folder();
        try
        {
            // GHz, dBW drive, dBm forward power: every column is converted, and nothing is assumed
            var path = WriteUtf16(dir, "Units.ReferenceCalib", Cal("GHz\tdBW\tdBm\tV/m",
                "1.0000000000E+0\t-40.000000000E+0\t40.000000000E+0\t10.000000000E+0",
                "2.0000000000E+0\t-38.000000000E+0\t43.000000000E+0\t10.000000000E+0"));
            var cal = Emc32Importer.ImportCalTables(path).Single();

            Assert.Equal(1e9, cal.Points[0].FrequencyHz, 0);
            Assert.Equal(2e9, cal.Points[1].FrequencyHz, 0);
            Assert.Equal(-10.0, cal.Points[0].GeneratorLevelDbm, 6);  // -40 dBW = -10 dBm
            Assert.Equal(10.0, cal.Points[0].ForwardPowerW, 6);       // 40 dBm = 10 W
            Assert.Equal(Rf.DbmToW(43), cal.Points[1].ForwardPowerW, 6);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Hz_and_kHz_frequency_units_are_read_too()
    {
        var dir = Folder();
        try
        {
            var hz = Emc32Importer.ImportCalTables(WriteUtf16(dir, "Hz.ReferenceCalib", Cal("Hz\tdBm\tW\tV/m",
                "80.000000000E+6\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0"))).Single();
            var khz = Emc32Importer.ImportCalTables(WriteUtf16(dir, "kHz.ReferenceCalib", Cal("kHz\tdBm\tmW\tV/m",
                "80.000000000E+3\t-11.000000000E+0\t35000.000000E+0\t10.000000000E+0"))).Single();

            Assert.Equal(80e6, hz.Points[0].FrequencyHz, 0);
            Assert.Equal(80e6, khz.Points[0].FrequencyHz, 0);
            Assert.Equal(35.0, khz.Points[0].ForwardPowerW, 6); // mW → W
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_unit_it_cannot_read_refuses_the_table_rather_than_guessing()
    {
        var dir = Folder();
        try
        {
            // forward power in volts: not a power; an import of it as watts gives an error that nothing reports
            var path = WriteUtf16(dir, "Volts.ReferenceCalib", Cal("MHz\tdBm\tV\tV/m",
                "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0"));
            var notes = new List<string>();

            Assert.Empty(Emc32Importer.ImportCalTables(path, notes.Add));
            Assert.Contains(notes, n => n.Contains("Volts") && n.Contains("NOT imported") && n.Contains(" V)"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_file_without_a_unit_row_is_read_in_emc32s_own_units()
    {
        // the pre-header files in the live dump: MHz, dBm and W, as EMC32 always wrote them
        var dir = Folder();
        try
        {
            var path = WriteUtf16(dir, "Bare.ReferenceCalib",
                "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n[TableValues]\r\n" +
                "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0\r\n");
            var cal = Emc32Importer.ImportCalTables(path).Single();
            Assert.Equal(80e6, cal.Points[0].FrequencyHz, 0);
            Assert.Equal(35.0, cal.Points[0].ForwardPowerW, 6);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void An_empty_table_is_not_imported_and_the_log_says_so()
    {
        var dir = Folder();
        try
        {
            WriteUtf16(dir, "Empty.ReferenceCalib", Cal("MHz\tdBm\tW\tV/m",
                "80.000000000E+0\t---\t---\t---",
                "90.000000000E+0\t---\t---\t---"));
            var result = Emc32Importer.ImportFolder(dir);

            Assert.DoesNotContain(result.CalTables, c => c.Name == "Empty");
            Assert.Contains(result.Log, l => l.StartsWith("Empty:") && l.Contains("no usable row") && l.Contains("all 2 row(s) unmeasured"));
            Assert.DoesNotContain(result.Log, l => l.StartsWith("Empty") && l.Contains("row(s) skipped")); // one line, not two
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Skipped_rows_are_counted_in_the_log()
    {
        var dir = Folder();
        try
        {
            WriteUtf16(dir, "Gappy.ReferenceCalib", Cal("MHz\tdBm\tW\tV/m",
                "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0",
                "90.000000000E+0\t---\t---\t---",
                "95.000000000E+0",
                "100.00000000E+0\t-10.000000000E+0\t40.000000000E+0\t10.000000000E+0"));
            var result = Emc32Importer.ImportFolder(dir);

            Assert.Equal(2, result.CalTables.Single(c => c.Name == "Gappy").Points.Count);
            Assert.Contains(result.Log, l => l.StartsWith("Gappy:") && l.Contains("2 of 4 row(s) skipped") && l.Contains("2 imported"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_full_table_logs_no_skipped_rows()
    {
        var dir = Folder();
        try
        {
            WriteUtf16(dir, "Full.ReferenceCalib", Cal("MHz\tdBm\tW\tV/m",
                "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0"));
            var result = Emc32Importer.ImportFolder(dir);
            Assert.DoesNotContain(result.Log, l => l.Contains("skipped ("));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void A_re_import_never_replaces_a_file_already_in_CaffeinatedData()
    {
        var dir = Folder();
        var store = Path.Combine(Path.GetTempPath(), "caffeinated-store-" + Guid.NewGuid().ToString("N"));
        try
        {
            WriteUtf16(dir, "Lab.ReferenceCalib", Cal("MHz\tdBm\tW\tV/m",
                "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0",
                "100.00000000E+0\t-10.000000000E+0\t40.000000000E+0\t10.000000000E+0"));
            var data = new CaffeinatedDataLayout(store);
            var audit = new AuditLog(data);

            var first = Emc32Importer.ImportFolder(dir);
            first.SaveTo(data, audit);
            Assert.Equal(1, first.Written);
            Assert.Equal(0, first.Kept);

            // the lab binds the table to its setup in Caffeinated EMC after the first import
            var file = Path.Combine(data.Tables, "Lab.cal.json");
            var edited = JsonStore.Load<CalTable>(file);
            edited.SetupHash = "bound-by-the-lab";
            JsonStore.Save(file, edited);
            var before = File.ReadAllText(file);

            var again = Emc32Importer.ImportFolder(dir);
            var log = again.SaveTo(data, audit);

            Assert.Equal(before, File.ReadAllText(file));                 // not changed, byte for byte
            Assert.Equal("bound-by-the-lab", JsonStore.Load<CalTable>(file).SetupHash);
            Assert.Equal(0, again.Written);
            Assert.Equal(1, again.Kept);
            Assert.Contains(again.Log, l => l.StartsWith("Lab:") && l.Contains("kept as it is") && l.Contains("NOT written"));
            Assert.Contains(File.ReadAllLines(log), l => l.Contains("kept: 1"));

            // and the audit log shows one creation, no overwrite
            var lines = audit.Read();
            Assert.Single(lines, e => e.Action == "cal-table.created" && e.Subject == "Lab");
            Assert.DoesNotContain(lines, e => e.Action == "cal-table.saved" && e.Subject == "Lab" && e.Detail == "imported from EMC32");
            Assert.Contains(lines, e => e.Action == "emc32.imported" && e.Detail.StartsWith("0 written, 1 kept"));
        }
        finally
        {
            Directory.Delete(dir, true);
            if (Directory.Exists(store)) Directory.Delete(store, true);
        }
    }
}
