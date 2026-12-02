using Caffeinated.Core;
using Caffeinated.Data;
using Caffeinated.Drivers.Virtual;
using Caffeinated.Engine;

namespace Caffeinated.Tests;

/// <summary>
/// The equipment register: a template names a signal path, and the run uses the table of the current calibration of
/// the path. The program checks the equipment and the calibration of the path on the day (ISO/IEC 17025 6.4) and
/// records them with the run.
/// </summary>
public partial class EmissionsRunTests
{
    private static readonly DateOnly Day = new(2026, 10, 21);

    /// <summary>A register for the small lab: the antenna, the cable path (two cables) and the preamp as paths, all with valid dates.</summary>
    private static EquipmentRegister Register(Action<EquipmentRegister>? edit = null)
    {
        var r = new EquipmentRegister
        {
            Source = "test",
            Instruments =
            {
                new EquipmentItem { Serial = "10000002", Model = "ACL-6000", Manufacturer = "ComPower", RequiresCalibration = true, LastCalibration = new(2026, 8, 27), CalibrationDue = new(2027, 8, 27), Certificate = "C-1" },
                new EquipmentItem { Serial = "RE002", Model = "Storm cable 3 m", RequiresCalibration = false },
                new EquipmentItem { Serial = "100200-004", Model = "Mast cable 4 m", RequiresCalibration = false },
                new EquipmentItem { Serial = "0000A00001", Model = "87405A", Manufacturer = "HP", RequiresCalibration = true, LastCalibration = new(2026, 6, 1), CalibrationDue = new(2027, 6, 1) },
                new EquipmentItem { Serial = "MY00000000", Model = "N9038A", Manufacturer = "Keysight", RequiresCalibration = true, LastCalibration = new(2026, 1, 10), CalibrationDue = new(2027, 1, 10), Certificate = "C-9" },
            },
            Paths =
            {
                new SignalPath { Name = "3 m chamber · ACL-6000", Kind = EmissionsFactorKind.AntennaFactor, Station = "3 m chamber", Instruments = { "10000002" },
                    Calibrations = { new PathCalibration { Id = "AF-1", MeasuredOn = new(2026, 8, 27), ValidUntil = new(2027, 8, 27), Method = PathCalibration.External, Certificate = "C-1", Table = "AF", Instruments = { "10000002" } } } },
                new SignalPath { Name = "3 m chamber · storm + mast cable", Kind = EmissionsFactorKind.CableLoss, Station = "3 m chamber", Input = "Input 2", Instruments = { "RE002", "100200-004" },
                    Calibrations =
                    {
                        new PathCalibration { Id = "CL-old", MeasuredOn = new(2025, 6, 23), ValidUntil = new(2026, 6, 23), Table = "Cable", Status = PathCalibration.Superseded, Instruments = { "RE002", "OLD-MAST" } },
                        new PathCalibration { Id = "CL-2", MeasuredOn = new(2026, 6, 23), ValidUntil = new(2027, 6, 23), Table = "Cable", Instruments = { "100200-004", "re002" } },
                    } },
                new SignalPath { Name = "3 m chamber · 87405A preamp", Kind = EmissionsFactorKind.PreampGain, Instruments = { "0000A00001" },
                    Calibrations = { new PathCalibration { Id = "PA-1", MeasuredOn = new(2026, 6, 23), ValidUntil = new(2027, 6, 23), Table = "Preamp" } } }, // no snapshot: an older file
            }
        };
        edit?.Invoke(r);
        return r;
    }

    /// <summary>The template of the small lab, which names the paths and not the tables.</summary>
    private static EmissionsTemplate PathTemplate(Action<EmissionsBand>? edit = null) => Template(b =>
    {
        b.AntennaFactor = "3 m chamber · ACL-6000";
        b.Factors = new() { "3 m chamber · storm + mast cable", "3 m chamber · 87405A preamp" };
        edit?.Invoke(b);
    });

    [Fact]
    public void A_template_that_names_paths_resolves_to_their_current_calibrations_tables()
    {
        var plan = EmissionsPlan.Check(PathTemplate(), Factors, Limits, Register(), Day);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.DoesNotContain(plan.Warnings, w => w.Contains("named directly") || w.Contains("equipment register:"));

        var chain = EmissionsPlan.Resolve(PathTemplate().Bands[0], "V", Factors, Limits, null, Register())!;
        Assert.Equal("AF (V)", chain.AntennaFactor!.Name); // the table for the polarisation, through the path
        Assert.Equal(new[] { "Cable", "Preamp" }, chain.Factors.Select(f => f.Name));
        Assert.Equal(new[] { "AF-1", "CL-2", "PA-1" }, chain.Paths.Select(p => p.Calibration.Id)); // the current calibration, not the superseded calibration
    }

