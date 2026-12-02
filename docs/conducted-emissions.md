# Conducted emissions: the lab's CE suite, what it proved on the MXE, and how it comes into Caffeinated EMC

This is a desk review of 2026-11-05, read from the share. Nothing here was run. Nothing in the code changed. The
fifth pass (`docs/fifth-pass-2026-11-02.md`, §1) listed conducted emissions as a scope line with no tool in
Caffeinated EMC. There is a tool in the lab now. A colleague wrote it, and it ran on the real receiver. This
document says what the tool is, what it found on the rack, and how it fits here.

## 1. What is on the share

**`CE Testing Suite\` on the lab's share** — the builds of a GitHub repository with the name
`Conducted_Emissions_SW`. The paths in the builds give this name. The repository is private, and the owner's
account cannot see it. The operator in its results is a colleague in the lab, a collaborator on Caffeinated-EMC. There
are two kinds of build. Their numbers are the numbers of GitHub's releases, and the newest is of 2026-11-04:

- `cemissions-windows(26…31)\cemissions\` — the **Python window** (PyInstaller, Python is not necessary):
  `cemissions.exe` (command line), `cemissions_gui.exe` (the window: Tk, matplotlib, python-docx, reportlab),
  `run.bat`, `setup.ini` (each setting and each SCPI command, editable), `limits\` and `corrections\` (CSV tables),
  `examples\` (two MXE trace exports) and a 28 KB `README.md` that documents the full program.
- `cemissions-cli-windows(1…4)\cemissions-cli\` — the **C# port** (.NET 8, self-contained): `Cemissions.Core`,
  `Cemissions.Data`, `Cemissions.Drivers`, `Cemissions.Engine` and `cemissions-cli.exe`, with their `.pdb`. Its README
  gives its purpose: *"ported from the Python program to C# on .NET 8 so they can move into [this program] with as little
  change as possible"*. Its layers are the layers of this repository. Each number goes through the invariant
  culture. There is a virtual-twin test for each MXE behaviour. Its tests compare SCPI, numbers and files with the
  reference results of the Python program (`tests/reference`, written by `make_reference.py`; CI fails when the
  two are different). It names the classes that correspond here: `Mxe` → `MxeScanner`, `TestRunner` →
  `EmissionsRunner`, `Table` → `SteppedTable`, `ScanRange` → `EmissionsBand`. The repository also holds an
  integration doc ("where each part goes in [this program] and what still works differently there"). The doc is not
  in the builds, and thus it was not read.

**`Conducted Emissions Software\Data - Scans\` on the lab's share** — the results folder of the suite. It has one dated folder
for each day, 2026-10-27 to 10-30, and approximately thirty test folders (the lab's own EUTs, L1 and N). Each test
folder has `results.json`, `scan_data.json`, `final_measurements.csv`, a Word report and a PDF report, and one
folder for each line with the two trace CSVs and the plot. `scpi_logs\` holds **each command and answer of each
run**, with times. It also holds `mxe_command_list.txt`: the receiver's own answer to `:SYST:HELP:HEAD?` in the EMI
application — 1,227 commands. Those logs contain the serial of the receiver and the addresses of the lab. Thus they
stay on the share, and this document cites them by file name.

**`CE Save Macro\` on the lab's share** — the predecessor of June 2026 (`CESaveMacro.exe`: it saves the
trace exports of the MXE and a results PDF). The suite replaces it.

**The tables that the suite reads** are the lab's TDK tables: `[share]\TDK Factors
and Limits\CableLoss(.clf)\LISN-Conducted Emissions\` (the single-phase LISN, the three-phase LISN, two impulse
limiters, the CE cables, a `Receiver Applicable` folder with the same tables as CSV) and `LimitLine(.lim)\1) FCC Part
15\15.207 (Conducted Emissions)\` (Class A and the non-Class-A line, QP and AVG). `caffeinated-import --tdk` already
reads `.clf` and `.lim`. Thus these tables import today, as cable losses. That is the correct sign (each one is
added to the reading) with an incorrect name.

## 2. What the suite does

A conducted-emissions test as the window runs it (the README, confirmed by the logs):

1. Test details (client, EUT, serial, operator, supply, notes) and **one LISN line for each test**: L1, L2, L3 or N.
   Between lines, the operator switches the LISN manually and starts the next test.
2. The suite connects to the MXE by address, through SCPI on port 5025 (`demo` is a simulated receiver). It uses the
   EMI application. It does an alignment check first (`:STAT:OPER:COND?` bit 0 during alignment,
   `:STAT:QUES:CAL:COND?` and the error queue for "Align Now … required"). On an alert, the window offers Full auto
   align (`:CAL?`), Auto align for a maximum of two minutes, or Stop.
3. The suite sets the receiver's own amplitude corrections to **off** for the scan and reads the setting back. The
   suite applies its own tables (LISN, limiter, cable — each added to the reading) from CSV, `.clf` or `.lim`, linear
   in dB over log10(frequency). Two rows at one frequency are a step: at the edge, the lower value applies for a
   limit and the larger value for a correction. At the end, the suite sets the corrections to on again, in all
   cases.
4. **One scan across all ranges of the scan table of the receiver**: each range under `[ranges]` in `setup.ini` is
   a range of the table (`:FSC:SCAN<n>:…`), and the other ranges are off. The defaults: 150 kHz–30 MHz, 9 kHz RBW,
   RF Input 2, 0 dB attenuation, preamp off, 100 ms dwell; and 9–150 kHz at 200 Hz RBW, 10 dB. The suite keeps the
   second range in the table but does not scan it until it is ticked. DC coupling (`:INP:COUP DC`, set and read
   back). The scan type is **time domain** (`:FSC:SCAN<n>:TYPE TDOM`) when `*OPT?` lists TDS, and discrete if it
   does not. The suite reads the scan type back before each scan and sets it again if the receiver lost it. Trace 1
   peak, trace 2 average (`:FSCan:DETector:TRACe<n>`; the suite finds the command in the receiver's own list).
   Single, never continuous.
5. **Finals: Measure at Marker on the prescan**, with no second scan: final detector 1 quasi-peak, 2 EMI average,
   each with a 5 s dwell; marker 1 on each peak; `:CALC:FSC:MARK1:FUNC:MAM?`. Six peaks for each range: the peaks
   nearest to (or above) a limit, at any distance below it — never fewer than six. (`setup.ini` also has `meters` —
   marker to meters, `:INIT:IMM`, `:CALC:MET<n>:POW?` — and `scan`, a 20 kHz scan around each peak.)
6. After the prescan and after each final, the suite reads the status registers (`:STAT:QUES:POW:COND?`,
   `…INT:SIGN:COND?`, `…INT:UNC:COND?`, `…CAL:COND?`) and the error queue. It shows an overload or alignment alert
   one time and lists it in the warnings. An alert never stops the test.
7. PASS/FAIL for each line: the suite compares each final with its own limit (QP with the QP line, average with AV).
   It compares the peak prescan with each line. The results go into a dated folder with the name
   `client - EUT - supply - notes - line`, and the suite never overwrites a folder (`_2`, `_3`). `results.json`
   contains each limit and correction file used **with its SHA-256**. `scan_data.json` contains each trace point and
   each raw reading. The Word/PDF report contains the plot and the finals table.
8. The window also has: finals at markers that the operator puts (F4), zoom, table and graph settings, six quick
   templates, dark mode, and "Open test". "Open test" opens a saved `scan_data.json` and judges it again with the
   files that were used for the first judgement (the window gives a warning for a changed file). The window can
   also process trace files without the receiver.

## 3. What it proved on the lab's receivers

From the logs (the names are `scpi_<date>_<time>.txt`; times are seconds from connect):

- **Two MXEs answered.** The runs of 10-27 to 10-30 used an MXE at firmware A.26.10 whose `*OPT?` lists TDS (and
  B24, B25, B85, CR3, DP2, EXM, LSN, NFE, P44, PFR, EDP, EMC, ESC, SSD, PC6, W10). On 10-29 at 10:03 and 10:08, a
  second MXE at A.27.02 answered `-241,"Hardware missing;Option not installed"` to `:FSC:SCAN1:TYPE TDOM`: that
  unit has no time domain scan. The June trace file from the save macro (header `A.27.02`, scan type Discrete,
  13,268 points) is from that unit. Caffeinated EMC's twin says A.26.10. Thus the A.26.10 unit is the unit for
  which the twin was first written. A conducted run must know which receiver it has, and it must use discrete on
  the other unit (the suite does this).
- **The full sequence, as it ran on 10-30 at 10:56** (`scpi_2026-10-30_105621.txt`, one line, 150 kHz–30 MHz): `*IDN?`,
  `:INST:SEL?` = EMI, `:SYST:HELP:HEAD?`, the status registers, `:CORR:CSET:ALL:STAT?` = 0, `:INIT:CONT OFF`, `:ABOR`,
  `*OPC?`; `:CONF:FSC:NDEF` (**no preset** — the suite keeps the receiver's own setup); `:FSC:SEQ SCAN`; ranges 2–10 off;
  `:INIT:CONT OFF`, `:INIT2:CONT OFF`; `:INP:COUP DC` read back `DC`; `:FSCan:DETector:TRACe1 POS`, `…TRACe2 AVER`;
  range 1: `STAR 150000`, `STOP 30000000`, `BAND 9000`, `FEED:RF:PORT RFIN2`, `INP:ATT:AUTO OFF`, `INP:ATT 0`,
  `POW:GAIN OFF`, `TIME:AUTO OFF`, `TIME 0.1`; `:FREQ:STAR/STOP` the same; `*OPT?`; `:FSC:SCAN1:TYPE TDOM` read back
  `TDOM`; corrections off again and read back; `:INIT:FSC`, `*OPC`, then `*ESR?` every 0.5 s until bit 0 — **13.7 s for
  the scan**; the registers; `:FORM:DATA ASC`, `:UNIT:POW DBUV`, `:TRAC:DATA? TRACE1` and `TRACE2` (13,268 points each,
  2.25 kHz apart: a quarter of the RBW; about 210 kB of ASCII each, read in 0.1 s). Finals: `:FSC:FIN:DET1 QPE`,
  `:FSC:FIN:DET1:DWEL 5` (and `:FIN:DET1:DWEL 5`), `:FSC:FIN:DET2 EAV`, `…DET2:DWEL 5`; for each peak `:CALC:FSC:MARK1:STAT ON`,
  `…TRAC 1`, `…X <Hz>`, `*OPC?`, `:CALC:FSC:MARK1:FUNC:MAM?` → four numbers: the readings of the three final detectors
  and the measured frequency, in **6.3–6.4 s for two 5 s dwells** (the detectors measure at the same time). Six
  finals, 38 s. `:SYST:ERR?` after each command: `+0` each time. The line used 54 s of receiver time.
- **The -221 after a preset is the same error that Caffeinated EMC got on 2026-10-20.** On 10-28 at 10:05 and
  10-29 at 09:30, the receiver refused three settings with `-221,"Settings
  conflict;Function not available while measurement is running"`. This occurred immediately after the receiver
  started, while the scan of the preset was in progress. The suite sends `:ABOR` and then the settings again. Its
  README says that without this "the scan type stayed swept and the attenuation unset".
  `MxeScanner.StopScanSequence` does the same (single, then Stop, then a wait) before it sets a value.
