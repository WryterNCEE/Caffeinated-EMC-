# Conducted emissions — the engineer's desk pass (2026-11-05)

The conducted-emissions module was built earlier the same day (`docs/conducted-emissions.md` §7: the LISN lines on
the EMI application of the MXE, the twin, the window, the records). It was reviewed in the same way as radiated
emissions in October and November (`engineers-day-2026-10-27.md`, `fourth-pass-2026-10-28.md`,
`fifth-pass-2026-11-02.md`). Six reviews ran in parallel, each with its own lens. Each finding was checked in the
code or the source before it was kept. The findings that could be fixed were fixed, with a twin test. Nothing here
touched the real receiver. The lab share was read and never written.

The lenses: (1) the clauses of the standards that the module cites, read in the lab's standards library
(clauses cited, nothing copied); (2) each SCPI command of `MxeConducted` against the EMI receiver reference
N6141-90001, the receiver's own `:SYST:HELP:HEAD?` list and all 34 logs of the lab's suite (the reference is the
2015 PDF; the page numbers in the driver are those of the 2014 edition, as `MxeScanner` cites them, and the driver
now says so); (3) the record, report, manifest and audit line against ISO/IEC 17025, and the older kinds under
`caffeinated-selftest --verify`; (4) the exit paths of the runner, cancellation, errors during a run, and culture;
(5) the window, operated live by UI Automation on an empty scratch data folder with the simulated bench, from the
front door to the report; (6) the numbers of the module against the results of the suite on the share. Lens 6 used
the same `.lim` and `.clf` files (SHA-256 identical), 48 finals and 106,144 trace points of four October runs, and
the verdict of the suite on all 30.

The tiers are the same as before: **BLOCK** — the day stops, or a record is incorrect; **NUISANCE** — the item
costs time or puts an incorrect line in a record; **POLISH** — the change is useful. "Rack" marks the items that
only the receiver can settle.

## 1. What the numbers say

