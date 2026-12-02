# Records and auditability — what Caffeinated EMC gives an ISO/IEC 17025 assessment

Written 2026-09-22. The lab intends to use Caffeinated EMC for accredited
radiated-immunity work (IEC 61000-4-3 and ISO 11452-1; ISO 11452-2 is not on the scope). An A2LA assessor works to ISO/IEC 17025:2017. This document says what the
software supplies for the clauses that apply to it, and what the paperwork of the lab must add. It
also says how the two go together. Clause numbers are 17025:2017.

## What the software provides

| Clause | Requirement | Caffeinated EMC |
|---|---|---|
| 6.4.13 | equipment records: identification, software version, verification | each session records `SoftwareVersion` = `X.Y.Z[-dev]+commit[.dirty]`; `caffeinated-selftest` prints it; `build\publish.ps1 -Zip` writes the SHA-256 of the release zip beside it |
| 7.2.1.5 | verify the lab can perform the method before introducing it | `caffeinated-selftest --validate` — the validation record (below); the bench comparison sessions |
| 7.5.1 | technical records sufficient to repeat the activity | `Results\<session>\snapshot\` contains the template, hardware setups, cal tables, device profiles with their limits, correction tables and gain references exactly as the run used them. A run uses its own copies, which it takes at its start: a Save in an editor during the run changes the next run, not this run or its record. The snapshot also contains the camera regions when a video monitor ran. `session.json` contains each event and point, the setup content hash, the instrument serial manifest, the margins that the run really held, the signal for each point and the readiness issues that were accepted at the start |
| 7.5.1 | identification of personnel | the operator is selected in the station bar (list in File → Settings), and the record contains the operator together with the Windows account from which the run was started |
| 7.5.2 | amendments traceable to the person and the time | `CaffeinatedData\audit.log`: each save or delete of lab data — who@machine, when (UTC), what, item, file hash before → after, note. A deleted calibration, correction or gain table is not destroyed: the program moves it to `CaffeinatedData\Tables\Deleted` and logs it at the two paths with the same hash. The log also contains the manifest hash of each session at close. A note that is added to a record goes to `notes.log` (appended, never edited). The program keeps the report that was issued at close as it is, and writes a numbered `report-amendment-NN.html` beside it. The program logs the amendment with the manifest hash before and after. It refuses an amendment on a record that does not verify at that time, so that the amendment cannot list an altered folder again |
| 7.6 | measurement uncertainty | an uncertainty budget as data. An EXAMPLE is shipped in `uncertainty\` (radiated field) with placeholder figures that never go into a record: a setup that is bound to a shipped example gets a readiness warning, and the report states only the inputs that the software controls. The budgets of the lab itself are in `CaffeinatedData\Uncertainty`. A budget is bound to the hardware setup. The software combines it by root-sum-square and expands it (k = 2), with the forward-power tolerance of the run filled in. The budget is kept in the `snapshot\` of the record, and the report prints it with the arithmetic |
| 7.7 | validity of results | the readiness card refuses: a cal that is past the validity of its method, a level above the cal level, two bands with one name, a band with no cal table, a modulation peak above the amplifier rating, a margin that is out of its bounds. It gives a warning, which goes into the record, of a cal that was recorded on other hardware (hash). The watchdog stops a run when its forward power goes out of the expectation window |
| 7.8 | reporting | `report.html`: outcome, test as run (level, dwell, modulation, positions, margins), band segments with signal/setup/cal, cal tables with date, validity, probe, method and hardware binding, hardware setups and their paths, instruments with limits, readiness at start, verdicts, chart, each point, event log. At close, the program writes the **report templates** that the test template names to `CaffeinatedData\Reports\<record>\<template>\`: beside the record, never in it. (Settings → Reports: a report template is a named layout of blocks. The sections can be in any order, with headings, paragraphs, the logo, page breaks and signature lines, below the heading and footer lines of the lab.) Report… on a record writes one after close. Each of these reports says that it was made from the record and that the issued report contains everything |
| — | the report layout editor's preview | The WebView2 of Microsoft (Evergreen runtime, a Microsoft component; the loader is shipped with caffeinated.exe) shows a page that is drawn to a temporary folder, read-only. Without the runtime, the editor operates the same with Open in browser. The program reads no record through it, and it writes nothing |
| 7.11.2 | software validated before use and after changes | `caffeinated-selftest --validate`, which is run again for each release; the automated test suite (about 800 tests at the time of writing, run as is and with a decimal-comma culture) |
| 7.11.3 a, b | protected from unauthorised access, safeguarded against tampering and loss | The program writes `manifest.sha256` last, and it covers each file of a session. `caffeinated-selftest --verify` (and Test → Verify records…) calculates the hash of each record in Results and Archive again. It names all that was modified, is not found or was added later. This includes a manifest that is not found, when the audit log or the anchor has a hash for the record. It identifies a record by the id in the record and not by the name of its folder. If the audit log knows nothing of a record, it marks the record as checked against its own manifest only. It compares the manifest with the hash that the audit log has and with the **anchor folder** (a share off the PC that receives the manifest hash of each record at close and at each amendment). Thus a folder that was edited together with its manifest, or together with the audit log also, still shows |
| 7.11.3 e | system failures recorded | the write-ahead journal recovers a session after a crash; `diagnostics\session-*.txt` traces each instrument transaction; the crash handler writes `caffeinated-crash.log` |

**Unreleased builds.** A version with a pre-release label (`0.2.0-dev+…`) or `.dirty` (built from
a tree with uncommitted changes) has an "unreleased build" banner in the report and an Info
line on the readiness card. Bench work is permitted on such a build. An accredited record is not.

**Evidence, not protection.** The manifest and the audit log make changes visible. They do not
prevent them. A person who can edit the session folder can edit the manifest. The verifier is a
separate tool. We recommend that the records of the lab contain the hash of the manifest itself
(or the hash of the full folder) at the time of the report: a signed PDF of the report, a checksum
in the job file, a write-once archive, or what the quality system already uses for records.

## What the anchor does and does not protect against

For each record, the anchor folder contains the SHA-256 of its manifest at close and at each
amendment, one line for each event. Verification makes sure of three things against it. The
manifest at the time of verification is the last anchored hash. The chain of hashes in the audit
log for the record is the same chain, in the same sequence, from the first anchored event on. Each
audit event started from the hash that the event before it gave.

**It shows:**

- a record that was altered after it closed, also when the manifest was written again and a line
  that agrees was forged into the audit log on the bench PC;
- an audit history that was edited: a line that was removed, moved or written again for that
  record;
- a record folder that was deleted or moved away, when the verification is run on Results (the
  anchor folder still contains its file: "anchored record(s) in neither Results nor Archive").

**It does not:**

- **Prevent anything.** It is evidence after the event. The folder permissions and the backups
  protect the records. The anchor shows if they were changed.
- **Protect against anyone who can change the anchor folder.** The protection comes only from
  the location where the anchor is kept. The share must be write-once or append-only for the
  bench account, and a different person must administer it. A share that the bench account can
  write again protects nothing.
- **Prove a record was right when it was made.** If a run was falsified before it closed, by a
  modified build or an edited journal, the anchor contains the run as it was written. The build
  stamp, the validation record and change control are the controls for that.
- **Sign anything.** A SHA-256 is not a signature: any person can calculate the hash of altered
  content. The hash has a meaning only because a copy of it is in a location where the bench PC
  cannot write it again.
- **Vouch for a hash it never received.** When the share is not available at close or amendment,
  the program still writes the record and its audit line, and it logs the failure
  (`session.anchor-failed`). Then verification reports that the record does not agree with its
  anchor, and it names the logged failure. A person decides if the record is genuine.
- **Keep time.** The times in the anchor and the audit log come from the clock of the bench PC.

Audit and anchor lines contain the full 64-digit SHA-256. Lines that earlier versions wrote contain
the first 16 digits, and verification accepts those by prefix. Verification reports a line in the
audit log that it cannot read, with its line number. Such a line fails a record if the line contains
the id of that record, or if the record has no readable entry. Verification reports a damaged line
about a different subject, and that line does not fail the record.

## Conducted emissions (the mains port through a LISN on the MXE)

Added 2026-11-05, PRELIMINARY: the conducted measurement of this program is not validated. Thus nothing from it
is issued under the accreditation (the test itself is a scope line). The records of the Conducted emissions window
(`Results\Conducted\<stamp> <template>[ REHEARSAL]\`) use the same machinery: one manifest, one audit log, one
anchor, one verifier. The record walker (`SessionIntegrity.RecordFoldersIn`), the anchor check and the archive know
the `Conducted` folder as they know `Emissions`: it is a level that contains records, not a record. Thus
`caffeinated-selftest --verify`, the Review tab and the Explorer find these records, a note amends them, and the
program archives each record fully to `Archive\Conducted\<record>`. Older records of each kind verify unchanged:
the program wrote nothing again that existed.

| Clause | Caffeinated EMC on the conducted side |
|---|---|
| 6.4 / 6.4.13 | the program identifies the receiver (`*IDN?`, `*OPT?`) and names it in the record with its options. The LISN factor and the losses of the limiter and of the cable are named as signal paths of the equipment register when the template names them as such. They go into `conducted.json` with the calibration that they had at that time (`Equipment`, `EquipmentRegister`). The checks of the register apply as they do for radiated emissions |
| 7.2.1.5 | the program reads back the full set-up of the receiver and compares it before it scans a line (the start, stop, RBW, dwell, attenuation, input, scan type and points of each range; the coupling, the detectors, the corrections of the receiver itself OFF). A difference is a warning on the record or a refusal. The program never uses the value of the receiver itself without a message. The scan type that the receiver really ran (time domain, or stepped where it has no TDS option) is on the record |
| 7.5.1 | `conducted.json` (operator, Windows account, station, test details, the template as run, the identity and options of the receiver, the settings of each line as read back, its peaks, the parts of its prescan that are over a limit and have no final, and each final with its reading, the factors that were applied at that frequency, the limit and the margin), `scan <line>.csv` (the two traces point by point with their corrections, limits and margins, with a mark on the peaks that were sent to finals), `finals.csv`, `report.html` |
| 7.5.2 | a note that is added later goes to `notes.log`, with a numbered amended report beside the original report. The original report is kept unchanged. The program updates the manifest and the audit log |
| 7.6 | the expanded uncertainty of a range (`UncertaintyDb`, k = 2) comes from the template. The report gives it with the results of the range, and the program does not use it to decide them (ANSI C63.4-2014 10.2.8.2; CISPR 32 clause 11). The report says that a test run to CISPR 16-4-2 4.1 would compare it with U_cispr first, and that this is not done here |
| 7.8.6.1 | the methods block states the decision rule that was applied (a result at or below the limit, as measured, passes; a part of the peak trace that is over the lowest limit and has no final is INCOMPLETE; an overloaded measurement decides nothing) |
| 7.8 | the verdict for each line and overall (PASS, FAIL, INCOMPLETE, PRESCAN ONLY). An overloaded measurement (the SIGNal sub-register of the receiver) decides nothing and makes the run INCOMPLETE. The receiver of the lab sets bit 12 of the questionable-integrity summary after each EMI scan when nothing is overloaded. The program records this bit and does not judge it. A rehearsal on the simulated receiver says REHEARSAL in its folder name, its banner and the lists |
| 7.11.3 e | a run that the operator stopped or that an error stopped keeps what was measured, marked with its outcome. On each exit, the program restores the corrections, input, coupling, external gain, auto align and final detectors of the receiver. For a crash or a power cut during a run, the run has a write-ahead journal: the program writes the files of the record itself again into `Results\Conducted\<run id>.conducted-journal\` at each line prompt, after the scan of each line and after each final. At the next start, the journal becomes a record (`ConductedJournal.RecoverAll` from `SessionClose.RecoverAtStartup`), outcome RECOVERED, closed `session.recovered`, with a warning that the settings of the receiver were not restored. The program removes a journal that is beside a record that was written, and it never writes that record again. The record walker never lists a journal folder |

**File contracts (2026-11-05).** `scan <line>.csv`: `frequency_mhz,peak_dbuv,peak_corrected_db,peak_limit_db,peak_margin_db,average_dbuv,average_corrected_db,average_limit_db,average_margin_db,final`
(MHz to six decimals, dB to two, an empty limit cell = no limit, `final` = 1 on a point that was sent to final measurement).
`finals.csv`: `line,range,frequency_mhz,detector,dwell_s,reading_dbuv,factors_db,corrected_db,limit,limit_db,margin_db,result,rbw_khz,contributions,notes`
(`result` = pass | FAIL | no limit | void (decides nothing). A final on which the receiver reported an overload is void, and this has priority over all other results.) The program writes each number in the invariant culture. It also renders `report.html` (a hashed file of the record) in the invariant culture, for each thread that calls (`ConductedReport.Html`). This was made after a de-DE run printed "13.268" points there. The id of the record, as the audit log and the anchor know it, is the name of its folder (as for a radiated-emissions record), not the `Id` in `conducted.json`. `conducted.json` does not contain derived values now (spans, bands, point estimates, verdicts). The program calculates them again on read. Clauses that the record text cites were corrected on the desk pass of 2026-11-05 (`docs/conducted-pass-2026-11-05.md`): the peak-passes rule is ANSI C63.4-2014 4.2.3 / 4.2.4.1 and 47 CFR 15.35(a), the six-highest table 10.2.8.3. Older records keep the former wording unchanged, as evidence of what they said.

Not yet: nothing from this program ran on the real receiver. The driver is built from the captured traffic of
the suite of the lab (`docs/traces/`, with the serial of the receiver and the addresses of the lab removed) and is
proven on the twin only. Also not yet: the comparison with the suite and with TDK on the same EUT, which is
the thing that removes "preliminary".

## Changes to what a record contains (2026-11-02, fifth pass)

New fields are optional and are absent on older records. Older records still pass `caffeinated-selftest --verify`
(a manifest covers the bytes that were written; nothing writes an old file again):

- `TestSession.Simulated` — true when no instrument of the run touched hardware. The report has a REHEARSAL
  banner and the lists say "· rehearsal". You can identify an older rehearsal record only by its instrument manifest
  (the twin's former `*IDN?` identities — the name of the twin until 2026-11-04) and the `virtual://` transports in `snapshot/`.