- `:STAT:QUES:INT:COND?` **answers 4096 (bit 12) on this receiver after each EMI-application scan and each Measure
  at Marker, with nothing on its screen**. This occurred in each run, at levels of 30–65 dBµV with 0 dB of
  attenuation, far from an overload. For this reason the suite reads the SIGNal and UNCalibrated sub-registers
  and never the summary. **This is a finding for the radiated driver, not only for the conducted driver.**
  `MxeScanner.Integrity` reads the summary event register and counts bit 12 as an overload when the EMI application
  is selected (`!_inAnalyzer && (bits & 4096)`). It stopped the count of bit 12 in the analyzer after 2026-10-21,
  when the chamber set the bit after each analyzer sweep. The logs of the suite say that the same receiver also
  sets it in the EMI application. On this receiver, the scan of a stepped or swept band would return "overload"
  and the run INCOMPLETE, each time. The sub-registers (the manual, p.275, names the bits) are the correct items
  to read, as the suite does. Bit 12 of the summary is then written in the record and not judged. It is necessary
  to settle this against the manual and then on the rack, with a twin test for each of the two results.
- `:INP:COUP DC`, `:FSC:SCAN1:FEED:RF:PORT RFIN2`, `:FSC:SCAN1:INP:ATT 0` and `:CORR:CSET:ALL:STAT OFF` were all accepted
  and read back as sent. Thus the input-side commands that `MxeScanner` sends for the radiated bands (`RfInput`,
  `Coupling`, the corrections off and restored) are also correct for the conducted input. The README says that it
  is "not yet confirmed on the MXE" if `:INPut:COUPling` also controls RF Input 2.