    [Fact]
    public void A_table_named_directly_still_resolves_but_is_warned_once_a_register_has_paths()
    {
        var plan = EmissionsPlan.Check(Template(), Factors, Limits, Register(), Day);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.Contains(plan.Warnings, w => w.Contains("'Cable' is a table named directly"));
        // and with no register at all: as before, the plan says nothing
        Assert.DoesNotContain(EmissionsPlan.Check(Template(), Factors, Limits).Warnings, w => w.Contains("named directly"));
    }

    [Theory]
    [InlineData("expired path cal", "ran out on 2026-09-01")]
    [InlineData("no current cal", "has no current calibration")]
    [InlineData("retired path", "is retired")]
    [InlineData("table missing", "names table 'Gone', but that table is not in CaffeinatedData")]
    [InlineData("wrong kind", "is a cable loss")]
    [InlineData("antenna overdue", "its calibration ran out on 2026-10-01")]
    [InlineData("antenna due date unknown", "due date is not recorded")]
    [InlineData("cable damaged", "is damaged")]
    [InlineData("preamp retired", "is retired")]
    public void A_run_is_refused_when_a_path_or_its_equipment_is_out_of_calibration_or_unfit(string what, string said)
    {
        var register = Register(r =>
        {
            var cable = r.PathNamed("3 m chamber · storm + mast cable")!;
            var antenna = r.PathNamed("3 m chamber · ACL-6000")!;
            switch (what)
            {
                case "expired path cal": cable.Current!.ValidUntil = new(2026, 9, 1); break;
                case "no current cal": cable.Current!.Status = PathCalibration.Withdrawn; break;
                case "retired path": cable.Active = false; break;
                case "table missing": cable.Current!.Table = "Gone"; break;
                case "wrong kind": antenna.Current!.Table = "Cable"; break;
                case "antenna overdue": r.ItemBySerial("10000002")!.CalibrationDue = new(2026, 10, 1); break;
                case "antenna due date unknown": r.ItemBySerial("10000002")!.CalibrationDue = null; break;
                case "cable damaged": r.ItemBySerial("RE002")!.Condition = "damaged"; break;
                case "preamp retired": r.ItemBySerial("0000A00001")!.Active = false; break;
            }
        });
        var plan = EmissionsPlan.Check(PathTemplate(), Factors, Limits, register, Day);
        Assert.False(plan.Ok);
        Assert.Contains(plan.Problems, p => p.Contains(said));
    }

    [Fact]
    public void Due_soon_no_validity_an_unknown_serial_and_a_stale_sweep_are_warned_not_refused()
    {
        var register = Register(r =>
        {
            r.PathNamed("3 m chamber · storm + mast cable")!.Current!.ValidUntil = Day.AddDays(10);
            r.PathNamed("3 m chamber · 87405A preamp")!.Current!.ValidUntil = null;
            r.PathNamed("3 m chamber · 87405A preamp")!.Instruments.Add("NOBODY");
            r.ItemBySerial("10000002")!.CalibrationDue = Day.AddDays(5);
            r.ItemBySerial("0000A00001")!.LastCalibration = new(2026, 9, 1); // after the preamp path was swept on 2026-06-23
        });
        var plan = EmissionsPlan.Check(PathTemplate(), Factors, Limits, register, Day);
        Assert.True(plan.Ok, string.Join("; ", plan.Problems));
        Assert.Contains(plan.Warnings, w => w.Contains("is valid only until 2026-10-31"));
        Assert.Contains(plan.Warnings, w => w.Contains("states no validity"));
        Assert.Contains(plan.Warnings, w => w.Contains("'NOBODY', but that serial is not among"));
        Assert.Contains(plan.Warnings, w => w.Contains("calibration is due on 2026-10-26"));
        Assert.Contains(plan.Warnings, w => w.Contains("after the path was swept"));
    }

