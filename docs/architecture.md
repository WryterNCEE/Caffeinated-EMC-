# Caffeinated EMC architecture

This file is the 30-minute orientation for a second maintainer (design-plan §12.2). The
[design plan](../design-plan.md) explains *why*. It is a historical document now, and the
comments in the code cite its sections as `§n.n`. This file explains *where things are and what
must never break*. Keep it current when code is added. [roadmap-1.0.md](roadmap-1.0.md) says what 1.0
is. [records-and-auditability.md](records-and-auditability.md) is the ISO/IEC 17025 view.

## Project map

| Project | What lives there | Depends on |
|---------|-----------------|------------|
| `Caffeinated.Core` | Domain model, no I/O: quantities and units, device profiles and quirks, tables (frequency, correction, calibration), hardware setups, templates and their presets, calibration methods, uncertainty budgets (dB for the radiated level), the scope of accreditation, sessions and what a record contains (`RecordContent`, `SessionSnapshot`); the emissions side — `EmissionsFactor` (antenna factor / cable loss / preamp gain, sign by kind), `LimitLine`, `SteppedTable` (tables with steps), `EmissionsLevel` | nothing |
| `Caffeinated.Data` | Persistence and records: `JsonStore` (durable writes, schema check), `CaffeinatedDataLayout` (where the data folder is), `CaffeinatedDataLock` (one writer), `LabStore` (loading, name rules), `TableFiles`, the method and budget libraries; the record chain — `SessionJournal`, `SessionClose`, `SessionExport` (frozen CSV contract), `SessionReport`, `SessionIntegrity` (manifest, verification), `AuditLog`, `RecordAnchors`, `SessionAmendments`, `SessionArchive`, `SessionIds`; `ScopeStore`; `Emc32Import`; `TdkImport` (TDK Emissions Lab .trf/.clf/.pag/.lim → `*.factor.json` / `*.limit.json`, [emissions-tdk-import.md](emissions-tdk-import.md)); device packs; `Updates` (release check, verified download, side-by-side install — BCL only); `ILabLink` + `LabLinkLoader` (a link to the management platform of the lab. It is a module that the program loads by reflection from `Caffeinated.Link.dll` beside the program, when a build includes one. Without the module, nothing is linked and no Lab tab shows. The program never waits for the module.) | Core |
| `Caffeinated.Drivers` | Instrument I/O: `ITransport` + `TransportFactory` (`visa://`, `tcp://`, `virtual://`; `prologix://` is reserved and refused), `VisaTransport` (dynamic DLL load), SCPI instruments with the guard layer and bus-recovery ladder, the register switch unit, the LUMILOOP server helper — the Keysight N9038A MXE EMI receiver, read-only (`Keysight.MxeReceiver`) — the Sunol SC99V mast and turntable controller (`Sunol.Sc99vPositioner`, read-only, guarded by `*ESR?`; `Sunol.Sc99vMover`, moves in the template limits, no run uses it) — `BusScanner`, `TransportTrace`, `VirtualBench` (with the `VirtualMxe` and `VirtualSc99v` twins) | Core |
| `Caffeinated.Engine` | Test logic: `SweepPlanBuilder` (all pre-run validation), `BenchSession` (the one start sequence), `PlaybackRunner`, `CalibrationRunner`, `GainSurveyRunner`, `LinearityRunner`, `PreTestCheck`, `Watchdog`, `RfSafety`, `SetupContext` (limits and corrections of the path in use) | Core, Drivers |
| `Caffeinated.App` | WPF shell (`caffeinated.exe`): editors, Test Run, Calibrate, Rehearse/Review, charts, the Guide, the updater. Presentation only — no test logic | all of the above |
| `Caffeinated.App` (windows) | `HomeWindow` is the front door (tiles for the tool windows and for what they share). If you close the front door while a tool window is open, the program hides the front door, and ⌂ in a station bar shows it again. Caffeinated EMC closes when the last tool window closes, or when you close the front door while no tool window is open. `MainWindow` is the radiated tool, `EmissionsWindow` is radiated emissions (preliminary; `EmissionsViewModel` drives `Caffeinated.Engine.EmissionsRunner`, `EmissionsChartControl` draws it). Each process has one of each window, and `App.OpenRadiated` / `App.OpenEmissions` open them on the one `App.Vm` | everything |
| `Caffeinated.Video` | Video EUT monitoring (§10.6): `CameraCatalog` (cameras by name), frame sources, ROI detectors (with margin and readiness), clip buffer, `VideoMonitorChannel`, `ClipScorer` (it scores the detectors against marked footage; `docs/eut-monitoring-validation.md`). **Contains OpenCvSharp — the only project that is permitted to have a third-party dependency**; Drivers stays clean | Core, Drivers |
| `Caffeinated.SelfTest` | `caffeinated-selftest.exe`: read-only bench confidence check (§12.6 bench-smoke tier), `--verify` (records), `--validate` (the software validation record), `--clip` (it scores the camera detectors against marked footage); exit 0/1, and 2 for "could not read / reach" | Core, Data, Drivers, Engine, Video |
| `Caffeinated.Import` | `caffeinated-import.exe`: headless EMC32 → CaffeinatedData import (the same `ImportResult.SaveTo` that the app uses), `--tdk` for the TDK Emissions Lab factor and limit files and `--report`, a drive/power summary of cal tables. Use `--report` to look at a table before a run plays it back. This program never talks to an instrument | Core, Data |
| `Caffeinated.Emissions` | `caffeinated-emissions.exe`: radiated-emissions scans on the MXE (preliminary) — `check` (read-only; `--positioner` adds the SC99V status), `plan`, `rehearse` (the `VirtualMxe` and `VirtualSc99v` twins), `run`; the scan itself is `Caffeinated.Drivers.Keysight.MxeScanner` + `Caffeinated.Engine.EmissionsRunner`, the record is `Caffeinated.Data.EmissionsRecords`. Refer to [emissions-scan.md](emissions-scan.md) | Core, Data, Drivers, Engine |
| `tests/Caffeinated.Tests` | Unit/CI tier — all tests run against `VirtualBench`, and never use hardware | all |
| `tests/Caffeinated.App.Tests` | The tests drive the view models of the app through their commands on the simulated bench, with no window: run safety, editors, tables, failures reported | App |
| bench tools (`hardware-mapper/`, `chaincheck/`, `probecheck/`, `lsprobe/`, `caffeinated-probe/`; under `tools/` in the public repo) | Standalone .NET Framework 4.x programs that the in-box csc compiles. They are intentionally independent of the main solution. Refer to [bench-tools.md](bench-tools.md). `caffeinated-probe` is the one tool that is not a diagnostic: it is the HI-6005 driver bridge (x86, loads `ETSProbe.dll`, serves SCPI over TCP) | nothing |