- **Each EMI-application command that `MxeScanner` and `MxeReceiver` send is in the receiver's own command list**
  (checked on 2026-11-05 against `mxe_command_list.txt`: 97 different command roots, each matched to its entry,
  with the optional nodes and index ranges taken into account). That is the first confirmation of rule 6 from the
  instrument for the full driver, and not from the manual. The analyzer-application commands
  (`:CONFigure:SANalyzer`, `:SENSe:AVERage:*`, `:SENSe:BANDwidth:VIDeo`, `:SENSe:DETector:TRACe1`,
  `:SENSe:SWEep:POINts`, `:TRACe1:TYPE`…) are not in a list taken in the EMI application. A `:SYST:HELP:HEAD?` in
  the SA application would complete this check.
- The receiver has **LISN control** commands (`:INPut:LISN[:TYPE]`, `:INPut:LISN:PHASe`, `:INPut:LISN:PEARth`,
  `:INPut:LISN:FILTer:HPAS`): the receiver can switch a LISN on its LISN control port between lines remotely. The
  lab's LISNs are switched manually. This is useful to know if the lab buys a LISN with the port.

## 4. Caffeinated EMC today, against the suite

| The suite | Caffeinated EMC | Fit |
|---|---|---|
| `ScanRange`: start, stop, RBW, VBW, RF input, attenuation, preamp, dwell | `EmissionsBand`: the same (`RfInput` and `Coupling` since 10-24/10-26; VBW for analyzer bands) | fits |
| Every range in the scan table, **one scan** | range 1 only, one scan per band (`PrepareEmi`) | two conducted bands = two scans; fine, or ranges 1–n |
| Scan type time domain (TDS), fallback discrete | `Stepped` (DISCrete), `Swept` (SMOoth), `Analyzer` | **new**: `TimeDomain`, TDS from `*OPT?`, the twin to refuse it without TDS |
| Trace 1 peak + trace 2 average in the same scan | trace 1 only (`:FETCh:FSCan2?`), traces 2–3 not updated | **new**: a second detector's trace per scan |
| Finals: Measure at Marker, QP + CISPR average, 5 s | the meters: `FREQ:CENT`, `METer:DETector:DWELl`, `INIT:IMM`, `CALC:METer:POWer?` (ran on the rack 10-23); the analyzer's zoom for analyzer bands | the two are EMI-application finals; MAM is the one proven for this scan, and it returns the receiver's own frequency |
| Corrections applied by the software, receiver's off and restored | the same (`UseInputNoExternalGain`, `Release`) | fits |
| Tables: CSV / `.clf` / `.lim`, log-f linear, step rule | `caffeinated-import --tdk`: `.clf` = cable loss, `.lim` = limit; `.lsn` listed as not yet | fits by sign; **add** `Lisn` and `Limiter` kinds so that a record says what the factor was; **confirm** that the interpolation and the step rule agree with the suite's (a test against its reference tables) |
| Limits per detector (QP, AV, PK) | `EmissionsFinal { Detector, LimitName }`, the band's `ScanLimitName` | fits |
| Six peaks per range nearest the limit, never fewer | `MaxPeaks`, `PeakThresholdDb`, `PeakExcursionDb`, `PeakSelection` (across band / nearest limit) | fits as a selection of the template (`NearestLimit`, 6, threshold any) |
| Lines L1 / L2 / L3 / N, one per test, the LISN switched by hand | `Polarizations` H / V, the mast and turntable, the antenna factor, the chamber-clear prompt | **the gap**: the per-scan axis is a polarisation in ~180 lines of 23 files; a conducted template must have a *kind* |
| No positioner, no antenna, no distance | required by the plan for a radiated template | hidden and not checked for the conducted kind |
| 0 dB attenuation behind an impulse limiter | `EmissionsPlan.MinAttenuationDb` refuses under it unless `AllowLowAttenuation` | an owner decision (§6): the expectation, not the margin |
| `results.json` with each table's SHA-256; `scan_data.json`; reports | `run.json`, the scans' CSVs, `finals.csv`, `report.html`, `manifest.sha256`, the audit log, the report templates — `EmissionsTableUse.SourceSha256` is the same idea | Caffeinated EMC's record has more content; the October results of the suite could be **imported** as records |
| `setup.ini` with every SCPI command editable | commands in the driver, from the manual, twin-tested | rule 6: the driver's, not a settings file |
| Demo MXE | `VirtualMxe` | the suite's six demo tests and their reference SCPI are an oracle for the twin |
| Word/PDF report, table and graph settings | `ReportBlocks`, the lab's report templates, the Settings → Reports layouts | a conducted layout: plot, finals per line, the LISN and its line |
| `cemissions-cli test / judge / rejudge / idn` | `caffeinated-emissions check / plan / rehearse / run / paths` | the verbs apply when the kind exists |