    [Fact]
    public void A_calibration_says_what_it_was_swept_through_and_a_path_whose_cables_changed_since_is_warned()
    {
        // the fixture: CL-2 was swept through the same two cables that the path lists (different order, different case) — there is nothing to say
        var same = EmissionsPlan.Check(PathTemplate(), Factors, Limits, Register(), Day);
        Assert.DoesNotContain(same.Warnings, w => w.Contains("swept through"));

        // the mast cable was replaced after the sweep: the path is a slot, the calibration says what was in it
        var changed = Register(r =>
        {
            r.Instruments.Add(new EquipmentItem { Serial = "100200-009", Model = "Mast cable 4 m (new)" });
            r.PathNamed("3 m chamber · storm + mast cable")!.Instruments = new() { "RE002", "100200-009" };
        });
        var plan = EmissionsPlan.Check(PathTemplate(), Factors, Limits, changed, Day);
        Assert.True(plan.Ok); // a warning: the lab decides if it does the sweep again first
        var w = Assert.Single(plan.Warnings, w => w.Contains("swept through"));
        Assert.Contains("swept through Mast cable 4 m s/n 100200-004 + Storm cable 3 m s/n RE002", w); // as the calibration listed them
        Assert.Contains("now lists Storm cable 3 m s/n RE002 + Mast cable 4 m (new) s/n 100200-009", w);

        // the plan does not compare a calibration that did not say (an older file)
        var silent = Register(r => r.PathNamed("3 m chamber · 87405A preamp")!.Instruments.Add("RE002"));
        Assert.DoesNotContain(EmissionsPlan.Check(PathTemplate(), Factors, Limits, silent, Day).Warnings, w => w.Contains("swept through"));

        // the current calibration was swept through something that the register does not have now: a register problem
        var gone = Register(r => r.Instruments.RemoveAll(i => i.Serial == "100200-004"));
        Assert.Contains(gone.Problems(Factors), p => p.Contains("was swept through '100200-004', which is not in the register"));
        Assert.True(EquipmentRegister.SameInstruments(new[] { "re-002", "B" }, new[] { "B", "RE002" }));
        Assert.False(EquipmentRegister.SameInstruments(new[] { "RE002" }, new[] { "RE002", "B" }));
    }

    [Fact]
    public void The_register_itself_is_checked_and_its_problems_are_said()
    {
        var register = Register(r =>
        {
            r.Paths.Add(new SignalPath { Name = "3 m chamber · ACL-6000", Kind = EmissionsFactorKind.AntennaFactor });
            r.PathNamed("3 m chamber · 87405A preamp")!.Calibrations.Add(new PathCalibration { Id = "PA-2", MeasuredOn = new(2026, 7, 1), Table = "Preamp" });
            r.Instruments.Add(new EquipmentItem { Serial = "re002", Model = "twice" });
        });
        var problems = register.Problems(Factors);
        Assert.Contains(problems, p => p.Contains("'3 m chamber · ACL-6000' is listed 2 times"));
        Assert.Contains(problems, p => p.Contains("2 calibrations are marked current"));
        Assert.Contains(problems, p => p.Contains("serial 'RE002' is listed 2 times"));
        Assert.Contains(EmissionsPlan.Check(PathTemplate(), Factors, Limits, register, Day).Warnings, w => w.StartsWith("equipment register:"));
        Assert.Empty(Register().Problems(Factors));
        // two current calibrations: the newest is the one in use
        Assert.Equal("PA-2", register.PathNamed("3 m chamber · 87405A preamp")!.Current!.Id);
    }

