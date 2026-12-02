using System.Text;
using Caffeinated.Core;
using Caffeinated.Data.Emc32Import;

namespace Caffeinated.Tests;

/// <summary>
/// The importer tests use hand-written fixtures that reproduce the EMC32 container format
/// (docs/emc32-format-notes.md) — they use no R&S files, thus they are safe to publish.
/// </summary>
public class Emc32ImportTests
{
    private static string WriteUtf16(string dir, string name, string content)
    {
        Directory.CreateDirectory(dir);
        var path = Path.Combine(dir, name);
        // EMC32 files are UTF-16; the BOM is necessary for the reader
        File.WriteAllText(path, content, new UnicodeEncoding(bigEndian: false, byteOrderMark: true));
        return path;
    }

    private const string CalFixture =
        "[FileInfo]\r\n" +
        "Author=test\r\n" +
        "Version=6.0\r\n" +
        "MeasClass=1 EMS radiated\r\n" +
        "Start=80.000000000E+6\r\n" +
        "Stop=1.000000000000E+9\r\n" +
        "\r\n" +
        "[TableSettings]\r\n" +
        "TableType= 45 Reference Calibration Table\r\n" +
        "Columns=7\r\n" +
        "Rows=3\r\n" +
        "\r\n" +
        "[TableHeader]\r\n" +
        "Name=\tFrequency\tGenerator Level / V\tTransducer Level / V\tImmunity Level / V\tGenerator Level / H\tTransducer Level / H\tImmunity Level / H\r\n" +
        "Unit=\tMHz\tdBm\tW\tV/m\tdBm\tW\tV/m\r\n" +
        "\r\n" +
        "[TableValues]\r\n" +
        "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0\t-14.000000000E+0\t11.000000000E+0\t10.000000000E+0\r\n" +
        "160.00000000E+0\t-9.0000000000E+0\t50.000000000E+0\t10.000000000E+0\t-12.000000000E+0\t22.000000000E+0\t10.000000000E+0\r\n" +
        "230.00000000E+0\t-8.0000000000E+0\t60.000000000E+0\t10.000000000E+0\t-11.000000000E+0\t30.000000000E+0\t10.000000000E+0\r\n";

    private const string TemplateFixture =
        "[FileInfo]\r\n" +
        "Author=test\r\n" +
        "MeasClass=1 EMS radiated\r\n" +
        "Start=80.000000000E+6\r\n" +
        "Stop=1.000000000000E+9\r\n" +
        "\r\n" +
        "[Subrange1]\r\n" +
        "Generator ModType= 1\r\n" +
        "Generator ModFreq=1.000000000000E+3\r\n" +
        "Generator ModAmDepth=80.000000000E+0\r\n" +
        "StartFrq=80.000000000E+6\r\n" +
        "StopFrq=1.000000000000E+9\r\n" +
        "StepSize=1.000000000000E+0\r\n" +
        "DwellTime=3.000000000000E+0\r\n" +
        "ImmunityLevel=10.000000000E+0\r\n" +
        "\r\n" +
        "[Immunity]\r\n" +
        "LevelUnit=V/m\r\n" +
        "HWSetup=EMS radiated\\IMS Radiated\r\n" +
        "SubrangesNo= 1\r\n";

    private const string HwSetupFixture =
        "[FileInfo]\r\n" +
        "MeasClass=1 EMS radiated\r\n" +
        "\r\n" +
        "[Config Global]\r\n" +
        "SubrangeCount= 1\r\n" +
        "\r\n" +
        "[Subrange 1]\r\n" +
        "StartFrequency=80.000000000E+6\r\n" +
        "StopFrequency=1.000000000000E+9\r\n" +
        "Generator=Generator\r\n" +
        "Sensor=Field Sensor\r\n" +
        "Amplifier=Amplifier2\r\n" +
        "FwdPwrMtr=RFSensor1\r\n" +
        "RevPwrMtr=RFSensor2\r\n" +
        "Transducer=RF Load\r\n";