Safety: nothing in a conducted run radiates. On its exit paths, the run restores the state of the receiver
(corrections, coupling, input, single sweep). `Release` does this now.

## 5. Two ways in

**A. Port the suite's C# as a sibling** — `Cemissions.*` adjacent to `Caffeinated.*`, with its own window and its
reference tests as they are. This is quick, and the tests of the colleague come with it. But then there are two
emissions stacks: two MXE drivers to keep to rule 6, two record formats under `caffeinated-selftest --verify`, two
report paths and a second audit trail. The 17025 work of October (records, manifests, equipment register, scope
statements) would be necessary again for the second stack.

**B. A conducted kind in the Emissions stack** — the rack-proven sequence of the suite goes into `MxeScanner` (time
domain, the second trace, Measure at Marker). Its reference results become the oracle of the twin. All that the lab
already has (records, audit, manifest, equipment register, report templates, the checks of the plan, the CLI)
applies without change.
**Recommended.** As PRs on `staging`, each buildable, each with a twin test:

1. **Driver.** First, as a separate change: `Integrity` judged by the sub-registers, with bit 12 of the summary
   recorded and not counted (§3). This is a radiated fix, and the conducted work would hide it if it were not
   separate. Then `EmissionsScanType.TimeDomain`, with TDS read from `*OPT?` (the twin: a receiver without TDS
   answers -241 and the plan says so). Then the trace of a second detector in one scan. Then `MeasureAtMarker`
   adjacent to `MeasureWithMeters`, selected for each band. Then the sequence of §3 replayed against the twin,
   with the captured answers as the expected answers.