    [Fact]
    public void A_run_records_each_paths_calibration_and_equipment_and_the_registers_provenance()
    {
        var (bench, rx) = Twin();
        bench.Mxe.NoiseFloorDbuv = 5;
        bench.Mxe.Emissions.Add(new VirtualEmission(100.02e6, Reading(40, "H"), Polarization: "H"));
        var register = Register(r => { r.FetchedFrom = @"\\lab\share\signal-paths.json"; r.FetchedAt = new DateTimeOffset(2026, 10, 21, 7, 0, 0, TimeSpan.Zero); });

        var run = new EmissionsRunner(Factors, Limits, register) { Today = Day }
            .Run(PathTemplate(), rx, new Operator(bench.Mxe), new EmissionsRun { Simulated = true, Eut = "box" });

        Assert.Equal("complete", run.Outcome);
        var cable = Assert.Single(run.Tables, t => t.Name == "Cable");
        Assert.Equal(("3 m chamber · storm + mast cable", "CL-2", new DateOnly(2026, 6, 23), new DateOnly(2027, 6, 23), PathCalibration.InHouse),
                     (cable.Path, cable.CalibrationId, cable.MeasuredOn, cable.ValidUntil, cable.Method));
        Assert.Equal(new[] { "Storm cable 3 m s/n RE002", "Mast cable 4 m s/n 100200-004" }, cable.Instruments);
        Assert.Equal(new[] { "Mast cable 4 m s/n 100200-004", "Storm cable 3 m s/n RE002" }, cable.SweptThrough); // as the calibration listed them
        Assert.False(cable.SweptThroughOther);
        var preamp = Assert.Single(run.Tables, t => t.Name == "Preamp");
        Assert.Empty(preamp.SweptThrough); // the calibration did not say
        var af = Assert.Single(run.Tables, t => t.Name == "AF (H)");
        Assert.Equal(("3 m chamber · ACL-6000", "C-1"), (af.Path, af.Certificate));
        Assert.Equal(4, run.Equipment.Count); // the antenna, two cables, the preamp — the run does not check the simulated receiver
        Assert.Contains(run.Equipment, e => e.Serial == "10000002" && e.CalibrationDue == new DateOnly(2027, 8, 27) && e.Certificate == "C-1");
        Assert.Contains(run.Equipment, e => e.Serial == "RE002" && e.CalibrationDue is null);
        Assert.StartsWith(@"\\lab\share\signal-paths.json, fetched 2026-10-21", run.EquipmentRegister);

        var html = EmissionsReport.Html(run);
        Assert.Contains("Equipment and calibrations", html);
        Assert.Contains("storm + mast cable", html);
        Assert.Contains("valid to 2027-06-23", html);
        Assert.Contains("s/n 100200-004", html);
        Assert.Contains("(as swept)", html);
        Assert.DoesNotContain("swept through:", html);

        // a path with a cable that changed after the sweep: the report says what the sweep was made through
        var (bench2, rx2) = Twin();
        var changed = Register(r =>
        {
            r.Instruments.Add(new EquipmentItem { Serial = "100200-009", Model = "Mast cable 4 m (new)" });
            r.PathNamed("3 m chamber · storm + mast cable")!.Instruments = new() { "RE002", "100200-009" };
        });
        var run2 = new EmissionsRunner(Factors, Limits, changed) { Today = Day }.Run(PathTemplate(), rx2, new Operator(bench2.Mxe), new EmissionsRun { Simulated = true });
        var cable2 = Assert.Single(run2.Tables, t => t.Name == "Cable");
        Assert.True(cable2.SweptThroughOther);
        Assert.Contains("swept through: Mast cable 4 m s/n 100200-004; Storm cable 3 m s/n RE002", EmissionsReport.Html(run2));
        Assert.Contains(run2.Warnings, w => w.Contains("swept through"));
    }

    [Fact]
    public void The_real_receiver_is_checked_by_the_serial_it_reports()
    {
        // the twin answers "Keysight Technologies,N9038A,MY00000000,A.26.10": in the register, in calibration
        var (bench, rx) = Twin();
        var ok = new EmissionsRunner(Factors, Limits, Register()) { Today = Day }.Run(PathTemplate(), rx, new Operator(bench.Mxe), new EmissionsRun());
        Assert.Equal("complete", ok.Outcome);
        var receiver = Assert.Single(ok.Equipment, e => e.Role == "receiver");
        Assert.Equal(("MY00000000", "C-9"), (receiver.Serial, receiver.Certificate));

        // out of calibration: the run refuses before it sets up the receiver
        var (bench2, rx2) = Twin();
        var overdue = Register(r => r.ItemBySerial("MY00000000")!.CalibrationDue = new(2026, 10, 1));
        var refused = new EmissionsRunner(Factors, Limits, overdue) { Today = Day }.Run(PathTemplate(), rx2, new Operator(bench2.Mxe), new EmissionsRun());
        Assert.Equal("refused", refused.Outcome);
        Assert.Contains("ran out on 2026-10-01", refused.OutcomeDetail);
        Assert.DoesNotContain(":INSTrument:SELect EMI", bench2.GetInstrument("mxe").CommandLog);

        // not in the register: the run says so and does not refuse
        var (bench3, rx3) = Twin();
        var unknown = Register(r => r.Instruments.RemoveAll(i => i.Serial == "MY00000000"));
        var run3 = new EmissionsRunner(Factors, Limits, unknown) { Today = Day }.Run(PathTemplate(), rx3, new Operator(bench3.Mxe), new EmissionsRun());
        Assert.Equal("complete", run3.Outcome);
        Assert.Contains(run3.Warnings, w => w.Contains("not in the equipment register by its serial"));
    }

