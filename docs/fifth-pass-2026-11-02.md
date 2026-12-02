# Fifth desk pass — the scope of accreditation and the standards behind the tests (2026-11-02)

Seven read-only reviews, each with a different brief, examined master f038ebd. The reviews read the standards of
the lab in its standards library (nothing copied into the repo, clauses cited). The
seven reviews were:

- a coverage matrix of the lab's A2LA scope (rev. 2026-06-29) against what Caffeinated EMC does;
- IEC 61000-4-3 / ISO 11452-1 and the radiated clauses of the product standards against the plan and the runner;
- IEC 61000-4-4 / -4-5 / -4-11 against the transient presets, runner and report;
- ANSI C63.4:2014, 47 CFR 15, CISPR 16 / 32 / 25 against the emissions tool (in addition to
  `emissions-standards-review.md`; the review found that all of its items were acted on);
- ISO/IEC 17025:2017 clauses 6.4, 7.5, 7.6, 7.8, 7.11 and 8.4 against the records;
- an adversarial review of the five latest commits;
- a search for system-level weak points (clock, storage, recovery, identity, concurrency).

The items that were confirmed in the code and fixed are in §2. The items that are left, with the person who
decides, are in §3. The matrix is in §1.

## 1. The scope, and what Caffeinated EMC covers

The scope has approximately 45 lines. Caffeinated EMC was built for three of them and touches a fourth:

| Scope line | Tool | Coverage today | What is missing |
|---|---|---|---|
| Radiated RF immunity 80 MHz–6 GHz, 10 V/m — IEC 61000-4-3 + adoptions, ISO 11452-1 | Radiated | **full to 3 GHz**; a third amplifier setup is necessary for 3–6 GHz (no code) | presets for IEC 61326-1, IEC 61000-6-2, CISPR 14-2 §5.5, CISPR 24 / EN 55024; for EN 50130-4 and ETSI EN 301 489-1 it is necessary to buy the current editions; the `scope.json` of the lab from the example (every record says "no scope configured" until it exists) |
| EFT IEC 61000-4-4 | Transients | partial: AC power ports, single and three phase | capacitive-clamp (signal ports) and DC-port presets; three-phase at 100 kHz and level 4; the counter unit (the rack is necessary); an EFT-specific pre-test verification (§7.2.2) — today the surge check gates an EFT run |
| Surge IEC 61000-4-5 | Transients | partial: AC power ports | interconnection lines (§7.4–7.6), DC ports, 10/700 µs (`TELECOM`) — coupling hardware first; N–PE as its own unsynchronised 5+5 step is the owner's call (today 40 synchronised, "a superset") |
| Dips IEC 61000-4-11 | Transients | manual record of an NSG 3040 run | an IMU3000 `DIPS_AC` preset and glossary (owner: which generator); supply monitored to 2 % during the test (§8.3.1) as a required field; three-phase series |
| Ring wave IEC 61000-4-12 | Transients | none | a `RINGWAVE` preset (the IMU3000 has the test) |
| Radiated emissions — FCC 15B (C63.4), CISPR 11/14-1/15/22/32, ICES, VCCI… | Emissions (PRELIMINARY) | prescan + finals on the MXE, rehearsed on the twin, never run on the real receiver | the first real run and a comparison against TDK; a scope statement in emissions records (there is none); CISPR 25 ALSE geometry and wording; MIL-STD-461G RE102 bandwidths; MP-5 and 9 kHz–30 MHz loop bands |
| Conducted emissions (the same lines, LISN) | — | none | a LISN/AMN path and transducer kinds (L) |
| Harmonics/flicker, magnetic fields, ESD, conducted RF 61000-4-6 / ISO 11452-4 / -5, 61000-4-8/-9/-16, every radio line (15C–F, licensed parts, RSS, ETSI radio), DO-160F §21, RE101/CE102 | — | outside Caffeinated EMC's intent | other equipment and a different workflow; an owner decision before any of it becomes a Caffeinated EMC goal |
| Product standards (CISPR 24/35, EN 55014-2, EN 50130-4, 60601-1-2, 61326, 61000-6-x, UN R10 …) | Radiated + Transients | partial | each is a named preset at the levels of the standard (S each); the ALSE method of UN R10 Annex 9 is ISO 11452-2, which is **not** accredited |