2. **Core.** `EmissionsTemplate.Kind` (radiated, conducted), with the axis named for the kind (polarisation / line)
   and with no request for the positioner, antenna and distance fields. `EmissionsFactorKind.Lisn` and `Limiter`,
   the `.lsn` import, and the step and interpolation rules compared with the tables of the suite. The checks of
   the plan for the kind (9 kHz RBW in 150 kHz–30 MHz, 200 Hz under it, per CISPR 16-1-1 — cite, never paste).
   Presets: FCC 15.207 Class A and B from the lab's `.lim`, and CISPR 32 when its `.lim` files are there.
3. **Records and reports.** The axis word in `run.json`, the CSVs and `report.html`; a conducted layout in `ReportBlocks`;
   the note in `docs/records-and-auditability.md`; older records unchanged under `--verify`.
4. **Window.** The editor and the run page know the kind. Between lines, a prompt for the line of the LISN
   replaces the chamber-clear prompt. The finals cursor and loupe that are already there do what the F4 of the
   suite does.
5. **The October runs as records** (optional): an import of `scan_data.json` + `results.json`. Then the tests of
   the suite from 10-27 to 10-30 verify and report here, and one of them is compared point for point with a
   Caffeinated EMC re-judgement.
6. **On the bench.** The same EUT on the same line in the two programs, then TDK. The differences are explained
   before the kind stops being "preliminary".

## 6. Open questions

For the owner and the colleague who wrote the suite:

- **The repository.** Access to `Conducted_Emissions_SW` for the owner's account. its integration notes,
  `csharp/`, `tests/reference` and `make_reference.py` are the parts on which this plan depends, and they were not
  read.
- **Which receiver is the receiver of the conducted bench?** Does the lab want time domain (the A.26.10 unit), or
  discrete on one or the other unit? The fallback of the suite is the safe default. The record must say which
  ran.
- **9–150 kHz**: scanned or not. The suite keeps the range in the table, off. FCC 15.207 starts at 150 kHz.
- **0 dB attenuation with a limiter**: a separate conducted minimum, or `AllowLowAttenuation` on the preset. This
  is the expectation to correct, not a margin to move (rule 3).
- **Finals**: Measure at Marker for conducted (proven, with the frequency read back) and the meters kept for radiated;
  or one method for the two.
- **The six-per-range rule of the suite** against the practice of the lab: the numbers of the preset.
- **Until the kind is validated**, the Python window stays the tool of the bench. The results folder of the suite
  on Z: stays where it is.
- **The scope line and the method that the record cites** for conducted emissions (ANSI C63.4 and CISPR 16-2-1
  clauses), as the fifth pass asked for the radiated one.

## 7. What was built (2026-11-05)

