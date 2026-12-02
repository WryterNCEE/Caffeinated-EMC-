# Caffeinated EMC 1.0 roadmap

Written 2026-09-23 from six independent code reviews of branch `audit` at `7c824ed` (engine and
safety, drivers and transports, data layer and records, the WPF application, tests / CI /
open-source readiness, and standards coverage). After the reviews, each standards claim was compared
with the copies that the lab has of **IEC 61000-4-3:2020**, **ISO 11452-1:2005**, **ISO 11452-2:2004** and
**ISO/IEC 17025:2017**. The clause numbers below are from those texts. This document does not contain
text from the standards. Read the clause.

Sizes are approximate: **S** is less than a day, **M** is some days, **L** is a week or more. Items with
the mark **⛔** block a 1.0. All other items are in the sequence of their value.

## What 1.0 means

Caffeinated EMC 1.0 is the first version that the lab is permitted to use for accredited radiated-immunity
work as a replacement for EMC32. It is also the first version that is published for other labs. It is
done when:

1. **RF cannot outlive a fault.** A watchdog trip, a cancel, an exception or RF KILL sets RF to off
   immediately, and each exit path reads the generator back to prove it.
2. **Records cannot be lost, silently changed or silently deleted,** and read the same on any PC
   in any locale.
3. **The lab's two standards run as written** — substitution on forward power, the saturation check
   as IEC 61000-4-3 6.3.2 describes it, a linearity record before a test is scaled, the
   polarisation, dwell and step rules, and the report content that the two standards list.
4. **It is validated on the rack:** a tagged release that CI built and whose validation record
   passes, and a side-by-side comparison with EMC32 on the same setup and reference EUT (the
   promotion gate that the design plan set in §9.3).
5. **It can be published:** a clean public repository with licence, notices, a safety statement and
   current documentation.

## What the standards settled

Some review findings were written from memory. The texts decided them.