**Library gaps found during the reviews** (the owner's list): ANSI C63.4:2014, the method that the scope names, is
not on the share (only C63.10); C63.17, C63.26, TIA-603; CISPR 24 / EN 55024 current, CISPR 20; ISO 11452-1:2025 and
11452-2:2019 (only 2005 / 2004); IEC 60601-1-2:2014+A1:2020 (only ed. 3); EN 50130-4:2011+A1 (a 1996 scan, no
text); IEC 61000-6-2 current; ETSI EN 301 489-1 later than V1.8.1; MIL-STD-461F. The current CISPR 16-1-6 /
16-4-2 / 16-2-3 EN copies are FileOpen-locked. The clause numbers of CISPR 25 are different between ed. 3 of the
library and EN 55025:2017 (6.5 = ALSE in ed. 4). We recommend that the owner confirms which one the scope line means.

## 2. Changed on this pass (all on the virtual bench; nothing tried on the rack)

**Radiated immunity**
- **A non-uniform frequency is refused, not used.** The combiner wrote a point at every frequency, uniform or
  not, and only a status line said "NOT uniform at …". The plan never saw it, and a 61000-4-3 result at such a
  frequency went into the record with no mark. `CalTable.NonUniformHz` now stays with the table. The plan refuses
  a band that crosses such a frequency (6.3.1). A report run on an older table lists them under Deviations.
- **Product standards inherit the method.** "IEC 60601-1-2", "CISPR 35", "IEC 61326-1", "IEC 61000-6-x",
  "EN 55014-2", "EN 50130-4", "ETSI EN 301 489" templates were family `None`: no dwell floor, no step rule, any
  AM. `StandardRules.MethodFamilyOf` gives them 8.3 / 8.4 of IEC 61000-4-3. The 4.2.2.1 alternative of CISPR 35
  (4 % at twice the level) is a warning that the record keeps, not a refusal.
- **The test signal is checked** against Table 2 (80 % ± 10 % AM, 1 kHz ± 0,1 kHz) for the IEC family and its
  product standards. The program no longer plans an "IEC 61000-4-3" template at 50 % / 400 Hz as that test.
- **The watchdog watches the dwell** (rule 2). Its inputs were the read before the dwell and the read after it.
  A cable that came off in second 1 of a 10 s dwell was seen in second 10. It now takes a sample one time each
  second through the same reads. Under modulation only the dead-path (far-under) check is applied, because the
  meter reads modulated power.
- **A rehearsal on the simulated bench says so**: `TestSession.Simulated` (no instrument touched hardware),
  a REHEARSAL banner on the report and "· rehearsal" in every list. The emissions tool already did this.
- Instrument due dates are judged on the calendar day of the lab. They were judged in UTC, and after 19:00 EST an
  instrument due today was "out of calibration".

**Transients**
- **The generator is stopped first** in the finally of `TransientRunner`. On every early exit, two operations ran
  before `RUN:STOP`: the Dispose of the monitor sampler (a thread join of up to 2 s and the release of the camera)
  and the write of the step row in progress. The comment said "the monitors go last", but the code had them first.
  Every exit path got to a stop or a read-back before this change and after it. This change is about the order.
- A run no longer continues past the generator-check question when the early read returned without a reading
  (a timer read in flight). It asks for Read and stops.
- The transient report always prints the Ambient row ("not recorded", in red, when blank — 17025 7.8.3.1 b).

**Emissions**
- **Analyzer finals set the video bandwidth to a minimum of 3 × RBW** (ANSI C63.4 4.2.4.1, CISPR 25 4.4.1). They
  no longer use the auto coupling of the analyzer (1:1 on the X-Series). They read the bandwidth back, refuse a
  narrower read-back, and record it on the final (`VbwHz`). The plan gives a warning for an analyzer band that is
  set below 3 × RBW. It also gives a warning for any band below 1 GHz with an RBW below the CISPR reference
  bandwidth, with any finals. (A 9 kHz prescan below the limit does not represent the 120 kHz measurement —
  15.35(a), C63.4 4.2.3.) The owner must decide if such a band can pass by prescan at all (§3): TDK's own states
  scan at 9 kHz / 30 Hz below 1 GHz.
- `EmissionsRun` holds the Windows account and the ambient conditions from the station bar. The report prints
  them (the row says "not recorded" in red when blank).

**Records and the app**
- **A run that finished, but had a close that failed, is no longer written again as "did not finish cleanly".**
  Startup recovery now keeps the outcome from the `run.end` line of the journal (`session.recovered-close` says
  what occurred). It clears a half-written `snapshot/` and no longer makes a second copy of every file with `-2`.
  Every recovered radiated record says that the generator was not read back at that start.
- **A record write that fails no longer loses the run without a message.** `SessionClose.Close` has its own catch.
  The event log and a dialog say that the journal holds the run (rebuilt at next start). If the journal had also
  stopped, the full session is written to `%LOCALAPPDATA%\CaffeinatedEMC\Unsaved\` and the dialog says where.
- A transient record with an EUT that did not meet the criterion (or with pulses that have a monitor Fail) is red
  in the Review list, as its report classes it. The list had only the outcome word.
- Save the log… opens beside the record, never in it. It refuses a folder that holds `manifest.sha256`
  (a file added to a closed record fails its verification).
- The type-to-filter combo no longer writes "" to the view model when it takes its own view (an editor opened
  as dirty). The Text binding is removed for the swap and then put back.

## 3. Left as found, with who decides

**A — a record or result an assessor would question (software work, scoped)**
1. **The customer-facing report is not a controlled record** (17025 7.8.8, 7.11.3, 8.4): `CaffeinatedData\Reports\…`
   is written with no manifest and no audit line. It is overwritten in place and has no report number or
   revision. The issued `report.html` in the record has no lab heading. Fix: a report id + revision for each
   issue, hashed and logged, never overwritten, "supersedes" on a re-issue. One PR.
2. **A report layout can drop the mandatory statements** (`ReportBlocks`: banners, identity with the scope
   statement, deviations, uncertainty can all be hidden; the supplied emissions "results" layout drops `methods`,
   which contains the uncertainty). Fix: a fixed header set for each kind, rendered outside the layout loop.
3. **Emissions records make no scope statement** (`AccreditationScope` has no emissions branch). The PRELIMINARY
   banner is the only statement, and it is a block that can be hidden (2).
4. **The audit log is append-only by convention**: `--verify` cannot see a deleted non-record line
   (`template.saved`, `cal.deleted`) or a full deleted day. The chain is per record. Fix: each line contains the
   hash of the previous line; `--verify` reports the first break. Lines name the Windows account, not the operator.
5. **No write-ahead journal for an emissions run**: after a crash at final 30 of 40 after a two-hour prescan,
   there is nothing on disk.
6. **The decision rule is never stated** with any PASS/FAIL (7.8.6). Emissions decide `margin ≥ 0` with U
   "reported, not used". Radiated and transient decide "meets / does not meet" with no rule at all. Fix: a
   per-template `DecisionRule` string printed beside every verdict; default per standard.
7. 7.8.2.1 items that are absent from all three reports: customer name/contact, date of receipt, the unique id on
   every printed page and an end-of-report mark, "results relate only to the item tested", the person who
   authorises (the review note is free text, any account). Fields on `RunDetails` and a print header/footer.
8. Radiated:
   - an out-of-calibration instrument only gives a warning (transients and emissions refuse);
   - a run with no uncertainty budget continues;
   - a calibration recorded on a changed setup only gives a warning;
   - a failed ISO 11452-1 5.4 harmonic verification only gives a warning, and no dBc limit is stored;
   - the +10 dB relaxed-window allowance is counted across the calibration grid, not across the frequencies of
     the run (6.3.1 says 3 % of the test frequencies);
   - an imported cal with no recorded level replays "as recorded" with a Warning;
   - polarisation is inferred from a "/ H" suffix ("Front H" is run as vertical).
9. Emissions:
   - the fixed-position prescan passes the rest of the spectrum on one position (C63.4 8.3.2.1 makes
     the 360° / 1–4 m investigation the compliance measurement). The owner must decide if a prescan without
     positions can PASS a frequency at all, or only finals;
   - the linear `Average` detector in an analyzer final averages one trace bucket, not the pulse train (15.35(c));
   - the peak limit of 15.35(b) (avg + 20 dB) is not enforced unless the template has a peak line;
   - a "no limit" (1000 dB) range counts as a pass in the run verdict;
   - CISPR 25 ALSE runs get CISPR 32 / C63.4 wording and the rules to maximise;
   - C63.4 clause 10 makes the site/validation reference and the edition of the measurement standard mandatory
     on the report.
10. Transients:
    - the Steps block of the report omits the repetition interval, coupling impedance and sync mode
      (61000-4-5 §8.3 items; `TransientStepFacts.Summary()` exists, print it);
    - the "generator check" has the label "Table 3", but it is a §7.2 verification by the meter of the generator
      through the internal coupler (CDN-A path not verified);
    - the manual-dips record has no "supply monitored to 2 % during the test" field.
11. An emissions run refers to its factor and limit tables by hash and does not keep them in the record (7.5.1
    "sufficient to repeat"). The emissions report has no release/dirty-tree banner. No record refers to the
    validation record (`caffeinated-selftest --validate`).

**B — robustness**
- A journal write that *hangs* on a dropped SMB session (it does not fail) holds the runner between points with RF
  on. Fix: journal to a local path, or a bounded queue on its own thread.
- Wall-clock deadlines in `MxeScanner` (fresh-trace wait), `Monitoring`, `MonitorSampler`: an NTP step during a
  scan stops it as "trace never written". Fix: `Stopwatch` for every elapsed-time decision.
- Three date conventions in one data folder: radiated/transient ids UTC, emissions folders local.
- `.tmp` files that a killed `DurableFile` write leaves in a record are hashed into the next manifest.
- Startup recovery reads the audit log with `Read()` (damaged lines dropped) and can log a torn
  `session.closed` a second time.
- Cal validity is judged at plan time. A readiness card that stays open across midnight permits one more run.
- The sort order and the "when" of the emissions Records tab are consistent (checked, no change).

**Owner decisions**
- N–PE surges: the 40 synchronised surges of the lab or the 5+5 unsynchronised step of the standard. The
  single-phase EFT synchronised to mains (§6.2.2 says asynchronous). These two are documented departures that the
  report does not print today. The seven EFT coupling steps (the standard names one) and the PE step on a
  Class II EUT.
- Dips on the IMU3000 or the NSG 3040. Ring wave. The clause numbers of CISPR 25 on the scope. If the line of R10
  includes Annex 9. If the ISO 11452-2 preset above 800 MHz is supplied pulse-modulated (ISO 11452-1 4.4)
  or states AM as the agreement of the plan. FCC "AVG" as linear or CISPR average. Which standards to buy (§1).
- Today the reviewer of a record is the operator with a different name (free text). Proposal: a role on the
  operators list, reviewer ≠ tester.

## 4. Verified correct this pass (so the next pass need not retrace)
Step ≤ 1 % and the stop frequency always included; dwell floors; E_T ≤ E_L / 1,8, P_T scaling, saturation check
exactly as 6.3.2 step 5 with the recorded override; UFA 75 % / all-five / +10 dB rules and the 0,5 m grid; cal
validity refused past its date; 60601-1-2 Table 4 and Table 9, CISPR 35 Table 1 presets match the EN texts;
61000-4-5 Table 1 levels, 5+/5− at the four angles, 45 s, coupling impedances; 61000-4-4 levels, 5/100 kHz,
burst timing; 61000-4-11 Tables 1/2 and §8.3.2 in the manual record; 15.33(b) ranges, 15.35(a)/(b) rules, QP
above 1 GHz refused, limits and factors interpolated linear in dB over log f, never extrapolated; every transient
exit path stops and reads back (now in the correct order); the close order record → audit → journal → anchor;
schema versions on every persisted type; no Dispatcher in Core/Data/Engine/Drivers; the manifest covers every
file; notes append-only and amendments numbered; the snapshot freezes template, setups, tables and profiles.

## 5. Needs the rack
The EFT counter unit. If `IMPEDANCE AUTO` selects the Table 4–6 elements for each path. The three-phase sync
reference for each pair. What `:SENSe:BANDwidth:VIDeo?` answers in SA mode after `EMC:STANdard CISPr`, and if the
MXE accepts the explicit VBW that the finals now set. The AM depth/rate of the SML03 within Table 2. The first real
emissions scan.