    [Fact]
    public void The_receivers_serial_is_matched_whole_or_by_its_end_never_by_a_short_tag()
    {
        var r = Register(x => x.Instruments.Add(new EquipmentItem { Serial = "0000", Model = "short" }));
        Assert.Equal("N9038A", r.ItemByIdn("Keysight Technologies,N9038A,MY00000000,A.26.10")!.Model);
        Assert.Equal("N9038A", r.ItemByIdn("Keysight,N9038A,my-0000-0000,x")!.Model); // letters and digits only
        Assert.Null(r.ItemByIdn("Keysight,N9038A,XX1234,x"));
        Assert.Null(r.ItemByIdn("no commas"));
        var tail = Register(x => x.ItemBySerial("MY00000000")!.Serial = "00000");
        Assert.NotNull(tail.ItemByIdn("Keysight,N9038A,MY00000000,x"));
    }

    // ---- a first register from the tables' names ----

    [Theory]
    [InlineData("ComPower ACL-6000, SN10000002 [C63.4] 08-27-2026", "10000002", "2026-08-27")]
    [InlineData("3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor, 2026-06-23", "RE002,100200-004", "2026-06-23")]
    [InlineData("HP Agilent Preamp 87405A (SN 0000A00001), 2026-06-23", "0000A00001", "2026-06-23")]
    [InlineData("3116 Horn Antenna AF SN 2576 (Cal'd 2023-7-31)", "2576", "2023-07-31")]
    [InlineData("3m Cable Loss Old Black Cable, RE002 + 1A2345", "RE002", "")]
    [InlineData("10m, Green Cable with Green Tape", "", "")]
    public void Serials_and_dates_are_read_off_a_tables_name(string table, string serials, string date)
    {
        Assert.Equal(serials.Length == 0 ? Array.Empty<string>() : serials.Split(','), EquipmentRegister.SerialsIn(table));
        Assert.Equal(date.Length == 0 ? null : DateOnly.Parse(date), EquipmentRegister.DateIn(table));
    }

    [Fact]
    public void A_skeleton_register_has_one_path_per_table_named_after_it_without_the_date_and_every_line_a_guess()
    {
        var tables = new[]
        {
            Flat("3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor, 2026-06-23", EmissionsFactorKind.CableLoss, 2),
            Flat("3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor, 2025-07-18", EmissionsFactorKind.CableLoss, 2), // the same path, swept a year before
            Flat("ComPower ACL-6000, SN10000002 [C63.4] 08-27-2026 (H)", EmissionsFactorKind.AntennaFactor, 15),
            Flat("ComPower ACL-6000, SN10000002 [C63.4] 08-27-2026 (V)", EmissionsFactorKind.AntennaFactor, 16),
            Flat("9kHz to 1GHz Preamp", EmissionsFactorKind.PreampGain, 24),
        };
        var r = EquipmentRegister.Skeleton(tables, Day);

        Assert.Equal(3, r.Paths.Count); // the (H)/(V) pair is one path; the two sweeps are one path with two calibrations
        var cable = Assert.Single(r.Paths, p => p.Kind == EmissionsFactorKind.CableLoss);
        Assert.Equal("3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor", cable.Name);
        Assert.Equal(new[] { "RE002", "100200-004" }, cable.Instruments);
        Assert.Equal(2, cable.Calibrations.Count);
        var cal = cable.Current!;
        Assert.Equal((new DateOnly(2026, 6, 23), new DateOnly(2027, 6, 23), PathCalibration.InHouse, PathCalibration.Current), (cal.MeasuredOn, cal.ValidUntil, cal.Method, cal.Status));
        Assert.Equal("3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor, 2026-06-23", cal.Table);
        Assert.Equal(new[] { "RE002", "100200-004" }, cal.Instruments); // each sweep says what the name of its table says it went through
        Assert.All(cable.Calibrations, c => Assert.False(c.SweptThroughOther(cable)));
        Assert.Equal((new DateOnly(2025, 7, 18), PathCalibration.Superseded), (cable.Calibrations.Single(c => !c.IsCurrent).MeasuredOn, cable.Calibrations.Single(c => !c.IsCurrent).Status));
        Assert.Equal("10m Cable Loss Storm Cable, RE002 + (100200-001), Input 2, 4m mast", EquipmentRegister.PathNameFrom("10m Cable Loss Storm Cable, RE002 + (100200-001), 2025-01-21, Input 2, 4m mast"));
        var antenna = Assert.Single(r.Paths, p => p.Kind == EmissionsFactorKind.AntennaFactor);
        Assert.Equal(PathCalibration.External, antenna.Current!.Method);
        Assert.Equal("ComPower ACL-6000, SN10000002 [C63.4] 08-27-2026", antenna.Current.Table); // the name of the pair, resolved for each polarisation
        var preamp = Assert.Single(r.Paths, p => p.Kind == EmissionsFactorKind.PreampGain);
        Assert.Contains("no serial", preamp.Notes);
        Assert.Equal(Day, preamp.Current!.MeasuredOn);
        Assert.Contains("no date", preamp.Current.Notes);
        Assert.Equal(3, r.Instruments.Count);
        Assert.True(r.ItemBySerial("10000002")!.RequiresCalibration);
        Assert.False(r.ItemBySerial("RE002")!.RequiresCalibration);
        Assert.Empty(r.Problems(tables.ToDictionary(t => t.Name, StringComparer.OrdinalIgnoreCase)));
    }