| Question | What the text says | Consequence |
|---|---|---|
| Is forward power the test's reference parameter? | IEC 61000-4-3 8.3: the standard recommends it. ISO 11452-2:2004 8.3.1 and ISO 11452-1 6.2.2: it is mandatory that substitution uses forward power as the reference for calibration and test. | To replay the generator level and to do only a *check* of forward power is a deviation under IEC and a nonconformity under ISO 11452-2. → S-1 |
| Which way does the saturation check go? | IEC 6.3.2 step 5 / 6.3.3 step 7: from the drive that gives P_L, **decrease** 5,1 dB. Forward power must decrease by 3,1–7,1 dB. If it does not, the system is not suitable for tests. | Caffeinated EMC steps **up** 5,1 dB and only logs the result. → S-2 |
| Can a test run below the level-setting field without more evidence? | IEC 6.3.1: E_T is permitted to be different from E_L only if linearity is demonstrated (6.3.2/6.3.3 and Annex D). Annex D.4.2: over the full range that is used (its example: for a 3 V/m test from a 10 V/m level setting, 1,67–18 V/m is necessary), at the lowest, middle and highest frequency of the band, 1 dB steps, gain error within ±1 dB. If this is not met, forward-power feedback during the test (D.4.2.4). | The "down is always allowed" of the help is incorrect. If the scaling is more than the saturation check covers, an Annex D record is necessary. → S-3 |
| Can an 80 % AM test run at E_L? | IEC 6.3.1: it is mandatory that E_T is not more than E_L/1,8. | Refuse, not warn. → S-4 |
| The +10 dB allowance | IEC 6.3.1: up to 1 GHz, 0 to +10 dB for a maximum of 3 % of the test frequencies, and the actual tolerance stated in the report. There is no "at least one frequency" in Ed 4. | The `floor(3 %)` of Caffeinated EMC is correct. To count frequencies above 1 GHz toward the 3 % is not the conservative reading, and the report never states it. → S-5 |
| UFA geometry | IEC 6.3.1: 0,5 m grid; any shape that is made from 0,5 m squares; minimum 0,5 × 0,5 m with a fifth centre point and all five inside. | The 4 × 4 at 15 cm of the lab is a lab rule, not an Ed 4 UFA, and must not have the label of an Ed 4 UFA. → S-6 |
| Polarisation | IEC 6.3.1: level setting in both polarisations. ISO 11452-2:2004 8.1: V from 80 MHz, **H from 400 MHz**, both calibrated (8.3.2). | H against a V table must be refused. H above 400 MHz is necessary in the ISO template. → S-7 |
| Dwell and steps | IEC 8.3: dwell ≥ 0,5 s; 8.4: step ≤ 1 % of the preceding frequency, for level setting *and* test. ISO 11452-1 4.5: dwell ≥ 1 s; 4.6: Table 2 (log 10/5/2 % or linear 0,01–40 MHz), and the steps that are used are stated in the report. | Enforce by standard. Permit linear steps and lists. → S-8 |
| Default modulation bands (ISO) | ISO 11452-1:2005 4.4: CW; AM 80 % 1 kHz up to 800 MHz; PM 577/4 600 µs from 800 MHz — in the standard itself, not only in OEM plans. 4.7 and Annex B: constant peak; B.4.3 is the "measure CW, then reduce and modulate" sequence that Caffeinated EMC runs. | Model confirmed. The 800 MHz split of the ISO template is correct. |
| Reflected power | ISO 11452-1 6.2.2: forward **and reflected** power recorded during calibration and test. ISO 11452-2 8.3.2: both in the calibration file, with the probe position, when requested. | Cal points record no reflected power. → S-9 |
| Harmonics | ISO 11452-1 5.4: harmonics to the 5th ≤ −12 dBc (−6 dBc above 1 GHz), verified at calibration. IEC Annex D.3 (informative): field harmonics ≥ 6 dB below the fundamental. | A recorded verification is necessary, as a minimum by reference. → S-10 |
| Uncertainty budget | IEC Annex J.2.2–J.2.3: two budgets, level setting (Table J.1) and test (Table J.2). As a minimum, the use of the listed contributions is mandatory — FP, PM, PA rapid gain variation, software levelling window; then CAL, antenna/absorber placement, PM, PA, software window, generator stability. J.3: MU is never used to adjust the test level. The worked example assumes power-meter level control during the test. Without it, generator and amplifier drift must be assessed. | The shipped example budget is one flat list and does not have four of the minimum contributions. → S-11 |
| Report | IEC clause **10** (not 9 — clause 9 is evaluation): EUT identity, test-equipment identity, conditions, performance level and criterion, observed effects and duration, pass/fail rationale, position relative to the UFA, the UFA tolerance used, cabling description or photos, deviations; everything that is necessary to reproduce the test. IEC 9: classification a–d. ISO 11452-1 6.3: calibration method **and results** in the report; 4.2/4.3: temperature and supply voltage recorded. 17025 7.5.1: identity of the person who checked the data and results. | → S-12, R-9 |
| Amendments | 17025 7.5.2: the original and the amended data **and files** are both retained. | When a note is added, the program makes `report.html` again in place, and the original report is lost. → R-8 |

## What the scope of accreditation settles

The lab's A2LA scope lists radiated RF immunity
as **80 MHz to 6 GHz, 10 V/m** under IEC 61000-4-3 and its national adoptions (EN, KS C 9610-4-3,
AS/NZS 61000.4.3, SANS 61000-4-3) and **ISO 11452-1**. Conducted RF lists ISO 11452-4, and stripline
lists ISO 11452-5. The results of that for Caffeinated EMC:

1. **Editions.** No edition has a date on the scope. Thus footnote 1 applies (A2LA R101, Annex A
   Part C): the current edition, and the edition before it is permitted for a year after a new
   edition is published.
   - IEC 61000-4-3:2020 is current. The library has it.
   - ISO 11452-1:2025 was published in June 2025. Thus the year of the 2015 edition ended in
     approximately June 2026. Accredited ISO work now obeys the 2025 edition, which changed the
     default pulse patterns and made the constant-peak annex normative.
   - ISO 11452-2:2019 is current.
   - The library has only 11452-1:2005 and 11452-2:2004, **two and one editions out of date**. The
     ISO rows in the table above were compared with those copies. They must be compared again
     after the 2025 and 2019 texts are bought: dwell, step table, band split, reflected-power
     recording, harmonics. → D-1
2. **ISO 11452-2 is not named on the scope.** Only part 1 is listed under radiated immunity. Parts 4
   and 5 are listed by name in other places. Part 1 is the general-principles part and part 2 is the
   ALSE method. Thus we recommend that the lab gets confirmation from its quality manager or A2LA
   that ALSE tests are covered, before the ISO path of Caffeinated EMC is used for accredited
   reports. (UN R10, also on the scope, calls up the
   ISO 11452 component methods — from memory, check the text.) → D-2. **The owner confirmed on
   2026-09-23 that ISO 11452-2 is not accredited;** Caffeinated EMC keeps it and labels it (R-13).