Option B was built, as a separate **area** and not as a Kind on `EmissionsTemplate`. The positioner, antenna and
distance fields of the radiated template have no conducted equivalent. The positioner, cursor and loupe functions
of the Emissions window also have none. The sequence of the receiver is not the radiated sequence (one scan table,
two traces in one scan, Measure at Marker). Thus each layer got its own `Conducted*` files adjacent to the
emissions files. They share the tables, the peak search, the limit arithmetic, the equipment register, the report
blocks and the records functions:

| Layer | Files | What |
|---|---|---|
| Core | `Conducted.cs`, `ConductedRun.cs`, `ConductedReportOptions.cs`; `ReportBlocks`, `ReportOptions` | `ConductedTemplate` (lines L1/L2/L3/N, ranges, factors, scan type, coupling, `AllowLowAttenuation`), `ConductedPlan.Check` (the refusals and warnings, CISPR 16-1-1's bandwidths cited, the equipment register's checks), `ConductedPresets` (FCC 15.207 Class A and non-Class A with the lab's `.lim` names, a blank CISPR pair), the run record, `ReportKind.Conducted` and its blocks |
| Drivers | `ConductedReceiver.cs`, `Keysight/MxeConducted.cs`, `Virtual/VirtualMxe.cs` | `IConductedReceiver`; `MxeConducted` replays §3 (every command cites the manual page or `docs/traces/`): TDS off `*OPT?` with the stepped fallback recorded, the whole set-up read back and compared, `*OPC` + `*ESR?` polling with the Stop key on cancel, Measure at Marker with the answered frequency checked, Integrity from the SIGNal and UNCalibrated sub-registers with bit 12 recorded only, everything restored on Release. The twin now also has the scan table's time domain, the second trace, the marker's MAM and `EmiSetsBit12` (off by default, see below) |
| Engine | `ConductedRunner.cs` | the run: identify, options, alignment asked, each line at a prompt, the prescan, the peaks against both lines, the finals at markers, the verdict per line and overall; `ConductedRehearsal.Stage` for the twin |
| Data | `ConductedRecords.cs`; `SessionIntegrity`, `SessionArchive`, `SessionAmendments` | `Results\Conducted\<record>\conducted.json`, `scan <line>.csv`, `finals.csv`, `report.html`, the manifest and the close; the record walker, the anchor check, the archive and the note amendment know the `Conducted` folder as they know `Emissions` (`docs/records-and-auditability.md`) |
| App | `ConductedWindow`, `ConductedViewModel`, `ConductedChartControl`, `ConductedTemplateWindow`, `ConductedTemplateEditorViewModel` | the window in the house style (the plan pane with the correction chain drawn, template chips, a pause bar for the LISN, the live chart, finals, log, records with the ⋯ menu), the editor (cards: the template, the ranges, the factors, the reports; the selected range), and the wiring: a front-door tile, `--conducted`, the station bar's CE switch, a desktop shortcut, Settings → Reports, the Explorer, the Review list, a help topic |
| Tests | `Caffeinated.Tests/ConductedRunTests.cs` (23), `Caffeinated.App.Tests/ConductedWindowTests.cs` (8) | the sequence against the twin with the captured answers, the no-TDS fallback, cancellation, overload against bit 12, uncovered stretches, every command sent checked against the receiver's own `:SYST:HELP:HEAD?` list; the window's plan, rehearsal, prompts, example editing, reports and the editor |

**Bit 12.** The twin's `EmiSetsBit12` is off by default. Thus the radiated suite stays as it was. With it on,
`MxeScanner.Integrity` would mark each EMI-application band INCOMPLETE. On is the behaviour of the lab's receiver,
and the conducted tests and the rehearsal of the window set it to on. The conducted driver judges the
sub-registers. The radiated driver is the owner's decision (§3). The first chamber run of the Emissions window on
the lab's MXE will show which behaviour the receiver has.

**The answers of the defaults to §6, until the owner gives a different decision:** 9–150 kHz stays in the preset,
off. The template can permit 0 dB of attenuation (`AllowLowAttenuation`, with an impulse limiter in the path), and
the plan refuses it if the template does not. The expectation is set in the template, and the margin is not moved.
Measure at Marker is used for the conducted finals, and the meters stay for radiated. Six peaks for each range at
any level, as in the suite (`MaxPeaks`, `PeakThresholdDb` empty). Still open: the repository, which receiver, the
scope and method clauses that the record must cite, the uncertainty figures of the lab for each range — and the
bench comparison that removes "preliminary".

**Not done:** item 5 of §5 (the October runs as records) and item 6 (the bench).