- `CalTable.NonUniformHz` — the frequencies where a uniform-field calibration did NOT meet IEC 61000-4-3 6.3.1.
  The plan refuses a band that crosses such a frequency. A record that was made on an older table (no field) and
  was run at such a frequency lists it under Deviations ("the result there is not a 61000-4-3 result").
- `EmissionsRun.WindowsAccount`, `AmbientTempC`, `HumidityPct` — as the radiated records already
  had. The Times block of the report prints the conditions, and "not recorded" in red when a condition is blank
  (ISO/IEC 17025 7.8.3.1 b).
- `EmissionsFinalResult.VbwHz` — the video bandwidth with which an analyzer final was measured, read back
  (ANSI C63.4 10.2.4); 0 for the EMI meters and on older records.
- Startup recovery: if the last runner line of a journal is `run.end`, the program builds the record again with
  that outcome, and the event is `session.recovered-close` ("the run finished; its close did not"). Without that
  line, the outcome stays "recovered from write-ahead journal (run did not finish cleanly)" with
  `session.recovered`. Each of the two lines now says that the generator was not read back at that start. The
  program clears a `snapshot/` that was only partly written before it writes the snapshot again. Thus a
  recovered record contains one copy of each setup, table and profile.
- If a record write fails at close, the event log (`record.not-written`) and a dialog say this. The journal
  keeps the run for the next start. If the journal also stopped, the program writes the full session to
  `%LOCALAPPDATA%\CaffeinatedEMC\Unsaved\<id>.session.json` on the bench PC. This is a file to give to the owner, not a record.