    private const string TransducerFixture =
        "[FileInfo]\r\n" +
        "MeasClass=4 EMI conducted\r\n" +
        "\r\n" +
        "[TableHeader]\r\n" +
        "Name=\tFrequency\tCorrection Level\r\n" +
        "Unit=\tMHz\tdB\r\n" +
        "\r\n" +
        "[TableValues]\r\n" +
        "100.00000000E+0\t10.000000000E+0\r\n" +
        "1000.0000000E+0\t20.000000000E+0\r\n";

    [Fact]
    public void Reader_parses_sections_keys_and_tab_tables()
    {
        var file = Emc32File.Parse(CalFixture);
        Assert.Equal("1 EMS radiated", file.MeasClass);
        Assert.Equal(80e6, file.Section("FileInfo")!.GetEng("Start"));
        var values = file.Section("TableValues")!;
        Assert.Equal(3, values.Rows.Count);
        Assert.Equal(7, values.Rows[0].Length);
        // the header value has a leading tab → the first column is empty, then the labels
        var headerCols = file.Section("TableHeader")!.GetColumns("Unit");
        Assert.Contains("MHz", headerCols.Select(c => c.Trim()));
    }

    [Fact]
    public void ParseEng_handles_engineering_notation()
    {
        Assert.Equal(80e6, Emc32File.ParseEng("80.000000000E+6"));
        Assert.Equal(-11.0, Emc32File.ParseEng("-11.000000000E+0"));
        Assert.Equal(1e9, Emc32File.ParseEng("1.000000000000E+9"));
    }

    [Fact]
    public void Cal_table_imports_frequency_dbm_and_forward_power()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            var path = WriteUtf16(dir, "SampleCal.ReferenceCalib", CalFixture);
            var tables = Emc32Importer.ImportCalTables(path);

            // the two polarizations import: V with the base name, H as "name (H)"
            Assert.Equal(2, tables.Count);
            var cal = tables.Single(t => t.Name == "SampleCal");
            var calH = tables.Single(t => t.Name == "SampleCal (H)");

            Assert.Equal(3, cal.Points.Count);
            Assert.Equal(80e6, cal.Points[0].FrequencyHz, 0);        // MHz → Hz
            Assert.Equal(-11.0, cal.Points[0].GeneratorLevelDbm, 6); // vertical-pol dBm
            Assert.Equal(35.0, cal.Points[0].ForwardPowerW, 6);      // vertical-pol watts
            Assert.Equal(230e6, cal.Points[^1].FrequencyHz, 0);

            Assert.Equal(3, calH.Points.Count);
            Assert.Equal(-14.0, calH.Points[0].GeneratorLevelDbm, 6); // the horizontal drive is different
            Assert.Equal(11.0, calH.Points[0].ForwardPowerW, 6);

