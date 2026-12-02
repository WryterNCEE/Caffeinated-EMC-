using System.Text;
using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Data.TdkImport;

namespace Caffeinated.Tests;

/// <summary>
/// These tests read TDK test set-ups (.set) and make them into emissions templates. The tests write the files here to
/// the layout that was decoded on 2026-10-24 against TDK's own run reports (docs/emissions-tdk-import.md: 354 ranges
/// of 211 runs agree field by field). The real set-ups of the lab are not in the repository (they contain its server
/// paths).
/// </summary>
public class TdkTemplateImportTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "caffeinated-tdkset-" + Guid.NewGuid().ToString("n"));

    public TdkTemplateImportTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }

    // ---- a set-up file, to the decoded layout ----

    private sealed record Range(double Start, double Stop, double Step, string Rbw, string Vbw, string Sweep, string Final, int Sweeps, int[] Detectors,
                                int Input = 0, string Antenna = "AR AT4640", string[]? Files = null);

    private static readonly string[] Rbws = { "Auto", "10 Hz", "30 Hz", "100 Hz", "200 Hz", "300 Hz", "1 kHz", "3 kHz", "9 kHz", "10 kHz", "30 kHz", "100 kHz", "120 kHz", "300 kHz", "1 MHz", "3 MHz", "5 MHz" };
    private static readonly string[] Vbws = { "Auto", "1 Hz", "3 Hz", "10 Hz", "30 Hz", "100 Hz", "300 Hz", "1 kHz", "3 kHz", "10 kHz", "30 kHz", "100 kHz", "300 kHz", "1 MHz", "3 MHz", "4 MHz", "5 MHz", "6 MHz", "8 MHz" };
    private static readonly string[] Inputs = { "1, EMI, AC", "2, EMI, AC", "1, MIL, AC", "2, MIL, AC", "1, 3 dB, AC", "2, 3 dB, AC", "1, EMI, DC", "2, EMI, DC" };
    private static readonly string[] Times = { "Auto", "1 us", "10 us", "100 us", "500 us", "1 ms", "2 ms", "5 ms", "10 ms", "15 ms", "20 ms", "30 ms", "40 ms", "50 ms", "60 ms", "70 ms",
                                               "80 ms", "90 ms", "100 ms", "150 ms", "500 ms", "1 s", "5 s", "10 s", "25 s", "50 s", "75 s", "100 s", "250 s", "500 s", "750 s", "1000 s" };

    private const string Lim = @"\\192.0.2.5\common\Limits\LimitLine(.lim)\";
    private const string Tables = @"\\192.0.2.5\common\Limits\";

    private static void CString(List<byte> o, string s) { o.Add((byte)s.Length); o.AddRange(Encoding.Latin1.GetBytes(s)); }
    private static void List(List<byte> o, string[] items) { o.AddRange(BitConverter.GetBytes((ushort)items.Length)); foreach (var s in items) CString(o, s); }
    private static void Double(List<byte> o, double v) => o.AddRange(BitConverter.GetBytes(v));

    private static byte[] SetFile(string notes, string[] limits, Range[] ranges, (double High, double LowH, double LowV, double Step, double Pos)? tower = null,
                                  (double StartMhz, double StopMhz)? graph = null, Range[]? extraTableRows = null, int towerMethod = 0x06E2, int turntableMethod = 0,
                                  (double Start, double Stop, double Step, double Position)? turntableValues = null, string date = "", string time = "")
    {
        var turntable = turntableValues ?? (0, 360, 0, 0);
        var o = new List<byte>();
        CString(o, "21.25.00.00");
        CString(o, "TDKSTDEM");
        o.AddRange(new byte[] { 0, 0 });
        CString(o, date);
        CString(o, time);
        CString(o, notes);
        CString(o, "Notes:");
        CString(o, "Test title:");
        CString(o, "High Frequency");
        foreach (var l in limits)
        {
            CString(o, Lim + l + ".lim");
            o.AddRange(new byte[] { 1, 0 });
            CString(o, l);
        }
        o.AddRange(Encoding.ASCII.GetBytes("\0\0CSequence\0\0"));
        if (tower is { } t)
        {
            o.AddRange(Encoding.ASCII.GetBytes("\u0005Tower"));
            foreach (var v in new[] { t.High, t.LowH, t.LowV, t.Step, t.Pos })
            {
                if (v != t.High) o.AddRange(new byte[] { 0x4b, 0, 0xb5, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                Double(o, v);
            }
            o.AddRange(new byte[300]);
            o.AddRange(BitConverter.GetBytes(towerMethod)); // first the method, then a different id (TDK writes them in this sequence)
            o.AddRange(BitConverter.GetBytes(0x06E3));
            o.AddRange(new byte[20]);
        }
        if (turntableMethod != 0)
        {
            // stop, start, a second start, step, position. Each is a record: tag "4b 00 b2 00", 8 bytes, the double. Then the ids of the method follow.
            o.AddRange(Encoding.ASCII.GetBytes("\tTurntable"));
            o.AddRange(new byte[12]);
            foreach (var v in new[] { turntable.Stop, turntable.Start, turntable.Start, turntable.Step, turntable.Position })
            {
                o.AddRange(new byte[] { 0x4b, 0, 0xb2, 0, 0, 0, 0, 0, 0, 0, 0, 0 });
                Double(o, v);
            }
            o.AddRange(new byte[40]);
            o.AddRange(BitConverter.GetBytes(0x05FD));
            o.AddRange(BitConverter.GetBytes(turntableMethod));
            o.AddRange(new byte[20]);
        }
        foreach (var r in ranges)
        {
            o.AddRange(new byte[8]);
            CString(o, "Range Options");
            o.AddRange(new byte[16]);
            List(o, Rbws);
            List(o, Vbws);
            List(o, new[] { "100dB", "90dB", "80dB" });
            List(o, Inputs);
            List(o, Times);
            o.AddRange(new byte[8]);
            o.AddRange(Convert.FromHexString("090029052A052B052C052F0530052D052E053105"));
            var c = new byte[64];
            c[0] = 1;
            c[4] = (byte)r.Input;
            c[5] = (byte)Array.IndexOf(Rbws, r.Rbw);
            c[6] = (byte)Array.IndexOf(Vbws, r.Vbw);
            c[8] = (byte)Array.IndexOf(Times, r.Sweep);
            c[9] = (byte)Array.IndexOf(Times, r.Final);
            c[10] = 1;
            c[14] = (byte)r.Detectors.Length;
            BitConverter.GetBytes((ushort)r.Sweeps).CopyTo(c, 15);
            BitConverter.GetBytes(100.0).CopyTo(c, 22);
            for (var k = 0; k < r.Detectors.Length; k++) c[47 + k] = (byte)r.Detectors[k];
            o.AddRange(c);
            // the devices of the range: the name of the antenna after "none", the transducer label, then the paths of the tables
            o.AddRange(Encoding.ASCII.GetBytes("\u0004none"));
            CString(o, r.Antenna);
            o.AddRange(new byte[10]);
            CString(o, "Transducer"); // its length byte, 10, is the "\n" that the reader looks for
            foreach (var f in r.Files ?? new[] { "Transducer(.trf)\\Horn 3117.trf", "CableLoss(.clf)\\3m cable.clf" })
            {
                o.AddRange(new byte[6]);
                CString(o, Tables + f);
            }
        }
        o.AddRange(new byte[32]);
        if (graph is { } g)
        {
            o.AddRange(Encoding.ASCII.GetBytes("CGraphView\0\0"));
            o.AddRange(new byte[40]);
            Double(o, g.StartMhz);
            Double(o, g.StopMhz);
            o.AddRange(new byte[40]);
        }
        var rows = (extraTableRows ?? Array.Empty<Range>()).Concat(ranges).OrderBy(r => r.Start).ToList();
        o.AddRange(BitConverter.GetBytes(rows.Count));
        foreach (var r in rows)
        {
            Double(o, r.Start);
            Double(o, r.Stop);
            Double(o, r.Step);
            o.AddRange(BitConverter.GetBytes(0));
        }
        o.AddRange(new byte[12]);
        return o.ToArray();
    }

    private string Write(string relative, byte[] bytes)
    {
        var path = Path.Combine(_dir, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, bytes);
        return path;
    }

    private static Range Low(params int[] detectors) => new(1e9, 3.6e9, 500e3, "1 MHz", "3 MHz", "Auto", "5 s", 5, detectors,
        Files: new[] { "Transducer(.trf)\\ETS 3117 Horn.trf", "CableLoss(.clf)\\3m Storm Cable.clf", "PreampGain(.pag)\\3115-PA orange.pag" });

    private static Range High(params int[] detectors) => new(3.6e9, 18e9, 500e3, "1 MHz", "3 MHz", "Auto", "5 s", 5, detectors,
        Files: new[] { "Transducer(.trf)\\ETS 3117 Horn.trf", "CableLoss(.clf)\\3m Storm Cable.clf", "PreampGain(.pag)\\3115-PA orange.pag", "FilterResponse(.flr)\\RS HPF.flr" });

    // ---- the reader ----

    [Fact]
    public void Empty_notes_are_empty_not_the_time_or_the_header_before_them()
    {
        // the set-ups of the lab: a date and a time (a set-up that was run), then the notes. The notes are empty here. Earlier, the time came out as the notes.
        var run = TdkSetupFile.Read(SetFile("", new[] { "FCC 15 Radiated 1-18 GHz 3m PK" }, new[] { Low(0) }, date: "5/28/2025", time: "9:34:45 AM"));
        Assert.Equal("", run.Notes);
        var never = TdkSetupFile.Read(SetFile("", new[] { "FCC 15 Radiated 1-18 GHz 3m PK" }, new[] { Low(0) }));
        Assert.Equal("", never.Notes); // not "TDKSTDEM"
        var typed = TdkSetupFile.Read(SetFile("04/15/2020", new[] { "FCC 15 Radiated 1-18 GHz 3m PK" }, new[] { Low(0) }, date: "4/15/2020", time: "3:57:49 PM"));
        Assert.Equal("04/15/2020", typed.Notes);
    }

    [Fact]
    public void A_set_up_is_read_range_by_range_as_TDK_has_it()
    {
        var b = SetFile("For class A and B devices", new[] { "FCC 15 Radiated 1-18 GHz 3m PK", "FCC 15 Radiated 1-18 GHz 3m Avg" },
            new[] { Low(0), High(0, 4) with { Sweeps = 1000, Input = 1 } }, tower: (4, 1, 1.4, 1, 2));

        var s = TdkSetupFile.Read(b);

        Assert.Equal("21.25.00.00", s.Version);
        Assert.Equal("For class A and B devices", s.Notes);
        Assert.Equal("High Frequency", s.TestTitle);
        Assert.Equal(2, s.LimitFiles.Count);
        Assert.EndsWith("3m Avg.lim", s.LimitFiles[1]);
        Assert.Equal(2, s.Ranges.Count);
        var (low, high) = (s.Ranges[0], s.Ranges[1]);
        Assert.Equal((1e9, 3.6e9, 500e3), (low.StartHz, low.StopHz, low.StepHz));
        Assert.Equal(("1 MHz", "3 MHz", "Auto", "5 s", 5), (low.Rbw, low.Vbw, low.SweepTime, low.FinalTime, low.Sweeps));
        Assert.Equal(new[] { "PEAK" }, low.Detectors);
        Assert.Equal(new[] { "PEAK", "CISPR AVG" }, high.Detectors);
        Assert.Equal(1000, high.Sweeps); // 16-bit: earlier, a run of 1000 sweeps read as 232, from its low byte
        Assert.Equal("1, EMI, AC", low.Input);
        Assert.True(high.OnInputTwo);
        Assert.Equal("AR AT4640", low.Antenna);
        Assert.Equal(4, high.Files.Count);
        Assert.EndsWith(@"FilterResponse(.flr)\RS HPF.flr", high.Files[3]);
        Assert.Equal(new TdkTowerSetup(4, 1, 1.4, 1, 2, "Fixed"), s.Tower);
    }

    [Fact]
    public void A_range_list_with_ranges_outside_the_tests_span_keeps_the_ones_its_graph_spans()
    {
        // the "10m 30M - 1G" tests of the lab: TDK's range list still contains 150 kHz–30 MHz and 1–18 GHz, and there is one set-up, for 30 MHz–1 GHz
        var mid = new Range(30e6, 1e9, 60e3, "120 kHz", "1 MHz", "Auto", "5 s", 5, new[] { 0 });
        var b = SetFile("", new[] { "FCC 15 10m" }, new[] { mid }, graph: (30, 1000),
            extraTableRows: new[] { mid with { Start = 150e3, Stop = 30e6 }, mid with { Start = 1e9, Stop = 18e9 } });

        var s = TdkSetupFile.Read(b);

        var only = Assert.Single(s.Ranges);
        Assert.Equal((30e6, 1e9), (only.StartHz, only.StopHz));
        Assert.Contains(s.ReadNotes, n => n.Contains("2 range(s) without a set-up") && n.Contains("left out"));

        // without a graph that says which ranges, the reader cannot identify the ranges: it refuses with the reason and does not guess
        var ambiguous = SetFile("", new[] { "FCC 15 10m" }, new[] { mid }, extraTableRows: new[] { mid with { Start = 1e9, Stop = 18e9 } });
        var ex = Assert.Throws<FormatException>(() => TdkSetupFile.Read(ambiguous));
        Assert.Contains("do not pair one to one", ex.Message);
    }

    [Fact]
    public void A_file_that_is_not_a_set_up_or_has_no_receiver_is_refused_with_the_reason()
    {
        Assert.Contains("TDKSTDEM", Assert.Throws<FormatException>(() => TdkSetupFile.Read(Encoding.ASCII.GetBytes("not a set-up at all, just text"))).Message);
        var o = new List<byte>();
        CString(o, "21.25.00.00");
        CString(o, "TDKSTDEM");
        o.AddRange(Encoding.ASCII.GetBytes("\0\0CSequence\0\0"));
        o.AddRange(new byte[64]);
        Assert.Contains("not an emissions test", Assert.Throws<FormatException>(() => TdkSetupFile.Read(o.ToArray())).Message);
    }

    // ---- the template ----

    [Fact]
    public void A_prescan_and_its_finals_become_one_template_in_the_analyzer_with_the_finals_against_their_limits()
    {
        var limits = new[] { "FCC 15 Radiated 1-18 GHz 3m PK", "FCC 15 Radiated 1-18 GHz 3m Avg" };
        Write(@"3m 1G - xG\3m 1G - xG, no Tx.set", SetFile("Range 1: no PA", limits, new[] { Low(0), High(0) }, tower: (5.6, 1, 1, 1.53, 2), towerMethod: 0x06E3, turntableMethod: 0x06E4));
        Write(@"3m 1G - xG\3m 1G - xG, no Tx Final.set", SetFile("", limits, new[] { Low(0, 4) with { Sweeps = 1 }, High(0, 4, 3) with { Sweeps = 1, Input = 1 } },
                                                                   tower: (4, 1, 1, 1, 2), towerMethod: 0x06E4, turntableMethod: 0x06E4));

        var result = TdkImporter.ImportFolder(_dir);

        var t = Assert.Single(result.Templates);
        Assert.Equal("3m 1G - xG, no Tx", t.Name);
        Assert.Equal(2, t.Bands.Count);
        var b = t.Bands[0];
        Assert.Equal("1 - 3.6 GHz", b.Name);
        Assert.Equal(EmissionsScanType.Analyzer, b.ScanType);
        Assert.Equal((1e9, 3.6e9, 500e3, 1e6, 3e6, 5, 0.0), (b.StartHz, b.StopHz, b.StepHz, b.RbwHz, b.VbwHz, b.SweepCount, b.SweepTimeS));
        Assert.Equal(EmissionsDetector.Peak, b.ScanDetector);
        Assert.Equal("ETS 3117 Horn", b.AntennaFactor);
        Assert.Equal(new[] { "3m Storm Cable", "3115-PA orange" }, b.Factors);
        Assert.Equal(new[] { "3m Storm Cable", "3115-PA orange", "RS HPF" }, t.Bands[1].Factors); // the filter response, as a filter-loss table
        Assert.Equal("FCC 15 Radiated 1-18 GHz 3m PK", b.ScanLimitName);
        // the detectors of the finals set-up, each against the limit that names it, at TDK's 5 s
        Assert.Equal(new[] { (EmissionsDetector.Peak, "FCC 15 Radiated 1-18 GHz 3m PK", 5.0), (EmissionsDetector.CisprAverage, "FCC 15 Radiated 1-18 GHz 3m Avg", 5.0) },
                     b.Finals.Select(f => (f.Detector, f.LimitName, f.DwellS)));
        Assert.Equal(10, b.AttenuationDb);
        Assert.False(b.InternalPreamp);
        // RMS is a Caffeinated EMC detector now (2026-10-24). No final limit names it, thus it is judged against the first limit, and the description says so.
        Assert.Equal(new[] { EmissionsDetector.Peak, EmissionsDetector.CisprAverage, EmissionsDetector.Rms }, t.Bands[1].Finals.Select(f => f.Detector));
        Assert.Contains("no final limit names the RMS detector", t.Description);
        Assert.Contains("RF Input 2", t.Description);
        Assert.Equal((1, 2), (t.Bands[0].RfInput, t.Bands[1].RfInput)); // TDK's finals measure 3.6–18 GHz on Input 2: the band does the same
        Assert.Contains("input attenuation 10 dB", t.Description);
        // TDK's mast moves through 1–5.6 m in steps of 1.53 m: the prescan positions are the same as TDK has them (the masts of the lab travel 5.6 m; the travel of the station limits a run)
        Assert.Equal(new[] { 1.0, 2.53, 4.06, 5.59 }, t.PrescanHeightsM);
        Assert.Contains("TDK's mast: range, 1–5.6 m", t.Description);
        // the turntable turns during TDK's prescan: the prescan of Caffeinated EMC is a moving prescan, 0–360° at each height
        Assert.Equal(new[] { 0.0, 360.0 }, t.PrescanAnglesDeg);
        Assert.Equal(EmissionsPrescanMotion.Continuous, t.PrescanMotion);
        Assert.Contains("TDK's turntable: continuous, 0–360°", t.Description);
        // TDK's finals move the mast and the turntable automatically: the template does the same, without a prompt to the operator
        Assert.True(t.AutoMaximiseFinals);
        Assert.False(t.MaximiseEachFinal);
        Assert.Equal((0.0, 360.0), t.AutoTurntableRange);
        Assert.Equal((1.0, 5.59), t.AutoMastRange); // the mast range of the template became wider to contain its prescan heights (TDK's top step, 5.59 m)
        Assert.Contains("TDK's finals maximise each emission", t.Description);
        Assert.Contains("Range 1: no PA", t.Description);
        Assert.Contains(result.Log, l => l.StartsWith("template '3m 1G - xG, no Tx'") && l.Contains("2 band(s), 5 final(s)"));
        // and if every table is in place, the plan accepts the template
        var factors = new[] { ("ETS 3117 Horn", EmissionsFactorKind.AntennaFactor, 40.0), ("3m Storm Cable", EmissionsFactorKind.CableLoss, 5.0), ("3115-PA orange", EmissionsFactorKind.PreampGain, 30.0), ("RS HPF", EmissionsFactorKind.FilterLoss, 1.4) }
            .ToDictionary(x => x.Item1, x => new EmissionsFactor { Name = x.Item1, Kind = x.Item2, Points = { new CorrectionPoint(0.5e9, x.Item3), new CorrectionPoint(20e9, x.Item3) } }, StringComparer.OrdinalIgnoreCase);
        var lines = limits.ToDictionary(l => l, l => new LimitLine { Name = l, Points = { new(1e9, 74), new(18e9, 74) } }, StringComparer.OrdinalIgnoreCase);
        var plan = EmissionsPlan.Check(t, factors, lines);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
    }

    [Fact]
    public void Old_and_DNU_folders_and_tests_without_an_antenna_are_not_templates_and_the_log_says_why()
    {
        Write(@"old\3m 1G - xG.set", SetFile("", new[] { "PK" }, new[] { Low(0) }));
        Write(@"Uncommon\old - DNU\3m 1G - xG.set", SetFile("", new[] { "PK" }, new[] { Low(0) }));
        Write(@"Conducted\CE 150k-30M.set", SetFile("", new[] { "CE" }, new[] { Low(0) with { Files = new[] { "CableLoss(.clf)\\LISN.clf" } } }));
        Write(@"Broken\not one.set", Encoding.ASCII.GetBytes("junk junk junk junk"));

        var result = TdkImporter.ImportFolder(_dir);

        Assert.Empty(result.Templates);
        Assert.Equal(2, result.Log.Count(l => l.Contains("superseded folder")));
        Assert.Contains(result.Log, l => l.Contains("CE 150k-30M") && l.Contains("no range has an antenna factor"));
        Assert.Contains(result.Log, l => l.Contains("REFUSED") && l.Contains("not one.set"));
        Assert.Equal(1, result.TemplatesRefused);
    }

    [Fact]
    public void An_imported_template_is_written_to_CaffeinatedData_and_never_over_one_already_there()
    {
        Write(@"t\3m 1G - xG.set", SetFile("", new[] { "PK" }, new[] { Low(0) }));
        var data = new CaffeinatedDataLayout(Path.Combine(_dir, "CaffeinatedData"));

        var first = TdkImporter.ImportFolder(Path.Combine(_dir, "t"));
        first.SaveTo(data);
        var path = Path.Combine(data.Templates, "3m 1G - xG.emissions.json");
        Assert.True(File.Exists(path));
        var loaded = JsonStore.Load<EmissionsTemplate>(path);
        Assert.Equal("1 - 3.6 GHz", Assert.Single(loaded.Bands).Name);
        File.WriteAllText(path, File.ReadAllText(path).Replace("1 - 3.6 GHz", "edited by hand"));

        var again = TdkImporter.ImportFolder(Path.Combine(_dir, "t"));
        again.SaveTo(data);
        Assert.Equal(1, again.Kept);
        Assert.Contains("edited by hand", File.ReadAllText(path));
    }

    [Theory]
    [InlineData("3m 1G - xG Final", "3m 1G - xG")]
    [InlineData("3m 30M - 1G Radiated Emissions, wPA, Final", "3m 30M - 1G Radiated Emissions, wPA")]
    [InlineData("NB, 3m, CISPR12_2025 per Exmark wPA final (avg detector)", "NB, 3m, CISPR12_2025 per Exmark wPA (avg detector)")]
    [InlineData("Finalists 30M - 1G", "Finalists 30M - 1G")]
    public void A_finals_set_up_is_named_by_the_word_final(string stem, string test) => Assert.Equal(test, TdkTemplateImport.TestName(stem));

    [Theory]
    [InlineData("PEAK", new[] { "X 3m PK", "X 3m Avg" }, "X 3m PK")]
    [InlineData("CISPR AVG", new[] { "X 3m PK", "X 3m Avg" }, "X 3m Avg")]
    [InlineData("QP", new[] { "EN 55032 Class A QP", "EN 55032 Class A Average" }, "EN 55032 Class A QP")]
    [InlineData("QP", new[] { "FCC 15 Class B" }, "FCC 15 Class B")]
    [InlineData("QP", new[] { "X Peak", "X Average" }, "")]
    public void A_final_detector_takes_the_limit_that_names_it(string detector, string[] limits, string expected) =>
        Assert.Equal(expected, TdkTemplateImport.LimitFor(detector, limits));

    // ---- the check against TDK's reports ----

    [Fact]
    public void A_set_up_is_checked_against_TDKs_report_field_by_field()
    {
        var set = Write(@"runs\run1.set", SetFile("", new[] { "PK" }, new[] { Low(0), High(0, 4) with { Sweeps = 1 } }));
        static string Range(string start, string stop, string sweeps, string det) =>
            $"<Range Number=\"1\"><StartFrequency>{start}</StartFrequency><StopFrequency>{stop}</StopFrequency><Devices><Device Number=\"1\"><DeviceType>Receiver</DeviceType>" +
            $"<NumberOfSweeps>{sweeps}</NumberOfSweeps><RBW>1 MHz</RBW><VBW>3 MHz</VBW><SweepMeasurementTime>Auto</SweepMeasurementTime><Detectors>{det}</Detectors><FinalMeasTime>5 s</FinalMeasTime></Device></Devices></Range>";
        var report = $"<TDKRFAutoGenRpt><TestType>Preliminary Scan</TestType><Ranges>{Range("1 GHz", "3.6 GHz", "5", "PEAK")}{Range("3.6 GHz", "18 GHz", "1", "PEAK, CISPR AVG")}</Ranges></TDKRFAutoGenRpt>";
        File.WriteAllText(Path.ChangeExtension(set, ".xml"), report);

        var good = TdkSetupVerify.Folder(Path.Combine(_dir, "runs"));
        Assert.True(good.AllAgree, string.Join("; ", good.Differences));
        Assert.Equal((1, 2, 12), (good.Pairs, good.RangesChecked, good.Counts[("RBW", true)] * 6));

        File.WriteAllText(Path.ChangeExtension(set, ".xml"), report.Replace("PEAK, CISPR AVG", "QP"));
        var bad = TdkSetupVerify.Folder(Path.Combine(_dir, "runs"));
        Assert.False(bad.AllAgree);
        Assert.Contains(bad.Differences, d => d.Contains("Detectors is 'PEAK, CISPR AVG' in the set-up, but 'QP' in the report"));
    }
}