- (2026-11-04) An emissions run that the operator stopped says in its outcome detail what the stop did to the
  receiver: "stopped by the operator: :SENSe:FSCan:SCAN:ABORt sent to the receiver, and answered" (the analyzer:
  ":ABORt sent to the analyzer, and answered"), or that the receiver did not answer the stop. Older records say
  only "stopped by the operator", or what the stop of the positioner did. Nothing else in the record changes.
- (2026-11-04) **The lab link's settings are logged.** A build that includes the link module (`Caffeinated.Link.dll`
  beside the program; `docs/toolbox-integration.md`) keeps the addresses of the platform and of the database in
  `CaffeinatedData\lab-link.json`. A save that changes the file is the audit event `lab-link.saved` (the hash of
  the file before, the addresses in the detail). The location to which a record will be sent is part of the
  records system, as the anchor folder is. The secret of the station is never in the data folder and never in the
  audit log: it is kept with DPAPI under `%LOCALAPPDATA%\CaffeinatedEMC\lab-link.secret`, for that Windows account
  on that PC. No record file changes. A snapshot that contains `lab-link.json` contains addresses only. A build
  without the module writes none of this.
- (2026-11-04) **The program's name.** The software had another name until the change under [Unreleased] in
  CHANGELOG.md. It is Caffeinated EMC from that change on. A record names its software in the report heading and
  the "Generated by" footer, the first line of the plain-text export,
  the holder of the data-folder lock and, for a rehearsal, the `*IDN?` identity of the twin (another name before,
  `CaffeinatedEMC-VIRTUAL` after). Records that were written before the change keep the former name as written:
  `caffeinated-selftest --verify` compares the bytes of each file with `manifest.sha256` and never reads the name.
  Thus they verify unchanged, and nothing writes them again. A report that is made again from an older record
  (Report… on the record) prints the new name. The report that was written at close, in the record, keeps the old
  name. The data folder is `CaffeinatedData` (`CAFFEINATED_DATA`). A bench PC keeps its records if you rename the
  old folder. Do not copy the files to a new folder.