3. **Frequency range.** The scope goes to 6 GHz. This rack goes to 3 GHz (the 150 W amplifier to
   1 GHz and the 30 W amplifier from 1 to 3 GHz). Caffeinated EMC can cover 3–6 GHz with a third
   setup and no code change. The validation file must state the range that Caffeinated EMC is
   validated for, and the side-by-side comparison (V-3) must cover it.
4. **Level.** A maximum of 10 V/m under IEC 61000-4-3 means level setting at 18 V/m (6.3.1). The
   amplifier-rating check of the plan will say if the 30 W amplifier gets to that level from 1 to
   3 GHz, and V-2 will show it on the rack.
5. **Off the scope.** MIL-STD-461 is there only for RE101, RE102 and CE102 (no RS103), RTCA DO-160 only
   for Section 21 (no Section 20), and ISO 11451-2 is not there. Those calibration-method presets
   stay as data for other labs. There is no 1.0 work for them.
6. **Product standards on the scope that run IEC 61000-4-3 with their own signal** (from memory —
   check each text):
   - IEC 60601-1-2 Table 9: spot frequencies with 18 Hz and 217 Hz pulse at 50 % duty, and FM.
   - CISPR 35 / EN 55035: spot frequencies above the swept band.
   - EN 50130-4: a second, pulsed modulation.
   - IEC 60945: an AM rate other than 1 kHz.
   - ETSI EN 301 489: sweeps to 6 GHz.

   Thus spot-frequency lists (S-8) are scope work, not optional work. Pulse on this rack makes
   the SML-B3 option or a different generator necessary. → D-3: **build it** (owner, 2026-09-23), as S-16.

## Milestones

### M1 — RF safety ⛔

The engine and driver reviews found that the most important line in the product did the incorrect
thing: a watchdog trip only sets a flag.

**Status 2026-09-23: E-1 to E-13 done** on branch `audit`, each with a test in
`tests/Caffeinated.Tests/RfSafetyTests.cs` that asserts on the command log of the generator. E-9 did
more than a statement of the latency: RF KILL now takes the generator connection before the run can
(it waits for one transaction at most), sends RF OFF and latches that connection. The help says that
a hardware interlock is the thing that protects people. E-14 done later the same day: `BenchSession` is the one start sequence, and where the four copies were different it takes the safer step for all of them.

| ID | Item | Where | Size |
|---|---|---|---|
| ⛔ E-1 | A trip sets RF to off in the trip handler, not at the top of the next loop. The threshold-search restore is skipped after a trip (today it *raises* the level back with RF on). Tests: the next generator command after a dwell-end trip is `OUTP OFF`; no `POW` above the search level after a search-time trip. | `PlaybackRunner` `OnTripped`, threshold search | S |
| ⛔ E-2 | Each exit path reads `OUTP?` back and records `rf.off.verified` or escalates. The generator error queue is drained at the end. | `RfSafety.OffOrEscalate` | S |
| ⛔ E-3 | Cancellation is observed after each operator prompt and before each `SetRf(true)` in all three runners. `_cts` is made before `IsRunning`. The prompt does not block RF KILL now. | runners, `RunViewModel` | S |
| ⛔ E-4 | Generator state hygiene at connect: `PULM:STAT OFF` each time the profile declares a pulse modulator (not only when this connection pulsed), `AM:SOUR INT` asserted, `AM:STAT?`/`PULM:STAT?` read back before RF. | `ScpiGenerator` | S |
| ⛔ E-5 | Plan refusals: target ≤ 0, NaN or infinite (today it runs at the full level of the cal); cal point with forward power ≤ 0 or non-finite level/headroom; zero points; dwell ≤ 0; non-finite step; no setup context for a band. | `SweepPlan`, `PlaybackRunner` | S |
| ⛔ E-6 | The safety gates use the transport scheme, not the `Mode` field, which a person can edit freely (a profile that is marked Virtual and has a GPIB address bypasses the unverified-relay refusal and the EMC32 lockout). | `SwitchUnit`, `SweepPlan`, `RunViewModel` | S |
| ⛔ E-7 | Each runner catches all exceptions: outcome `error`, the exception in the record, the session still exported. `ScpiException` and the timeout of the switch unit get a place in the contract. | runners | S |
| ⛔ E-8 | An unhandled exception on any thread (the video capture loop has no guard) is logged. During a run, it also sets RF to off before the process ends. | `App`, `VideoMonitorChannel` | S |
| E-9 | An accurate statement of the RF KILL latency (cooperative cancel: worst case one bus-recovery ladder, none if the bus hangs) and a decision on a second generator session or a hardware interlock for accredited use. | docs, owner decision | S |
| E-10 | Calibration refuses to record a point with no forward power. It makes sure that the path responds to RF before the first point (the survey already does this). | `CalibrationRunner` | S |
| E-11 | The headroom probe is limited to the amplifier rating before it increases the level, and is not caught by the watchdog after that. | `CalibrationRunner.MeasureHeadroom` | S |
| E-12 | Relay init sequences only with RF proven off (`Connect(RfOffProof)`). | `RegisterSwitchUnit` | S |
| E-13 | Driver robustness: finite checks on frequency and meter readings; `TryQuery` clears after a timeout; VISA status mapped (only `VI_ERROR_TMO` is a timeout) with a read loop; termchar attribute failures reported; TCP connect-timeout leak; switch-map register/bit validation; `ScpiFieldProbe` sends its frequency again after a bus retry; LUMILOOP Check gated during a run. | `Caffeinated.Drivers` | M |
| ✅ E-14 | One `BenchSession` helper for connect → RF off → verify units → route → proof, which all three runners use (the sequence exists three times and is already different). | `Caffeinated.Engine` | M |

