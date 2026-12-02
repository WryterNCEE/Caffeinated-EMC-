using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.TdkImport;

namespace Caffeinated.Tests;

public class TdkImportTests
{
    // ---- the file format (TDK Emissions Lab manual: MHz <TAB> dB, one per line) ----

    [Fact]
    public void A_two_column_file_is_one_column_in_MHz()
    {
        var columns = TdkFactorFile.Parse("30\t18.5\r\n100\t11.2\r\n1000\t24.0\r\n", "af.trf");

        var only = Assert.Single(columns);
        Assert.Equal("", only.Label);
        Assert.Equal(new[] { (30.0, 18.5), (100.0, 11.2), (1000.0, 24.0) }, only.Rows);
    }

    [Fact]
    public void Spaces_and_a_mix_of_spaces_and_tabs_are_separators_too()
    {
        // seen in the files of the lab: older .lim files are space-separated, some mix the two on one line
        var columns = TdkFactorFile.Parse("0.15 79\n0.5\t79\n156.52475 1000\n", "x.lim");
        Assert.Equal(3, Assert.Single(columns).Rows.Count);
    }

    [Fact]
    public void A_header_names_one_column_per_polarisation()
    {
        var columns = TdkFactorFile.Parse("Freq\tH\tV\n30\t16.08\t16.5\n35\t13.65\t14.0\n", "hlp.trf");

        Assert.Equal(new[] { "H", "V" }, columns.Select(c => c.Label));
        Assert.Equal(16.5, columns[1].Rows[0].Db);
    }

    [Theory]
    [InlineData("26.0 10.3 10.5\n28.0 10.7 10.6\n", "no header line")] // SAMPLEDU.TRF: which column is H?
    [InlineData("30\t15.8\n35\t13,4\n", "comma")]                         // a decimal comma, seen in an NSA file
    [InlineData("", "empty")]
    [InlineData("0\t0\n", "not a positive number")]                        // "No Transducer.trf"
    [InlineData("1000\t2+03\n", "not a number")]
    [InlineData("30\t1\t2\n40\t1\n", "column(s)")]
    public void What_cannot_be_read_without_a_guess_is_refused(string text, string why)
    {
        var ex = Assert.Throws<TdkFormatException>(() => TdkFactorFile.Parse(text, "bad.trf"));
        Assert.Contains(why, ex.Message);
    }

    // ---- factors: the sign is the kind's ----

    [Fact]
    public void A_TDK_final_table_row_is_reproduced_reading_plus_factor_plus_cable_minus_preamp()
    {
        // a row of the final table of TDK (3 m, 30 MHz-1 GHz with preamp, 2026-10-15), at 510.66 MHz:
        // QP trace 22.27 dBµV, transducer 21.90, cable 3.06, preamp 23.40 → EMI 23.83 dBµV/m
        EmissionsFactor Flat(EmissionsFactorKind kind, double db) => new()
        {
            Name = kind.ToString(), Kind = kind,
            Points = { new CorrectionPoint(500e6, db), new CorrectionPoint(520e6, db) }
        };
        var chain = new[] { Flat(EmissionsFactorKind.AntennaFactor, 21.90), Flat(EmissionsFactorKind.CableLoss, 3.06), Flat(EmissionsFactorKind.PreampGain, 23.40) };

        Assert.Equal(23.83, EmissionsLevel.Corrected(22.27, 510.66e6, chain), 2);
    }

    [Fact]
    public void Two_sweeps_joined_at_one_frequency_are_a_step_and_the_joint_reads_worse()
    {
        // the 87405A gain file of the lab, 2026-06-23: "30 24.26" then "30 24.18"
        var gain = TdkImporter.Factor(TdkFactorFile.Parse("1\t25\n30\t24.26\n30\t24.18\n100\t24.0\n", "pa.pag")[0],
                                      EmissionsFactorKind.PreampGain, "pa", null, "pa.pag");
        var loss = TdkImporter.Factor(TdkFactorFile.Parse("1\t0.5\n30\t0.81\n30\t0.90\n100\t1.0\n", "c.clf")[0],
                                      EmissionsFactorKind.CableLoss, "c", null, "c.clf");

        Assert.Equal(24.18, gain.DbAt(30e6), 6); // the smaller gain: when it is subtracted, the higher reading stays
        Assert.Equal(0.90, loss.DbAt(30e6), 6);  // the larger loss: when it is added, it gives the higher reading
        // each sweep applies on its own side of the joint
        Assert.Equal(24.18 + (24.0 - 24.18) * Math.Log(50.0 / 30) / Math.Log(100.0 / 30), gain.DbAt(50e6), 9);
        Assert.Equal(25 + (24.26 - 25) * Math.Log(10.0) / Math.Log(30.0), gain.DbAt(10e6), 9);
        Assert.Contains("30 MHz (24.26 / 24.18 dB)", TdkImporter.DescribeSteps(gain.Points));
    }