Dependency rule: **arrows point down only.** Core knows nothing about I/O. The App
contains no test logic. Engine never touches the UI.

## The domain spine (Caffeinated.Core)

`DeviceProfile` (instrument as data: transport URI, safety ceilings, quirks dictionary)
→ `HardwareSetup` (named signal path that binds profile IDs, fwd/refl channels, path
element ratings; content-hashed) → `CalTable` (per-frequency generator level + forward
power for the target field; hash-bound to the setup that made it) → `TestTemplate`
(band segments, and each binds a setup + cal table; modulation, dwell, positions) →
`TestSession` (event-sourced record: software version, setup hash, serial manifest,
each event, each point result).

## Invariants — break these and you break the safety/17025 story

1. **No bare floats with assumed units.** Readings have an explicit unit + source
   (`Quantity`, and `LeveledKind` says what quantity a level is of; raw doubles have their unit in their name — `ForwardPowerW`, `GeneratorLevelDbm`). Conversion occurs at one point only (`Rf`).
2. **Never trust an instrument reply before you examine the error queue — and a queue that does
   not answer is not an empty queue** (`ScpiInstrument.PollErrors`: no answer goes up the bus ladder). The NRVD
   *proved on the bench* that it keeps a stale readable value after it rejects a query.
   All reads go through `ScpiInstrument.GuardedQuery`. The virtual NRVD has the same
   trap, and thus a regression fails CI.
3. **Tables refuse extrapolation with an exception** (`TableRangeException`). Interpolation is
   log-frequency / linear-dB only.
4. **All validation occurs before RF.** `SweepPlanBuilder` is the single gate: cal
   coverage, setup binding, hash match, cal age, review flags, AM *peak* power
   (+5.1 dB over CW at 80 % AM) vs amp compression and the rating of each path element,
   **each drive level vs the ceiling of the generator**, and **level scaling**. For level
   scaling, a cal table records the level at which the calibration was done
   (`CalTable.CalLevel`). The plan scales down to the (per-segment) test level and refuses to
   scale up. The runner does a plan that was calculated before the run. It never makes
   new levels during a run.