### M2 — Records and data identity ⛔

| ID | Item | Where | Size |
|---|---|---|---|
| ✅ R-1 | Journal recovery never overwrites a finished record (today a crash between export and journal cleanup writes it again as "recovered", and then the record of the lab itself fails verification). The journal completes immediately after export. A test for "crash after export". | `SessionJournal`, close sequence | S |
| ✅ R-2 | Each write and delete of lab data is audited — session delete (make it **archive**), EMC32 import, sample seed, record settings, method and budget saves. | app, `Emc32Importer`, `SampleData` | M |
| ✅ R-3 | *(done 2026-09-23: files keep the name of the object, so that the folder is easy to read; identity is the id in the file — a rename replaces the old file, a name that is in use is refused, the load reports duplicates and never stops)* One identity model: ids bind, names are shown; files named by id; a rename removes the old file in the audited save; duplicate names refused. Today, if you rename a profile and start Caffeinated EMC again, it does not open, and two identical instruments from a scan overwrite each other. | editors, `MainViewModel`, scan wizard | M |
| ✅ R-4 | Culture pinned to invariant in all three executables; each number that the user types is parsed invariantly; hashes, reports and logs invariant; the test suite also runs under de-DE. Today a PC with a German locale reads a 3.0 V/m calibration target as 30 and calculates different setup hashes. | `App`, CLIs, `CalibrationViewModels`, `Setup.ContentHash`, `SessionReport` | M |
| ✅ R-5 | Schema policy: refuse a file that is newer than the app, migrate older files, stamp the version that writes; one fixture test. | `JsonStore` | S |
| ✅ R-6 | Edits commit on Save: runs and readiness never use unsaved values; dirty indicator and discard prompt. | editors | M |
| ✅ R-7 | Single writer on a CaffeinatedData folder (lock file); audit appends tolerate a reader; the close sequence (export → audit → anchor → journal) moved into `Caffeinated.Data` and tested there. | `Caffeinated.Data` | M |
| ✅ R-8 | Amendments keep the original report (17025 7.5.2): the `report.html` of the closed session is kept, and each amendment adds a numbered report. | `SessionAmendments` | S |
| ✅ R-9 | Record content: EUT identity and operating mode, test plan / job reference, performance criterion and the a–d classification per position with the pass/fail rationale, antenna type/distance/polarisation per position, chamber, **reviewer** (17025 7.5.1), DUT supply voltage (ISO 4.3); calibration-due dates on device profiles with a readiness warning (17025 6.4.13 e); the uniformity report and the method file in `snapshot/`; EUT verdicts in the report summary. | `TestSession`, `DeviceProfile`, report | M |
| ✅ R-10 | Anchor verification over the full chain (each audit hash for a record is in the anchor, in sequence), full SHA-256 in audit and anchor lines, a damaged audit log is reported and not read as "no entry", and a plain statement of what the anchor does and does not protect against. | `SessionIntegrity`, `RecordAnchors` | S |
| ✅ R-11 | Durable writes: unique temp name, flush to disk before rename, for records and also for JSON. | `JsonStore`, `SessionExport` | S |
| ✅ R-13 | **Scope of accreditation as data.** The scope of the lab (method, edition rule, frequency range, maximum level) is in a file that is bound to the lab, not in code. Each session report states if the method and the range and level of the run are on the scope. A run that is not on the scope (ISO 11452-2 today, an ISO 11451-2 or DO-160 method, a level above 10 V/m) gets the label "not covered by the laboratory's accreditation", and nothing that Caffeinated EMC writes claims or implies accreditation for it. Decided by D-2. | settings, `SessionReport` | S |
| ✅ R-12 | EMC32 import: the unit row of the cal table is read as the other rows are, empty tables are refused, skipped rows are counted, a second import never replaces edited lab data without a message. | `Emc32Importer` | S |