    [Fact]
    public void Factors_never_extrapolate()
    {
        var af = TdkImporter.Factor(TdkFactorFile.Parse("30\t18\n1000\t24\n", "af.trf")[0], EmissionsFactorKind.AntennaFactor, "af", null, "af.trf");
        Assert.Throws<TableRangeException>(() => af.DbAt(1.01e9));
        Assert.Throws<TableRangeException>(() => af.DbAt(29e6));
    }

    [Fact]
    public void Frequencies_that_fall_back_are_refused_not_sorted()
    {
        // an old cable file: two sweeps pasted one after the other (… 0.61, 0.62, 0.01, 0.02 …)
        var columns = TdkFactorFile.Parse("0.6\t0\n0.62\t0\n0.01\t0\n", "c.clf");
        var ex = Assert.Throws<TdkFormatException>(() => TdkImporter.Factor(columns[0], EmissionsFactorKind.CableLoss, "c", null, "c.clf"));
        Assert.Contains("must not decrease", ex.Message);
    }

    // ---- limit lines: steps, slopes, the lower limit at a transition ----

    private static LimitLine Line(string text) => TdkImporter.Limit(TdkFactorFile.Parse(text, "l.lim")[0], "l", null, "l.lim");

    [Fact]
    public void A_stepped_limit_applies_the_lower_level_at_the_step_and_each_level_on_its_side()
    {
        var line = Line("0.15 79\n0.5 79\n0.5 73\n30 73\n"); // EN 55022 class A, conducted

        Assert.Equal(79, line.DbAt(0.3e6), 9);
        Assert.Equal(73, line.DbAt(0.5e6), 9);
        Assert.Equal(73, line.DbAt(10e6), 9);
    }

    [Fact]
    public void A_sloped_limit_is_linear_in_dB_over_log_frequency()
    {
        var line = Line("0.15\t66\n0.5\t56\n"); // CISPR 32 class B QP, 0.15-0.5 MHz

        var mid = Math.Sqrt(0.15 * 0.5) * 1e6;
        Assert.Equal(61, line.DbAt(mid), 9);
    }

    [Fact]
    public void A_restricted_band_written_as_several_levels_at_one_frequency_takes_the_lowest_there()
    {
        // the FCC restricted-band files write 1000 dBµV/m (no limit) outside the bands, with a maximum of four levels at an edge
        var line = Line("75.2\t1000\n88\t1000\n88\t30\n88\t33.52\n88\t1000\n108\t1000\n");

        Assert.Equal(30, line.DbAt(88e6), 9);
        Assert.Equal(1000, line.DbAt(80e6), 9);
        Assert.Equal(1000, line.DbAt(100e6), 9);
    }

    [Fact]
    public void A_limit_line_that_goes_back_in_frequency_is_refused()
    {
        // the FCC restricted-band files of the lab: "156.52475 1000" then "152.52475 43.52" — a typo for 156.52475
        var ex = Assert.Throws<TdkFormatException>(() => Line("150.05\t1000\n156.52475 1000\n152.52475\t43.52\n156.52525\t43.52\n"));
        Assert.Contains("152.52475 MHz comes after 156.52475 MHz", ex.Message);
    }

    [Fact]
    public void Margin_is_positive_under_the_limit()
    {
        var line = Line("30\t40\n88\t40\n");
        Assert.Equal(21.81, EmissionsLevel.Margin(18.19, 40e6, line), 9);
    }

    // ---- the folder import ----