- (2026-12-01) **The wording of messages is Simplified Technical English.** The messages that the program shows
  to the operator were written again in Simplified Technical English (ASD-STE100): the plan errors and plan
  warnings, the refusals, and the exception messages of the drivers and the runners. A record quotes some of
  these messages: the plan issues of a session (`plan.<severity>` events), the plan warnings and the release
  notes of the receiver in `run.Warnings`, a refusal or a fault in an outcome detail or a halt reason, the
  `prompt.shown` and `run.refused` events. Records from this change on contain the new wording of those messages.
  The facts in each message are the same: the same numbers, units, limits and clauses. The text that the record
  writers make themselves did not change: the reports, the CSV headers and cells, the journal and event lines,
  the audit details, the verification findings, the scope and uncertainty statements, the validation record.
  No file format, field name or schema changed. Older records keep their wording and verify unchanged:
  `caffeinated-selftest --verify` compares bytes with `manifest.sha256` and reads no message.
- (2026-12-02) An uncertainty budget in `snapshot/` is always a budget in dB for a radiated path, and it has no
  list of tests of its own. A scope file has only methods with a frequency range. Older records can contain members that the program
  does not read now: the reader ignores them, and the records verify unchanged (`caffeinated-selftest --verify`
  compares bytes with `manifest.sha256`).