### M3 — Standards conformance

| ID | Item | Where | Size |
|---|---|---|---|
| ✅ S-1 | **Substitution on forward power.** Before each dwell, level the generator on the power meter to the planned forward power (the `LevelingLoop` already supports `LeveledKind.ForwardPower`), and record the drive that was used. The current generator-level replay stays as an explicit, recorded fallback. Then Degraded means that the loop could not get to the power, not that the EUT was exposed off-level. | `PlaybackRunner` | M |
| ✅ S-2 | **Saturation check as written:** after level setting, decrease the drive by 5,1 dB from P_L and require a 3,1–7,1 dB decrease. Pass/fail is stored for each frequency. A table with failures cannot be saved or combined without a recorded override. The current "headroom up" probe is removed, or it is kept as additional information with a different name. | `CalibrationRunner`, `CalPoint`, `UniformField` | M |
| ✅ S-3 | **Annex D linearity record:** extend the gain survey to a 1 dB ladder over the range that a template will use, at the lowest/middle/highest frequency of the band, ±1 dB criterion, bound to the setup hash. The plan permits a test below E_L/1,8 only with a record that passes and covers its range, or with the forward-power levelling of S-1. | `GainSurveyRunner`, `SweepPlan` | M |
| ✅ S-4 | 80 % AM with the carrier held above E_L/1,8 refused, not warned. | `SweepPlan` | S |
| ✅ S-5 | +10 dB allowance counted on frequencies ≤ 1 GHz only, and the session report states the frequencies that used it. | `UniformField`, report | S |
| ✅ S-6 | The IEC 61000-4-3 label only for areas on a 0,5 m grid; all other areas have the name "lab rule" in the table and the report. | `CalibrationViewModels`, `UniformField` | S |
| ✅ S-7 | An H position without an H table is refused; ISO 11452-2 templates get H positions from 400 MHz (positions per band). | `SweepPlan`, `Template` | S |
| ✅ S-8 | *(done 2026-09-23; the method-file fields: MaxStepPercent holds a calibration sweep, LevelSetting runs constant power — S-13)* Validation from `Template.Standard` that knows the standard: dwell ≥ 0,5 s (IEC) / ≥ 1 s (ISO), step in the rule of the standard, both polarisations present; linear-step and spot-frequency segments (IEC 60601-1-2 style lists, ISO Table 2 linear steps); `MaxStepPercent` and `LevelSetting` in a method file are obeyed or removed. | `Template`, `FrequencyList`, `SweepPlan` | M |
| ✅ S-9 | Reflected power recorded at each calibration point. | `CalibrationRunner`, `CalPoint` | S |
| ✅ S-10 | Harmonic verification recorded for each setup (date, method, result, evidence file) and shown on the readiness card; Caffeinated EMC does not measure harmonics without a receiver. | `HardwareSetup`, readiness | S |
| ✅ S-11 | Uncertainty budget in the Annex J shape: a level-setting stage that gives CAL and a test stage that uses it, with the minimum contributions of Tables J.1 and J.2 in the shipped example; the forward-power line is tied to the use of S-1 levelling. | `UncertaintyBudget`, example file, report | M |
| ✅ S-12 | Report content per IEC clause 10 and ISO 11452-1 6.3/6.5. This includes the calibration method and results summary, the step sizes that were used, and deviations. The code comment cites clause 10, not 9. | `SessionReport` | M |
| ✅ S-13 | Constant-power level setting (IEC 6.3.3) as a runner mode, because the method files already offer it. | `CalibrationRunner` | M |
| S-14 | *(not necessary now, 2026-09-23: the EUTs of the lab fit its 45 × 45 cm uniform field area — open again if one does not)* Partial illumination: one level setting for each antenna position, and a template that maps positions to cal tables (IEC 6.3.1). Only if the EUTs of the lab make it necessary. | `Template`, `SweepPlan` | M |
| ✅ S-16 | **Product-standard signals (D-3).** Spot-frequency lists and linear-step segments (S-8), FM, low-rate pulse (tens of hertz to 1 Hz on/off) in the documented pulse timing of the generator, and templates for the product standards that the lab runs. Each template is shipped as *review required* with the clause that it came from. Each table is compared with the copy of the standard that the lab has. If the library does not have a standard, its table is shipped only as a clearly marked outline. For pulse, a generator with a pulse modulator is still necessary (SML-B3, the SMR with B14, or another). Caffeinated EMC continues to refuse a pulsed band on a generator without one. | `Modulation`, `FrequencyList`, templates | M |
| ✅ S-15 | A pre-test check of the generated field (IEC 8.3: verify the system before the test, e.g. field at one or more points) as a recorded step. | runner, report | S |