4a. **Forward power is verified unmodulated.** A meter reads an AM carrier 1.2–5 dB high.
   Thus at each point the runner does: modulation off → set → RF on → read and compare with
   the cal → modulation on → dwell. The CW reading is the recorded measurement. Calibration
   forces CW and sets a level *before* it sets RF to on. The virtual meters intentionally
   read AM high. Thus a runner that does not do this sequence fails in CI.
4b. **Limits belong to the amplifier in the path.** `SetupContext.Resolve(setup, …)` is the
   only source of watchdog limits and meter-path corrections. There is one context for each
   hardware setup, and the runner changes the context at a segment boundary
   (`PlannedPoint.SetupId`). The source is never "an amplifier from the store". The watchdog
   trips on reflected power, on forward power above the amp rating, and on forward power
   > 3 dB above the cal expectation. It guards each leveling step of a calibration and also
   each playback point.
   `ReflectedChannel = 0` means "no reflected sensor in this path": the program never
   queries the channel, and it gives a clear warning.
5. **RF off on each exit path, at each trip, and read back before the program tells a person that RF is off.**
   The program shows an operator prompt (a position, a band, a manually switched path) only after
   `OUTP?` answered 0 (`BenchSession.RfOffForOperator`). When Windows ends the session during a run,
   the program sends RF OFF first (`App.EndSessionSafely`). A watchdog trip sets RF
   to off on the thread that read the value (`RfSafety.CutOnTrip`), before the program logs
   anything. Each runner (playback, survey, calibration) sets RF to off in `finally` through
   `RfSafety.OffOrEscalate`. `RfSafety.OffOrEscalate` reads the state back (`OUTP?`), tries one
   more time, and logs `rf.off.verified`, `rf.off.unverified` or `rf.state.unknown`. Then the app
   tells the operator to use the front panel (the software never claims an RF state that it
   cannot prove).
   Unplanned exceptions stop the run with the outcome `error`, never as a crash without a record.
   The `Watchdog` trip ladder latches and never continues automatically. RF KILL goes to the
   generator connection itself (`IGenerator.EmergencyRfOff`). It takes the I/O lock of the
   connection before the run can (it waits for one transaction at most) and sends RF OFF. It
   latches the connection, and thus `SetRf(true)` throws. Then it cancels the run. Relays take an
   `RfOffProof` (`RfSafety.ProveOff`: RF OFF sent and read back) as a parameter. Thus a
   switch cannot move without an `RfOffProof`. The safety gates use `DeviceProfile.TouchesHardware`
   (physical mode *or* a hardware transport), never only the Mode, which a person can edit freely.
   A hardware interlock, not this software, is the thing that protects people. If the operator
   closes the window during a run, the program stops the run first.
6. **Quirks are data, not code.** Behavior that is specific to a model (settle ms, channel read
   dialects, drain-on-connect, no-IDN) is in the `Quirks` dictionary of the profile.
   We recommend that a new instrument is an addition of *data*, and only rarely of a driver.
7. **Every persisted JSON is schema-versioned** (`Schema` field, `JsonStore.PeekSchema`
   for migrate-on-load). Atomic writes only (temp + rename).
8. **Sessions stamp software identity** (informational version from the assembly).
   Tagged releases are the only builds that are permitted to stamp a bare version. Dev builds
   have `-dev`. The `points.csv` column contract is FROZEN — refer to `SessionExport`.
9. **One bus owner.** All instrument I/O goes through a single owner. There are no concurrent
   VISA calls: a run, a calibration and a live scan exclude each other
   (`MainViewModel.BusBusy`), and they never run beside EMC32 (§8.2 lockout). Each command
   goes through the **bus recovery ladder** in `ScpiInstrument`: timeout → device clear →
   one retry → `BusFaultException` → run outcome `bus-fault`. Clear comes *before* the
   retry (if not, a late reply would move each answer by one). Only bus-class failures
   go up the ladder, never a rejection by the instrument itself. No guessed values, ever.
10. **Read-only tools stay read-only.** rackmap, chaincheck, and caffeinated-selftest are
    permitted to query, never to command.

## Data on disk

We recommend that you keep `CaffeinatedData/` OUTSIDE the versioned app folder. Resolution (`CaffeinatedDataLayout.Resolve`): the
`CAFFEINATED_DATA` environment variable, used as named → `CaffeinatedData` beside the exe when this account can write
there → `%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData`, with a notice (roadmap A-2). All files are JSON that a person can read,
and the program writes them durably (`DurableFile`). Each change to lab data is a line in `audit.log`.