            // the imported cal has no setup binding at this time — the validator must warn (correct)
            Assert.Equal("", cal.SetupHash);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Two_subrange_setup_splits_into_two_caffeinated_setups_and_wires_corrections()
    {
        // the same shape as the live "IEC 61000-4-3 80M-3GHz": two chains + a Device List
        const string twoSub =
            "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n" +
            "[Config Global]\r\nSubrangeCount= 2\r\n\r\n" +
            "[Subrange 1]\r\n" +
            "StartFrequency=80.000000000E+6\r\nStopFrequency=1.0000000000E+9\r\n" +
            "Generator=SML\r\nAmplifier=AMP150\r\nTransducer=BILOG\r\nSensor=HI 6005\r\n" +
            "FwdPwrMtr=NRVD Channel A\r\nAmpFwdPath=AMP150-NRVDA\r\n\r\n" +
            "[Subrange 2]\r\n" +
            "StartFrequency=1.0000000000E+9\r\nStopFrequency=3.0000000000E+9\r\n" +
            "Generator=SML\r\nAmplifier=AMP30\r\nTransducer=HORN\r\nSensor=HI 6005\r\n" +
            "FwdPwrMtr=NRVD Channel A\r\nAmpFwdPath=AMP30-NRVDA\r\n";

        const string deviceList =
            "[FileInfo]\r\nAuthor=EMC32\r\n\r\n" +
            "[AMP150]\r\nAttenuation=60.000000000E+0\r\nCouplerCorr=DC-TEST\r\n\r\n" +
            "[AMP150-NRVDA]\r\nSignalPath AttMode= 1\r\nSignalPath SwitchPath=TS-RSP\tCOUPLER-A\r\n\r\n" +
            "[AMP30]\r\nAttenuation=50.000000000E+0\r\n\r\n" +
            "[AMP30-NRVDA]\r\nSignalPath AttMode= 1\r\nSignalPath SwitchPath=TS-RSP\tNO-SUCH-TABLE\r\n";

        const string couplerTable =
            "[FileInfo]\r\nMeasClass=0\r\n\r\n" +
            "[TableHeader]\r\nName=\tFrequency\tAttenuation\r\nUnit=\tMHz\tdB\r\n\r\n" +
            "[TableValues]\r\n80.000000000E+0\t150.00000000E-3\r\n3000.0000000E+0\t220.00000000E-3\r\n";

        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            WriteUtf16(dir, "Big.HardwareSetup", twoSub);
            WriteUtf16(dir, "EMC32.DeviceList", deviceList);
            WriteUtf16(dir, "COUPLER-A.Attenuation", couplerTable);

            var result = Emc32Importer.ImportFolder(dir);

            Assert.Equal(2, result.Setups.Count);
            var low = result.Setups.Single(s => s.Name.Contains("80-1000"));
            var high = result.Setups.Single(s => s.Name.Contains("1000-3000"));

            // low band: scalar from the amp entry, table resolved through the signal path
            Assert.Equal(60.0, low.ForwardCorrectionDb, 3);
            Assert.Equal("COUPLER-A", low.ForwardCorrectionName);
            Assert.Contains(low.Elements, e => e.Role == PathRole.Amplifier && e.Name == "AMP150");

            // high band: the scalar is wired, but the named table was never imported → not wired
            Assert.Equal(50.0, high.ForwardCorrectionDb, 3);
            Assert.Equal("", high.ForwardCorrectionName);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Same_named_duplicates_collapse_to_the_newest_copy()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            var oldPath = WriteUtf16(Path.Combine(dir, "old-test"), "SameCal.ReferenceCalib", CalFixture);
            // a newer copy with a different (single-row) body, so that it is clear which copy was selected
            const string newer =
                "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n[TableValues]\r\n" +
                "80.000000000E+0\t-5.0000000000E+0\t99.000000000E+0\t10.000000000E+0\r\n";
            var newPath = WriteUtf16(Path.Combine(dir, "new-test"), "SameCal.ReferenceCalib", newer);
            File.SetLastWriteTimeUtc(oldPath, DateTime.UtcNow.AddYears(-5));
            File.SetLastWriteTimeUtc(newPath, DateTime.UtcNow);

            var result = Emc32Importer.ImportFolder(dir);

            // (the older 7-col copy also gives a "SameCal (H)" table — not part of this comparison)
            var cal = result.CalTables.Single(c => c.Name == "SameCal");
            Assert.Single(cal.Points);                       // the newer body won
            Assert.Equal(-5.0, cal.Points[0].GeneratorLevelDbm, 6);
            Assert.Contains(result.Log, l => l.Contains("superseded"));
            // and the cal-age metadata is the real timestamp of the file, not year zero
            Assert.True(cal.AgeDays < 3);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Frequency_lists_import_in_mhz()
    {
        const string freqList =
            "[FileInfo]\r\nMeasClass=0\r\n\r\n" +
            "[TableHeader]\r\nName=\tFrequency\r\nUnit=\tMHz\r\n\r\n" +
            "[TableValues]\r\n80.000000000E+0\r\n100.00000000E+0\r\n---\r\n230.00000000E+0\r\n";

        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            WriteUtf16(dir, "Spots.FrequencyList", freqList);
            var result = Emc32Importer.ImportFolder(dir);

            var list = Assert.Single(result.FrequencyLists);
            Assert.Equal(new[] { 80e6, 100e6, 230e6 }, list.PointsHz);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Cal_table_skips_unmeasured_rows_instead_of_failing()
    {
        // pre-2011 EMC32 writes "---" for not-measured cells (seen in a live lab dump);
        // the importer skips the row, keeps the other rows of the table, and guesses nothing
        const string fixture =
            "[FileInfo]\r\nMeasClass=1 EMS radiated\r\n\r\n" +
            "[TableValues]\r\n" +
            "80.000000000E+0\t-11.000000000E+0\t35.000000000E+0\t10.000000000E+0\r\n" +
            "90.000000000E+0\t---\t---\t---\r\n" +
            "100.00000000E+0\t-10.000000000E+0\t40.000000000E+0\t10.000000000E+0\r\n";

        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            var path = WriteUtf16(dir, "Old.ReferenceCalib", fixture);
            var cal = Emc32Importer.ImportCalTables(path).Single(); // 4 columns → no H table

            Assert.Equal(2, cal.Points.Count); // the "---" row is removed, and the adjacent rows are not changed
            Assert.Equal(80e6, cal.Points[0].FrequencyHz, 0);
            Assert.Equal(100e6, cal.Points[1].FrequencyHz, 0);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Template_imports_level_modulation_and_segment_and_is_review_required()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            var path = WriteUtf16(dir, "EN 61000-4-3.EMSConfiguration", TemplateFixture);
            var result = new ImportResult();
            var t = Emc32Importer.ImportTemplate(path, result);

            Assert.True(t.ReviewRequired);
            Assert.Equal(10.0, t.TargetValue, 6);
            Assert.Equal(3.0, t.DwellSeconds, 6);
            Assert.True(t.Modulation.Enabled);
            Assert.Equal(80.0, t.Modulation.DepthPercent, 6);
            Assert.Equal(1000.0, t.Modulation.RateHz, 6);
            Assert.Single(t.Segments);
            Assert.Equal(80e6, t.Segments[0].StartHz, 0);
            Assert.Equal(1e9, t.Segments[0].StopHz, 0);
            Assert.Equal(1.0, t.Segments[0].StepPercent, 6);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void HardwareSetup_imports_roles_and_logs_binding_todo()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            var path = WriteUtf16(dir, "IMS Radiated.HardwareSetup", HwSetupFixture);
            var result = new ImportResult();
            var s = Assert.Single(Emc32Importer.ImportHardwareSetups(path, result));

            Assert.Contains(s.Elements, e => e.Role == PathRole.Source && e.Name == "Generator");
            Assert.Contains(s.Elements, e => e.Role == PathRole.Amplifier && e.Name == "Amplifier2");
            Assert.Contains(result.Log, l => l.Contains("bind roles to Caffeinated EMC device profiles"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Correction_table_imports_and_interpolates()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            var path = WriteUtf16(dir, "Cable.Attenuation", TransducerFixture);
            var table = Emc32Importer.ImportCorrection(path);

            Assert.Equal(2, table.Points.Count);
            Assert.Equal(100e6, table.Points[0].FrequencyHz, 0);
            Assert.Equal(15.0, table.DbAt(Math.Sqrt(100e6 * 1e9)), 6); // uses the Core interpolation
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void ImportFolder_walks_a_tree_and_sorts_by_type()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-emc32", Guid.NewGuid().ToString("n"));
        try
        {
            WriteUtf16(Path.Combine(dir, "EMS radiated"), "Cal.ReferenceCalib", CalFixture);
            WriteUtf16(Path.Combine(dir, "EMS radiated"), "Test.EMSConfiguration", TemplateFixture);
            WriteUtf16(Path.Combine(dir, "EMS radiated"), "Setup.HardwareSetup", HwSetupFixture);
            WriteUtf16(Path.Combine(dir, "EMI conducted"), "Cable.Attenuation", TransducerFixture);

            var result = Emc32Importer.ImportFolder(dir);

            Assert.Equal(2, result.CalTables.Count); // 7-col fixture → V table + "(H)" table
            Assert.Single(result.Templates);
            Assert.Single(result.Setups);
            Assert.Single(result.CorrectionTables);
            Assert.Equal(5, result.TotalImported);
        }
        finally { Directory.Delete(dir, true); }
    }
}