### M4 — Release engineering and tests ⛔

| ID | Item | Where | Size |
|---|---|---|---|
| ✅ T-1 | **One release artifact.** CI builds the tag, runs `--validate` on the published folder, and attaches the zip, its SHA-256, the validation record and the test results to the GitHub Release. `release.ps1` becomes bump → tag → push. Today the lab would file the hash of a zip that it built locally while the updater installs a different zip that CI built. | `ci.yml`, `release.ps1`, `release-process.md` | M |
| ✅ T-2 | *(suite ready 2026-09-23: it passes when it is built as 1.0.0; the bump and the `[1.0.0]` changelog section wait for V-3, decision 7)* Version to 1.0.0 and the suite still passes (a test asserts that the version starts with "0."), `CHANGELOG` cut into a `[1.0.0]` section. | tests, props, changelog | S |
| ✅ T-3 | *(done 2026-09-23: the view models run without a window — `UiThread`, `Dialogs.Handler`, `MainViewModel(data, settings)`)* A `Caffeinated.App.Tests` project (WPF is not necessary): bus exclusion, RF KILL → cancel → RF off and parked, the simulated bench seeds a runnable plan, help integrity, theme-token parity, `PowerEntry`, `SwitchPath` view models. | new project | M |
| ✅ T-4 | *(done 2026-09-23: the M1 and M2 tests covered most of them; EngineReviewTests adds the watchdog latch, CAFFEINATED_DATA, a rejected command during a run and a five-position area calibration with its saturation checks)* Engine tests that the reviews asked for: playback cancellation, watchdog latch, `CAFFEINATED_DATA` resolution, schema migration, area-mode calibration with the saturation check, an `ScpiException` during a run, stale `PULM ON`, target 0, cal point 0 W. | `Caffeinated.Tests` | M |
| ✅ T-5 | Harness hygiene: packs, methods and budgets are copied into the test output, and `../../../../../` is not used; the trace tests in a non-parallel collection; the video tests deterministic with cleanup; ephemeral closed ports, not 9 and 1. | `Caffeinated.Tests` | S |
| ✅ T-6 | VirtualBench fidelity: one bench for each app start (state stays between runs), an LSProbe twin, `AMPL:UNIT` that changes the reply, a 488.2 flush/−410 option, termchar modelled for the TS-RSP, range rejection on the generator. | `VirtualBench` | M |
| ✅ T-7 | CI hygiene: test results and artifacts uploaded, timeouts, concurrency, Dependabot, NuGet lock file, the bench tools built. | `ci.yml` | S |

### M5 — Application robustness and first hour