    // ---- where the register comes from ----

    [Fact]
    public void The_register_is_the_local_file_or_followed_from_a_share_with_a_local_copy_for_when_it_is_away_or_imported_once()
    {
        var root = Path.Combine(Path.GetTempPath(), "caffeinated-equip-" + Guid.NewGuid().ToString("n"));
        try
        {
            var data = new CaffeinatedDataLayout(Path.Combine(root, "CaffeinatedData"));
            var share = Path.Combine(root, "share");
            Directory.CreateDirectory(share);
            Assert.Null(LabStore.LoadEquipment(data));

            // the local file alone
            JsonStore.Save(data.EquipmentRegisterFile, Register(r => r.Source = "local"));
            Assert.Equal("local", LabStore.LoadEquipment(data)!.Source);

            // followed from a share: the program reads it there and copies it here with the location and the time
            JsonStore.Save(Path.Combine(share, EquipmentRegister.FileName), Register(r => r.Source = "share v1"));
            var settings = RecordSettings.Load(data);
            settings.EquipmentRegisterSource = share; // the folder: its signal-paths.json
            settings.Save(data);
            var problems = new List<LabStore.Problem>();
            var followed = LabStore.LoadEquipment(data, problems)!;
            Assert.Equal("share v1", followed.Source);
            Assert.Empty(problems);
            Assert.Equal(Path.Combine(share, EquipmentRegister.FileName), followed.FetchedFrom);
            Assert.NotNull(followed.FetchedAt);
            var copy = JsonStore.Load<EquipmentRegister>(data.EquipmentRegisterFile);
            Assert.Equal("share v1", copy.Source);
            var stamp = copy.FetchedAt;
            Assert.Equal(stamp, LabStore.LoadEquipment(data)!.FetchedAt); // the same content again: not copied again

            // the share changes: the copy follows
            JsonStore.Save(Path.Combine(share, EquipmentRegister.FileName), Register(r => r.Source = "share v2"));
            Assert.Equal("share v2", LabStore.LoadEquipment(data)!.Source);
            Assert.Equal("share v2", JsonStore.Load<EquipmentRegister>(data.EquipmentRegisterFile).Source);

            // the share is not available: the copy stays in use, and the program says so
            Directory.Delete(share, true);
            problems.Clear();
            var offline = LabStore.LoadEquipment(data, problems)!;
            Assert.Equal("share v2", offline.Source);
            Assert.Contains(problems, p => p.Reason.Contains("could not be read") && p.Reason.Contains("the program uses the local copy"));

            // an import: one copy, through the audit log; the import does not change the source setting
            settings.EquipmentRegisterSource = "";
            settings.Save(data);
            var elsewhere = Path.Combine(root, "usb", EquipmentRegister.FileName);
            Directory.CreateDirectory(Path.GetDirectoryName(elsewhere)!);
            JsonStore.Save(elsewhere, Register(r => r.Source = "usb"));
            var audit = new AuditLog(data);
            var said = EquipmentRegisters.Import(data, elsewhere, audit);
            Assert.Contains("3 signal path(s)", said);
            Assert.Equal("usb", LabStore.LoadEquipment(data)!.Source);
            Assert.Contains(audit.Read(), e => e.Action == "equipment-register.imported" && e.Detail.Contains("usb"));
            Assert.Equal("", RecordSettings.Load(data).EquipmentRegisterSource);
            Assert.Throws<FileNotFoundException>(() => EquipmentRegisters.Import(data, Path.Combine(root, "nowhere"), audit));
        }
        finally { Directory.Delete(root, true); }
    }
}