The arithmetic is the arithmetic of the suite. With the same tables, each final of the four runs reproduces the
corrected level, limit and margin of the suite to 0.0005 dB (the suite's own rounding). Each point of eight traces
agrees to 0.00 dB at two decimals. The interpolation (linear in dB over log frequency) and the step rule (the lower
value at the step of a limit, the larger at the step of a correction) agree with the README of the suite. The
`.clf` sign is correct (each LISN, limiter and cable table is added; the limiter's 10.2–10.8 dB, the LISN's
0.1–0.2, the cable's 0.2–0.5). The earlier doc had a concern about the `.lsn` kind. That kind does not exist in the
lab's files.

Two rules are different. The two are the owner's decision, not the decision of the software (rule 3):

- **The prescan verdict.** The suite passes a line on its finals when the peak trace is below the quasi-peak line
  and the average trace is below the average line. This module judges the *peak* trace against the *lowest* limit
  at each frequency (usually the limit of the average line). It makes each stretch above that limit with no final
  INCOMPLETE. This is the stricter reading of ANSI C63.4-2014 4.2.4.1 (a peak reading passes only below *the*
  limit), and it is never a widened margin.
  The rule was replayed on all 30 October runs of the suite: 27 agree. 3 runs that the suite passed
  (`EUT1 - 120V_60Hz - L1` of 10-27, `120V_60Hz - L1` and `L1_2` of 10-28) are INCOMPLETE here. They have
  28 to 32 stretches of the peak trace above the average line with no final within 90 kHz, and the average trace is
  below the line at all frequencies. The record now says which limit each uncovered stretch is above. (Before, it
  printed the quasi-peak limit under a heading that said "over the limit".) Thus the reader sees that it is the
  average line. The method decision of the lab is this: can the average *trace* replace the average *final* at
  those frequencies? The rule of the module stays until the owner decides.
- **Which six peaks.** The suite puts its six peaks for each range approximately five per cent of the frequency
  apart and never takes fewer than six. The spacing of this module is ten resolution bandwidths (90 kHz at 9 kHz).
  Its 6 dB excursion rule removed so much band-edge ripple that one of the lab's runs would have got one suggestion
  and not six. The count is fixed: the module fills a range up to its Max peaks with the next local maxima nearest
  the limit, without the excursion rule, at the same spacing. The spacing stays the template's (`PeakSpacingHz`,
  0 = ten RBW). The percentage rule of the suite cannot be reproduced from its builds (the Python is a bundle). It
  is a selection for the preset, and the owner makes it.

## 2. Fixed on this pass (twin only)

**Standards and clauses** (lens 1; the clause headings were read in C63.4-2014, 47 CFR, CISPR 16-1-1, 16-2-1
ed. 1.1, 16-4-2 ed. 1, CISPR 32. The current EN copies of 16-2-1 and 16-4-2 are FileOpen-locked. ANSI C63.4-2014
*is* on the share, under `IEEE\C63.4\`, contrary to the fifth pass)

- **BLOCK** "ANSI C63.4 8.3.2" was cited in record text, the plan and the report as the peak-passes rule. But 8.3.2
  is *Final radiated emission measurements*. The rule is 4.2.3 and 4.2.4.1 (with 11.8.3 for two detectors, two
  limits; 47 CFR 15.35(a); CISPR 16-2-1 7.2.1). Each citation was changed. The behaviour already agreed with the
  clauses.
- **BLOCK** The FCC presets cited "47 CFR 15.207(a) Class A/B". 15.207(a) has one table and no classes. The classes
  are 15.107(b) (Class A) and 15.107(a) (Class B, numerically the 15.207(a) line, for digital devices). The presets
  were renamed and cited again. The file names of the lab's limit lines did not change.
- **BLOCK** The uncertainty sentence gave CISPR 16-4-2 as support for "reported, never used to decide". 4.1 of
  16-4-2 says the opposite when the lab's U exceeds U_cispr. Now the sentence says: not used to decide, per
  C63.4-2014 10.2.8.2 and CISPR 32 clause 11. A test run to 16-4-2 compares the lab's figure first, and the report
  says that this comparison is not done here.
- "Six highest" cited 10.2.8.4 (radiated). 10.2.8.3 is the conducted clause. "CISPR 16-2-3 6.5.3 / 8.4" (radiated
  part) → the same clauses of CISPR 16-2-1. The quasi-peak dwell warning now cites 16-2-1 6.5.1 / B.7 and 16-1-1
  Table 1.
- A resolution bandwidth *narrower* than the bandwidth of the band (CISPR 16-1-1) now gets a refusal, not a
  warning. The peak-pass shortcut is valid only at the specified bandwidth or wider (4.2.4.1; 15.35(a)). A wider
  bandwidth stays a warning on the record.
- One line only, or lines without the neutral, gets a warning (C63.4-2014 7.3.4; CISPR 32 C.3.5: every
  current-carrying conductor).
- The Preliminary banner said that the test was not "on the lab's scope yet". But conducted emissions *is* a scope
  line. The banner now says that the measurement of this program is not validated and that nothing from it is
  issued under the accreditation (report, report-block catalogue, help, records doc).

**SCPI and the twin** (lens 2)

- **BLOCK** The Single of the meters (`:INITiate:CONTinuous OFF`) was sent *before* the Stop key. The receiver
  refuses it with −221 while a scan sequence is in progress (2015 edition p.646). Thus a receiver that was found in
  a scan (the continuous scan of the preset, a front-panel Start) stopped the run before the stop was sent. Now the
  driver uses the rack-proven order of `MxeScanner`: scan Single, Stop, wait, then the Single of the meters. Twin
  test with a scan in progress at start.
- **BLOCK** The stepped (DISCrete) fallback never set the step rule. If the front panel left "Log % of Freq", the
  points are geometric and `Grid` would put them at incorrect frequencies. Now the driver sends `:STEP:AUTO ON` and
  `:RULes PRBW` for each range and reads them back. The two commands are in the receiver's own list, and the
  fallback of the suite sent STEP:AUTO ON. Twin test.
- **BLOCK (half)** Measure at Marker measures all three final detectors at the same time and answers four values.
  The run set only the two detectors that it asked for. Thus the third detector ran with the settings that the
  front panel left (EMI average at preset, any dwell up to 60 s), in a timeout calculated for two. Now the driver
  sets the unused detectors to OFF for the finals. It reads the operator's three detectors and dwells first — "not
  affected by a Mode Preset" — and Release restores them. A detector that is off answers −999.0 dBm. In dBµV
  (−892), this value was *above* the no-data level of the driver (−893). The no-reading test is now: any value
  under −800. Twin: an OFF detector answers −999.
- The driver now reads the Questionable Integrity *condition* register together with the event register. The event
  latches only a 0→1 transition. Thus an overload that was already present before the pre-read would not show. The
  record says this.
- The driver reads back that the update of trace 2 is ON. (Before, an old average trace of the correct length
  passed as the trace of this scan.)
- Release says what it leaves: the EMI application, the scan table, scan type, detectors and unit of the run, and
  the last scan on the screen (Mode Preset restores the table).
- The "40,001 points" message cited a manual page. The number is the observation on the rack of 2026-10-21 (the
  manual's own ceiling is 4,000,001), and the message says so.
- The twin is now nearer to the real answers: `*OPT?` in quotes; `TIME:AUTO OFF` accepted on a discrete range (the
  second MXE accepted it, 2026-10-29); the step rule and step auto for each range.
- The time-domain estimate said "a thousand points per dwell". The 2026-10-30 scan says approximately a hundred
  (13,268 × 0.1 / 100 ≈ 13 s against 13.7 s measured). The plan pane and the timeout were corrected (the timeout
  was safe before).

**Records and auditability** (lens 3; verified end to end on a scratch data folder. A conducted record, two
rehearsals of one run, a refused run, and a radiated, a transient and an emissions record were all `[ OK ]` under
`caffeinated-selftest --verify`. A tampered CSV was `[FAIL]`. The archive and the amendment were as the doc says)

- **BLOCK** There was no write-ahead journal. A crash or a Windows session end during a run lost each line scanned
  and each final measured, with no record and no audit line. `ConductedJournal` now writes the record's own files
  (conducted.json, the CSVs, finals.csv) again into `Results\Conducted\<id>.conducted-journal\`. It does this at
  each line prompt, after the scan of each line and after each final, on the run's own thread. At the next start,
  `SessionClose.RecoverAtStartup` makes a record from a journal that has no record: outcome RECOVERED, closed
  "session.recovered", with a warning that the receiver was never put back to its initial state. If a journal is
  adjacent to a written record, the journal is removed and the record is not changed. The record walker ignores
  journal folders. Test: a run cut after one line is rebuilt, verified and anchored; a second start finds nothing.
- **BLOCK** The record's own `report.html` — a hashed, anchored file — printed the point count through the current
  culture ("13.268" under de-DE, observed), and also some dates. `ConductedReport.Html`, `Save` and the journal
  write now run in the invariant culture on any thread that calls them, and each interpolation names the culture.
  Test under de-DE.
- `finals.csv` wrote "pass" for a final that the receiver voided (Pass was tested before Integrity). Now it writes
  "void (decides nothing)", in the order of the verdict. Test.
- The verdict of a line ignored a selected final that was not measured. Thus "L1 PASS · N PASS" could show above a
  run that was INCOMPLETE for that reason. Both count it now. Test.
- The uncovered table of the report printed the quasi-peak limit for a stretch judged against the average line
  (§1). The uncovered point now has the limit that it is above, and the heading and progress line name it.
- A "Decision" line in the methods block gives the rule applied (17025 7.8.6.1). The sibling branch
  `feat/report-records` brings `DecisionRule` as data for the other kinds. The conducted side will take it when
  that branch is merged.
- Derived values (`SpanText`, `CisprBand`, `EstimatedPoints`, `EnabledRanges`, `LinesText`, the verdicts) were
  serialised into the template file and the copy in the record. They are `[JsonIgnore]` now, as those of
  `EmissionsRun` are.
- The CSV columns and the folder-name-as-id convention are now written in `records-and-auditability.md`.

**Runner** (lens 4; 24 conducted tests green, and again under de-DE, before any change)

- Nothing radiates, and each exit already went through Release, which never throws. This was verified path by
  path.
- The window now catches a failure outside the runner (the resolve of the plan, the operator link). Before, it was
  an unhandled exception from the async command. That left the window "running" with no record.

**The window** (lens 5; operated live at 125 % DPI, dark theme, from an empty folder: Import TDK…, Edit on the Class A
example, the editor, Reload, Run with the LISN prompts, Stop at the N prompt, Ctrl+C gating, a full PASS run, chart
hover, Finals, Log, Records, ⋯, Note…, Report…, the layout editor's live preview, Check receiver, F1, Test details…,
Settings → Reports, the Review tab's Verify)

- **BLOCK** The template editor could not name a factor. The type-to-filter combo in the Factors rows (and in the
  limit rows of the finals) took the *first* item of the list as its own when it opened, and wrote it into the row.
  The result: three factors all "CE Cable Brown (008)", and the quasi-peak final judged against the alphabetically
  first limit line, saved in that condition. Each preset ships with no factors, and the plan refuses a run without
  a factor. Thus Run could never be enabled from the window. The cause is in `FilterCombo`: a Selector follows the
  current item of a collection view, and the current item of the view was its first item. The fix clears the
  current item of the view and tells the combo to keep its own selection. This also repairs the finals row of the
  Emissions editor, which has the same pattern. *This one line is outside the conducted files. It is the only edit
  of that type.*
- The editor opened on the first range, the 9–150 kHz range that is kept off (two empty limit boxes, no finals).
  Now it opens on the first scanned range.

## 3. Left as found — the owner's, or the rack's

| Tier | Where | What |
|---|---|---|
| Owner | the prescan verdict | §1: the peak trace against the average line (3 of 30 October passes become INCOMPLETE here). Keep the stricter rule, or judge the average trace against the average line as the suite does. In the two cases, this is a method decision to record. |
| Owner | the six peaks | §1: the suite's ~5 % spacing against the template's ten RBW; the preset's numbers. |
| Owner | the LISN in the record | `EmissionsFactorKind` has no LISN or limiter kind: the record lists them as "CableLoss" (correct sign, incorrect name). The addition of the kinds changes the importer and the radiated factor code — item 2 of §5 of the earlier doc, still open. We recommend that the record also contains the type and nominal impedance of the LISN (50 Ω ‖ 50 µH, C63.4-2014 4.3; CISPR 16-2-1 7.3) and the arrangement (40 cm from the plane). Today these are `RunDetails` text. |
| Owner | the 10 dB pad | CISPR 16-1-2 4.1 puts a 10 dB attenuator in or adjacent to the AN and *includes it in the voltage division factor*. If the lab's LISN `.clf` was swept with that pad and the 10 dB of the limiter is also a factor, the chain counts it two times. The duplicate check of the plan cannot see this. Settle this against the calibration certificate of the LISN. |
| Owner | the uncertainty | the two presets leave `UncertaintyDb` empty. Thus each report says "not stated" in red until the lab types its figure for each range. |
| Owner | `ChooseFinals` | the runner lets the operator keep, remove or add final points (CISPR 16-2-1 8.4). The window does not offer this (always automatic). The emissions window has the panel. |
| Owner | the operator | the Windows login, with no message, when none is selected (engineer's day item 9, again). |
| Rack | bit 3 on the second MXE | the A.27.02 unit answered 4104 (bit 12 + bit 3, Uncalibrated summary) after each stepped scan. The driver would void each scan on it. The sub-register gives the cause only on the rack. Bit 4 (16) as Input Overload comes from the X-Series messages manual, which is not on disk: unverified. |
| Rack | `:SENSe:FSCan:SCAN:ABORt` | the Stop key by remote, sent on the rack by the radiated driver only; the suite sent `:ABORt`. It is not known if it stops a Measure at Marker in progress (which holds the bus for its dwells). A Stop during a final waits for the final. |
| Rack | the RF input | the suite set only the port of the range; the driver also sets the global `:SENSe:FEED:RF:PORT`. The text of the manual does not say which one Measure at Marker uses. No log contains a query of these. Thus the reply forms of `FEED:RF:PORT?`, `STATe?`, `SEQuence?`, `FINal:DETector?` and the other read-back items are the guess of the twin until the first run. In that run, an unexpected reply throws before a scan. |
| Rack | the first scan's proof | `MarkTrace` cannot mark an empty trace (a receiver with no scan yet). Thus the first scan after a preset has no mark to prove that the trace is from this scan. The fix is to write a mark at the point count of the table, if the receiver accepts it. |
| Nuisance | window | Enter in "Factor to add" does not add (the combo takes it); the template combo overlaps Edit/Duplicate/New under ~1330 DIP; the facts of Check receiver are below the visible area; the automation names of chips, plan lines, rows and choices are record `ToString`s (the 10-27 fix for `TestTemplate` was not applied here); the window has no path to the equipment register; the Explorer's "Conducted Emissions Templates (0) / Results (0)" counts show in the radiated window; the method statement is filed as the first Warning of each record; the Limit column of the Finals grid and the hover readout have no dBµV; the station bar calls the transients window "Immunity" where the others say "Conducted". |
| Nuisance | records | the id of the record is its folder name (as in emissions), not the GUID inside; after a reload, `Peaks` do not match the `final` column of the CSV by exact Hz (1 Hz rounding); the "Taken" time of each line now has its offset, but the folder stamp is local time where the ids of the other kinds are UTC; the page numbers, end mark and "results relate only to the item tested" of 7.8.2.1 are absent for each kind (fifth pass A7). |
| Nuisance | runner | after a dead bus, Release sends each restore through the bus ladder (minutes); the ladder tries a Measure at Marker that times out one more time — a second full final. |
| Polish | driver | `LimitLine.NoLimitDb` is 500 where the doc says that TDK writes 1000 (the effect is the same); the scan type is one setting for the full measurement, written for each range (harmless, the receiver's list spells it in this way); `:SENSe:FREQuency:STARt/STOP` sent as the suite did, uncited. |

## 4. How it was checked

`dotnet build Caffeinated.sln -c Debug` was clean. `Caffeinated.Tests` and `Caffeinated.App.Tests` ran one after the
other, then the two again with `CAFFEINATED_TEST_CULTURE=de-DE`: 1159 and 175 passed, each time. The conducted
tests were 23 + 1 before this pass and are 29 after it: a scan in progress at start, the step rule of the stepped
fallback, the unused final detector off and restored, a narrower bandwidth refused, a warning for one line, a
trailing space in the name of a limit, the limit of the uncovered point, the verdict of a line with a final not
measured, never fewer than Max peaks, the record page under de-DE, a voided final in finals.csv, and the recovery
of the journal. The harness of lens 6 and the comparison tables for each run, the screenshots and UI Automation
scripts of lens 5, and the text extracts of lens 1 are in the scratch folder of the session, not in the repo.
