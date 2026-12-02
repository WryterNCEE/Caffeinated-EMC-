# The engineer's day, inside the windows — 2026-10-27

This is the second half of `engineers-day-2026-10-27.md`. The review used the three tools as a test engineer does a day
of tests, with different set-ups. It looked for nuisances, blocks, delays and anything awkward. Then the pass cut the
text on every screen to the text that explains the program itself (never what an EMC engineer already knows). On the
emissions side, the pass renamed the "TDK's way" options for the process that they set. There were three read-only
reviews, one for each tool, on master ad566af. The fixes are in the commit that brings this file. No test on the rack
was done for any item in this document.

Method: the harness (`ui-audit.ps1`, 63 screens) went through the published screens again. The reviewer read the run
flows in the code (every prompt, pause, confirmation and halt). The 14 window-side nuisances of the first engineer's
day were the base.

## Fixed in this pass

### Radiated immunity
- **"EUT failed" during a run** (Shift+F8, adjacent to Mark): the program judges the current point Fail, in the same
  way as a FailPoint monitor channel judges it. Thus the threshold search starts when the template has one. Mark (F8)
  stays an observation. Each of the two gets the stamp of the frequency that was current at the key press, not that of
  the next point.
- **No position prompt for a segment change alone**: two bands on one setup and position do not now stop the sweep for
  a "Set position… confirm" that changes nothing. The log says `segment.next`. A change of position or of setup still
  asks.
- **Esc or the X on the position prompt asks "Stop the run?"** before it stops a long run. The button says Stop run.
- **The EUT-result dialog** shows only when an EUT has a name (Test details…).
- **At the next start, the program selects again the template that was selected last** (`LastRadiatedTemplateId` in
  ui.settings.json).
- **Remove a segment** from its card (×). The command was there, but nothing called it.
- **Calibrate**: the default table name includes the time (`CAL-yyyyMMdd-HHmm`). Thus a second calibration on the same
  day does not use the same name. The tab opens on a setup that has a field probe.
- **Station**: Settings → Station gives the name first. The Station ID of a setup has priority. Imported setups do not
  now leave every record "unconfigured".
- **Record rows** in the Review tab name the EUT.

### Radiated emissions
- **A real run with no EUT named opens Test details first.** If there is still no EUT name, the confirmation then says
  so.
- **One pause per final, not two**: when the operator clicks Measure after the maximisation, this says that the
  chamber is clear for the next move (the prompt says so). Thus the separate "Chamber clear?" that came after every
  final is removed. The question stays when a jog or Go to ran from the window during the pause. After the
  final-points choice, the question stays only if the operator jogged the positioner in that time. (The explicit
  question after the scan prompt of a manual scan stays: the operator set the antenna manually.)
- **Measure none** asks first when suggested points are over the limit (without them, the run is INCOMPLETE).
- **A plan line about a band opens the editor on that band.**
- **The start confirmation** is two lines, not five paragraphs. The alignment question is three short lines. The
  polarisation pause refers to maximisation only when the template does it.
- **The choice panel** is taller. Its hint wraps and does not cut the INCOMPLETE warning with an ellipsis.
- **STOP in the Positioner tab** says in its tooltip that during a run it stops the run. **Shift+F5** stops a run.
- Two "Folder" buttons are now "Templates folder" and "Record folder". The chips do not now print `mast 'Mast'`.
- **"TDK's way" renamed** for the process: the motion preset is **On the move, 1–4 m × full turn**. The scan preset is
  **Analyzer · max hold**. The scan type is **Analyzer (sweeps into max hold)**. The motion choice says "swept or
  analyzer bands". Tooltips keep "the lab's TDK programs' prescan" as provenance. The record wording that the driver
  writes ("in the analyzer (TDK's way)") did not change. Two core tests assert on it, and it is provenance on a
  record, not a setting.

### Conducted immunity (transients)
- **The generator-check question comes first**, before the confirmation of the run and before the program connects the
  generator. If the operator answers no, this does not now leave a cancelled record.
- **"EUT failed"** adjacent to Stop: the program stops the generator now, and the outcome of the run is
  `eut-fail-stopped` with the reason, not "cancelled".
- **The default of the step prompt is Start** (Enter starts; No stops the run and says so). Thus an accidental Enter
  cannot stop a 90-minute run incorrectly.
- **The EUT-result dialog** does not show for a run that fired nothing and was cancelled or refused.
- The Run confirmation gives a warning when no EUT has a name. Its last line is only the safety line.
- After a run, the banner says ENDED and the outcome. The program clears the "next surge" half of the position line.
  The banner of the simulated generator starts with SIMULATED.
- The template line shows steps and review state. The standards citation is its tooltip.
- Steps tab: the headers are Prompt, Picture, Settings. The Surges placeholder is below the header.