| ID | Item | Where | Size |
|---|---|---|---|
| ✅ A-1 | Startup never leaves a process without a window: tolerant load for each file, with a report of what could not be read; a fatal startup shows the reason and exits; crash log in a writable location. | `App`, `MainViewModel.Load` | S |
| ✅ A-2 | Writable-data fallback (`%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData`) with a notice that shows one time when the install folder is read-only; UI-preference writes guarded. | `CaffeinatedDataLayout`, app | S |
| ✅ A-3 | RF KILL (idle) and the probe-server buttons catch their own failures; `Process.Start` guarded. | `RunViewModel`, `ProbeServerViewModel`, `MainWindow` | S |
| ✅ A-4 | Single-point calibration asks before it replaces a table of the same name; cal tables, gain references and correction tables get audited Delete and a read-only view. | Calibrate tab, Explorer | M |
| ✅ A-5 | The Guide card does not cover the Save buttons of the editors now; window clamped to the work area and its position remembered; X/Esc undoes the theme preview of Settings; "(none)" in the probe/amplifier/switch-unit combos; non-modal save feedback and Ctrl+S; the physical-bench label uses the critical colour of the theme. | app | M |
| ✅ A-6 | Video: the capture worker owns its teardown, no camera is opened on the UI thread, cameras are enumerated by name. | `Caffeinated.Video`, `VideoViewModels` | M |
| ✅ A-7 | JSON-only features (calibration methods, uncertainty budgets): an "Open folder" / "copy this preset to CaffeinatedData" action, and malformed files are reported in the UI and not skipped without a message. | Calibrate tab, Hardware Setups | S |
| ✅ A-8 | *(done 2026-09-23: each claim of the guide and the README was compared with the code; four code faults that this found were fixed — RF off before a trip is written, threshold search, idle RF KILL, caffeinated-selftest beside Caffeinated EMC; watts typed in a dBm box refused; F1 opens the topic of the tab)* Help and README made to agree with the code (empty first run, no Prologix transport yet, no blink detector, no measured correction tables, F1 context-sensitive). | help, README | S |
| ✅ A-9 | PerMonitorV2 DPI manifest. | `Caffeinated.App` | S |

### M6 — Open-source publication ⛔

| ID | Item | Size |
|---|---|---|
| ⛔ O-1 | **Publish from a fresh repository** (the plan in `oss/oss-rollout-plan.md`): each commit of the private repository contains the bench inventory of the lab (serials, PC name) and the lab e-mail. Fix the one test fixture that uses a real account name so that `export-public.ps1` passes, then export. | M |
| ✅ O-2 | *(done 2026-09-23, but not the LICENSE text itself: the licence picker of GitHub writes it when the public repository is made, per the rollout plan)* `LICENSE` (Apache-2.0), `NOTICE` with the legal name of the lab, third-party notices copied into the zip (OpenCV, OpenCvSharp, System.IO.Ports, .NET), `SECURITY.md`. | S |
| ✅ O-3 | A safety statement in the README and the About box: Caffeinated EMC keys RF amplifiers and a laser-powered probe; software interlocks are not a substitute for hardware interlocks; validate on your own bench. | S |
| ✅ O-4 | *(done 2026-09-23. Comments that cite `§n.n` refer to the published, historical `docs/design-plan.md`; the references to the private inventory and Toolbox are removed)* README written again for the current state (status, prerequisites: Windows 10 x64, a VISA runtime, the LUMILOOP TCP Server for that probe, the .NET 8 SDK to build); `design-plan.md` marked historical; `architecture.md` updated (project map, data on disk, one release procedure); private-plan section references (`§8.1`, "Toolbox") removed from public docstrings. | M |
| ✅ O-5 | Bench tools documented as a set and built by CI; lab-specific defaults and "add to rack-inventory.md" messages removed; tracked `*.exe.config` files untracked; `oss/gitignore.public` made to agree with the real layout. | S |
| ✅ O-6 | Issue templates, PR template, CODEOWNERS, DCO check. | S |
| ⛔ O-7 | **Name and icon for the public repository — the owner decides.** The name is never explained in anything published. The public tree has a placeholder icon (`oss\icon` in the lab repository, which `export-public.ps1` puts in; `-KeepIcon` intentionally keeps the internal icon). With a new name, the repository slug, the release source of the updater and the window titles also change. | S |

### M7 — Validation on the rack ⛔

This is hardware work that the software cannot do for itself. Each item puts a session or a trace
in the validation file.

| ID | Item |
|---|---|
| ⛔ V-1 | Verify on the bench the commands that are still marked unverified: SML03 `AM:DEPT`, `AM:INT:FREQ`, `AM:SOUR`, `AM:STAT?`, `OUTP?`; NRVD init sequence, `@ms@` timing, `SENS2:DATA?`, measurement time at the noise floor, zeroing; TS-RSP relays K8/K10/K11/K13 and registers 98/8D/8E; LSProbe second-client and error-queue behaviour, `:SYST:FREQ` across a reconnect. The SMR never answered Caffeinated EMC: verify it or remove it from 1.0. |
| ⛔ V-2 | A full uniform-field calibration with the LUMILOOP probe on the method that the lab selects (S-6), with the new saturation check (S-2) and a linearity record (S-3). |
| ⛔ V-3 | The side-by-side comparison: the same setup and reference EUT on EMC32 and Caffeinated EMC, N ≥ 3 runs for each test type; forward power and witness field agree within the uncertainty of the lab (design plan §9.3, §12.7). |
| ⛔ V-4 | `caffeinated-selftest --validate` green on the CI-built 1.0 release (T-1), filed with its SHA-256. |
| V-5 | An ISO 11452-2 run at a low level on the reference-point calibration, both polarisations above 400 MHz. |