## What the lab must add

1. **Software validation plan and report** (7.11.2). Intended use; the requirements (the
   standard clauses that the software implements — refer to `docs/field-calibration-standards.md` and
   `docs/test-signal-modulation.md`); the evidence: the `validation-<version>-<date-time>.txt` from
   `caffeinated-selftest --validate`, the automated test results, the bench comparison sessions (Caffeinated EMC
   against EMC32 on the same EUT and setup — the part that assessors like most), acceptance criteria,
   signature, date.
2. **Equipment record** for Caffeinated EMC: version, zip SHA-256, PC, install folder, install date,
   validation reference, intermediate checks (`caffeinated-selftest` at start of day and after each change
   to the rack or the software).
3. **Change control**: the release that is approved for accredited work; `--validate` and the test
   suite before each adoption; the git tag is the configuration item. An in-house or
   open-source origin changes nothing here. The important point is that the lab controls the exact
   version that it runs.
4. **Access and backup** for `CaffeinatedData` (folder permissions, backup schedule, retention).
5. **Uncertainty budget figures**: the certificate and datasheet numbers that go into the copy of
   the budget file that the lab has (the software does the arithmetic and prints it; the figures
   come from the lab).
6. **Operator authorisation and training records**; the run sheet as a controlled work instruction.

## The tools

```
caffeinated-selftest                     bench confidence check: every profile, setup, cal, template loads and plans
caffeinated-selftest --verify [folder]   re-hash one session folder, or every record under CaffeinatedData\Results, against
                                 the manifest and the audit log
caffeinated-selftest --validate [folder] the validation record, written to CaffeinatedData\Validation by default
build\publish.ps1 -Zip           the release folder + zip + SHA-256
build\release.ps1 -Version X.Y.Z tag, test, publish, validate and hash a release (docs/release-process.md)
```

## Not built (as of this writing)

- Passwords. The operator is a name that is selected from the list of the lab and recorded with the
  Windows account that started the run. The Windows login is the authentication.