| Path | What |
|---|---|
| `Devices/*.device.json`, `HardwareSetups/*.setup.json`, `Templates/*.template.json` | The objects of the lab, saved by id (a rename replaces the old file, and the program logs it) |
| `Tables/*.cal.json`, `*.corr.json`, `*.freq.json`, `*.gain.json`, `*.linearity.json`, `*.precheck.json` | Tables and the records of the checks that were made with them, bound by name; uniformity reports beside the tables that they came from |
| `Tables/Deleted/` | Tables that are removed from use — kept, never loaded (A-4) |
| `CalMethods/`, `Uncertainty/` | The calibration methods and uncertainty budgets of the lab; the shipped presets are beside the exe (`calmethods/`, `uncertainty/`) |
| `Results/<session-id>/` | One record: `session.json`, `points.csv`, `events.log`, `report.html`, `snapshot/` (all that the run used), `photos/`, `clips/`, `notes.log` and re-issued reports, and `manifest.sha256`, which the program writes last |
| `Results/<session-id>.journal.jsonl` | A run in progress; if Caffeinated EMC stopped during a run, the program makes a record from it at the next start |
| `Archive/` | Records that are removed from the Results list — moved fully, never deleted |
| `audit.log` | Each save, delete, import and record close: who, when, what, hash before → after |
| `records.settings.json`, `scope.json` | The anchor folder (off-PC copy of each manifest hash); the scope of accreditation of the lab |
| `caffeinated.lock` | The program holds it open while Caffeinated EMC (or `caffeinated-import`) writes here: one writer for each folder |
| `ui.settings.json`, `ui.charts.json`, `ui.update.json`, `ui.guide`, `video.rois.json` | The preferences of this PC, the chart layout, the updater, the Guide, the Rehearse regions |
| `diagnostics/`, `Validation/` | The raw per-launch trace and crash log; `caffeinated-selftest --validate` records |

EMC32 import writes into the same stores. Imported templates come in as `ReviewRequired` and cannot
run until the flag is cleared.

## How to…

- **Add an instrument model:** make a device profile in the app (or JSON). Write
  driver code only if the SCPI dialect is really different. A quirk entry is better.
- **Add a transport:** implement `ITransport`. Register its scheme in
  `TransportFactory`. Never bind a vendor 488.2 API directly (§11.5). `Clear()` must
  discard all that is in transit (also a late reply) and must not change instrument
  settings. A peer that goes away is a `TransportException`, never an empty reply.
- **Add a chart metric:** extend `ChartMetric` + the switches in `SweepChartControl`.
  Add a `MetricOption`. The layout file gets it automatically.
- **Add an EUT monitor channel type:** implement `IMonitorChannel`. Sample() gives one
  verdict for each dwell.
  Extend `MonitorChannelType` + `MonitorChannelFactory` (or build it in the app, as for Video). Two
  rules: a monitoring problem reports Inconclusive, never Fail; and probes must be read-only
  toward the EUT unless they are explicitly configured to be different.
- **Change a persisted format:** increase the `CurrentSchema` of the type. Add migrate-on-load.
  Never break old files — they are lab records.
- **Cut a release:** there is one procedure, in [release-process.md](release-process.md): increase
  the version, tag, push the tag. CI tests, and refuses a tag that is not the same as
  `Directory.Build.props`. CI builds `CaffeinatedEMC-x.y.z.zip` + `.sha256`, runs
  `caffeinated-selftest --validate` on it, and makes the GitHub Release that the updater of each
  installed Caffeinated EMC sees. Versioned folders are the
  17025 identity — the updater installs side-by-side, never in place (§14).

## Testing tiers (§12.6)

1. **Unit/CI** (`tests/Caffeinated.Tests`, `tests/Caffeinated.App.Tests`): virtual bench, fixtures that
   are written manually (never real lab or R&S files). It runs on each push through GitHub Actions,
   two times: one time with the settings as they are and one time with a German culture
   (`CAFFEINATED_TEST_CULTURE=de-DE`), because the region settings of a bench PC must not change
   a number.
2. **Bench smoke** (`caffeinated-selftest`): read-only against the real rack — store parse,
   setup binding, template dry-run plans, instrument reachability + stale-error drain.
   Exit code 0/1 for scripts.
3. **17025 validation (P4)** cites both tiers as evidence.