## Deliberately not in 1.0

- Passwords (the Windows login is the authentication; the operator is recorded with the account).
- Multi-signal tests (IEC 8.3, Annex I), harmonic *measurement* (S-10 records the verification of
  the lab as a replacement), MIL-STD-461 RS103 live levelling, reverberation and TEM methods.
- The SMR in the validated 1.0 configuration (decision 8). Its pack stays, marked unverified.
- In-app editors for calibration methods and uncertainty budgets (A-7 makes the JSON workflow usable).
- Signed or timestamped manifests in addition to the anchor folder.

## Paperwork the lab owns

Unchanged from `docs/records-and-auditability.md`: the software validation plan and report (with V-3
as its most important part), the equipment record with the release hash, change control, access and
backup for `CaffeinatedData`, the figures in the uncertainty budget (S-11 gives the shape), operator
authorisation and training, and the run sheet as a controlled work instruction. Add: the standard
editions that are on the scope, and the harmonic verification method (S-10).

## Decisions (2026-09-23)

The owner answered D-2, D-3 and the grid, and left the other decisions to judgement. The judgement
decisions have that mark. Each of them can be opened again.

1. **D-1 Editions.** Settled by footnote 1 of the scope: the current editions. The remaining task is
   **buying ISO 11452-1:2025 and ISO 11452-2:2019** for the library. Then the ISO rows in "What the
   standards settled" must be compared again, and the ISO defaults of Caffeinated EMC obey the 2025
   text.
2. **D-2 ISO 11452-2 is not accredited** (owner). Caffeinated EMC keeps ISO 11452-2, because the lab runs it.
   Reports say if a method is on the scope and never imply accreditation for a method that is not
   on it (R-13).
3. **D-3 Product-standard signals: build them** (owner). S-16 and S-8 become blockers: spot
   frequencies, linear steps, FM, low-rate pulse and product-standard templates, compared with
   the library where it has the text.
4. **Grid: 0,5 m by default, adjustable** (owner). The Calibrate tab starts at 50 cm. Only an area
   on a 0,5 m grid gets the label IEC 61000-4-3. All other spacings get the label of a lab rule (S-6).
5. **RF KILL** (judgement, done in E-9). RF KILL takes the generator connection before the run can
   and latches it, with a worst case of one transaction. The help and the architecture notes say
   that a hardware interlock is the thing that protects people.
6. **Session deletion: archive only** (judgement, R-2). A record goes out of the list. Its folder
   stays, with an audit line.
7. **Version: 0.x until V-3** (judgement). 1.0.0 is cut only after the EMC32 side-by-side
   comparison. It is possible that a public 0.9 from the fresh repository comes earlier.
8. **SMR: out of the validated 1.0** (judgement). It never answered Caffeinated EMC. Its pack stays,
   marked unverified. It becomes the pulse route if the lab wants pulsed tests and does not buy
   SML-B3.

## Suggested order

1. **M1** in full (some days; nothing else is important if a trip leaves RF on), with the safety
   tests of T-4. Done 2026-09-23 except E-14.
2. **S-16, S-8, S-6 and R-13** — the decisions of the owner of 2026-09-23. Done the same day, except
   the method-file fields of S-8 (`MaxStepPercent`, `LevelSetting`). Templates for EN 50130-4 and
   ETSI EN 301 489-1 wait for current texts: the library has only a scanned 1996 EN 50130-4
   and ETSI EN 301 489-1 up to V1.8.1.
3. **R-1, R-2, R-3, R-4, A-1** — the ways in which a record or the data of the lab can be lost today.
4. **S-1 to S-4, S-7, S-9** — the checks of the standards themselves, then **V-1, V-2** on the rack.
5. **T-1, T-2, T-3, T-5** and the remaining items of M2 and M3.
6. **V-3** (the comparison runs) while the work on M5 and M6 is in progress.
7. Cut 1.0 with **V-4**, publish per **O-1**.