    private static string TempDir()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-tdk-" + Guid.NewGuid().ToString("n"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public void A_folder_imports_by_extension_skips_do_not_use_and_names_what_it_left_out()
    {
        var root = TempDir();
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "dnu"));
            File.WriteAllText(Path.Combine(root, "Horn.trf"), "1000\t24\n18000\t44\n");
            File.WriteAllText(Path.Combine(root, "Bilog.trf"), "Freq\tH\tV\n30\t18\t18.4\n1000\t24\t24.1\n");
            File.WriteAllText(Path.Combine(root, "Cable.clf"), "30\t0.8\n1000\t4\n");
            File.WriteAllText(Path.Combine(root, "Preamp.pag"), "30\t24\n1000\t23\n");
            File.WriteAllText(Path.Combine(root, "Class B.lim"), "30\t40\n88\t40\n88\t43.5\n");
            File.WriteAllText(Path.Combine(root, "Empty.clf"), "");
            File.WriteAllText(Path.Combine(root, "Lisn.lsn"), "0.15\t0.5\n30\t0.5\n");
            File.WriteAllText(Path.Combine(root, "dnu", "Old.clf"), "30\t9\n1000\t9\n");

            var result = TdkImporter.ImportFolder(root);

            Assert.Equal(new[] { "Bilog (H)", "Bilog (V)", "Cable", "Horn", "Preamp" }, result.Factors.Select(f => f.Name).OrderBy(n => n));
            Assert.Equal(EmissionsFactorKind.PreampGain, result.Factors.Single(f => f.Name == "Preamp").Kind);
            Assert.Equal("V", result.Factors.Single(f => f.Name == "Bilog (V)").Column);
            Assert.Equal("Class B", Assert.Single(result.Limits).Name);
            Assert.Equal(1, result.Refused);
            Assert.Contains(result.Log, l => l.StartsWith("REFUSED Empty.clf"));
            Assert.Contains(result.Log, l => l.Contains("1 .lsn file(s)") && l.Contains("LISN"));
            Assert.Contains(result.Log, l => l.Contains("do-not-use"));
            Assert.DoesNotContain(result.Factors, f => f.Name == "Old");
            Assert.Equal(64, result.Factors.Single(f => f.Name == "Cable").Source!.Sha256.Length);
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Two_files_that_would_share_a_name_are_refused_unless_they_are_the_same_bytes()
    {
        var root = TempDir();
        try
        {
            foreach (var dir in new[] { "a", "b", "c" }) Directory.CreateDirectory(Path.Combine(root, dir));
            File.WriteAllText(Path.Combine(root, "a", "Cable.clf"), "30\t0.8\n1000\t4\n");
            File.WriteAllText(Path.Combine(root, "b", "Cable.clf"), "30\t0.9\n1000\t4.2\n"); // an older cal, same name
            File.WriteAllText(Path.Combine(root, "a", "Preamp.pag"), "30\t24\n1000\t23\n");
            File.WriteAllText(Path.Combine(root, "c", "Preamp.pag"), "30\t24\n1000\t23\n");  // a copy

            var result = TdkImporter.ImportFolder(root);

            Assert.DoesNotContain(result.Factors, f => f.Name == "Cable");
            Assert.Single(result.Factors, f => f.Name == "Preamp");
            Assert.Equal(2, result.Refused);
            Assert.Contains(result.Log, l => l.Contains("identical copies"));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    public void Saving_writes_CaffeinatedData_tables_the_store_loads_and_a_second_import_overwrites_nothing()
    {
        var root = TempDir();
        var store = TempDir();
        try
        {
            File.WriteAllText(Path.Combine(root, "Cable.clf"), "30\t0.8\n1000\t4\n");
            File.WriteAllText(Path.Combine(root, "Class B.lim"), "30\t40\n88\t40\n88\t43.5\n230\t43.5\n");
            var data = new CaffeinatedDataLayout(store);

            var first = TdkImporter.ImportFolder(root);
            first.SaveTo(data, new AuditLog(data));
            Assert.Equal(2, first.Written);

            var loaded = LabStore.Load(data);
            Assert.Empty(loaded.Problems);
            var cable = Assert.Single(loaded.EmissionsFactors);
            Assert.Equal(EmissionsFactorKind.CableLoss, cable.Kind);
            Assert.Equal("Cable.clf", cable.Source!.File);
            Assert.Equal(40, Assert.Single(loaded.LimitLines).DbAt(88e6), 9);

            var second = TdkImporter.ImportFolder(root);
            second.SaveTo(data, new AuditLog(data));
            Assert.Equal(0, second.Written);
            Assert.Equal(2, second.Kept);
        }
        finally
        {
            Directory.Delete(root, true);
            Directory.Delete(store, true);
        }
    }
}