### Text cut, the rule applied
Text on screen explains the program (what a button does, where a file goes, what the program refuses or sends). The
clauses of the standards, the physics and the lab's unwritten knowledge are removed. The pass shortened or deleted
about 120 strings. They are in the three windows, the two template editors, the device editors, the glossary of
IMU3000 parameters, the notes of the presets, the manual-dips window, the test-details and EUT-result dialogs, the
station bar, the Guide card and the Help text.
Kept on purpose: every safety line (chamber clear, RF off, receiver input damage, the IMU3000's own STOP). Also kept
on purpose: the refusal messages and the warning messages of the plan that go into records (`EmissionsPlan`,
`SweepPlan`). On screen they already show as one short line with the full message in the tooltip. An auditor who reads
the record wants the clause.

## Left as found, and why

| Where | What | Why not now |
|---|---|---|
| Radiated | Pause / resume / start-from in a run | A design decision that has an effect on records (one record or two): the owner decides (first engineer's day). |
| Radiated | Band-major sweep order (all faces on band 1, then switch the amplifier) | A change of the plan builder with a template option. It is one day of design and tests. |
| Radiated | RF KILL while a prompt is open stops the run only after the operator answers the prompt | The prompt must close from the cancellation token. A change in the prompt window and in the runner's await is necessary. |
| Radiated | Readiness warnings show again every day (no budget, cal due, no harmonic record…) | "Acknowledge for today" must have a place in the session record. The owner decides what the operator can acknowledge. |
| Radiated | The Cal table box lists every table, not sorted. The Setups/Templates lists have no filter. There is no function to change the order of segments | A rework of the editor. The filter boxes are the next UX step. |
| Radiated | A camera channel with no ROI layout runs Inconclusive without a readiness warning. There is one global ROI file | Named ROI layouts for each template are necessary. |
| Radiated | Sweep Points has no EUT column. The Review tab shows nothing of a record that has no clips | A summary panel for a record: step 6 of the audit (records rows). |
| Emissions | Stop during a stepped scan waits for the scan | The driver must abort a scan (ABORt) and discard the trace: not tested on the rack. |
| Emissions | A receiver or positioner fault stops the run with no retry / resume | Same design question as the radiated resume. |
| Emissions | The operator cannot open records again in the chart. There is no comparison of two runs. The list has no EUT/template columns | Step 6 of the audit. |
| Emissions | The alignment question is Yes/No/Cancel with the meanings in the body | The dialog accepts only MessageBoxButton. A dialog with three buttons is a small new window. |
| Emissions | The Test details dialog is the dialog for immunity (performance criterion, supply) | An emissions variant of the dialog. A flag can hide the rows that are only for immunity. |
| Emissions | The Finals tab has no verdict / notes columns. The operator cannot copy or save the Log tab | Small, but each is a new column or a handler. To do after the suites are green on this pass. |
| Emissions | For template edits, the combos with 241/457 entries are necessary | A type-to-filter combo is the fix for all of them. |
| Transients | Import TEMA3000 cannot replace an existing template. The operator can click Mark reviewed and not open the template | Small; after this pass. |
| Transients | Manual dips: the operator types the kind as text. A refill removes added rows with no message | A combo column and a warning; after this pass. |
| Transients | Refusals before RUN:START write a record folder ("kept as evidence") | A records policy (the radiated window does the same by design): the owner decides. |
| All | The Device List is in the radiated window only | A shared window, or a Device List tab in each window: the cross-cutting list of the audit. |
| All | Reports are HTML only. There is no customer export | The owner decides the format. |

## Taken up on 2026-11-02 (from the table above)

- **Emissions, Finals tab**: a **Verdict** column (PASS / FAIL / no limit / not judged; the last one is for a reading
  that the receiver flagged) and a **Notes** column (the report of the receiver first, then the notes of the final).
  The program calculates the two columns from the data that the record already holds. `run.json` does not change.
- **Emissions and transients, Log (live)**: Ctrl+C copies the selected lines. The right-click menu copies or saves the
  full log as text (Save… opens on the folder of the last record). This is for the logs of the windows only. The log
  files of the records are as before.
- **Emissions template editor**: type-to-filter on the long lists: antenna factor, factor to add, scan limit, the limit
  of every final, mast and turntable. `FilterCombo` operates as follows: every typed word must be in the name, in any
  order and in any case. The list opens while you type. The arrow shows the full list again. Each combo filters its
  own view. Thus the other combos keep their names.
- **Transients, Import TEMA3000**: if a sequence has the name of a lab template, the program asks if it must replace
  the template or keep both. A replacement has the same template Id. Thus records and the audit log still point to
  it. The program marks the template for review again. **Mark reviewed…** lists the steps (settings and prompts, the
  first twelve) in its question.
- **Transients, Run**: the early generator-check question now reads the generator first if the window did not read it
  before (the left-as-found item of the fourth pass).
- **Manual dips**: the kind is a drop-down (dip / interruption), not typed text. The program keeps the rows that the
  operator added, below the rows of the standard, when the class or the frequency changes or when the operator clicks
  Fill from the standard.

## Open questions for the owner
- The chamber-clear rule: with this pass, Measure (after the maximisation) is the statement of the operator that the
  chamber is clear, because the operator clicks it at the PC. If the lab wants the explicit question again for every
  final, the change is one line in `EmissionsRunner` (the `MovedDuringPause` condition at the maximise pause).
- Must a refused or cancelled transient run leave a record folder at all?
- A resume for runs that halt (radiated and emissions): one record or two.
