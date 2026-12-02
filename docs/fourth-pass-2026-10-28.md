# Fourth desk pass — 2026-10-28

A review of the newest code, which had the fewest reviews. It covered the four UX commits of 10-27
(510c3eb…ad566af: glyphs, the IssueLine, Hint tooltips, pictures). It covered the window pass of 10-27 in its
uncommitted state in the tree (`engineers-day-windows-
2026-10-27.md`), and the Ctrl+C binding that was added that morning. There were three read-only reviews:
correctness of the run flow, correctness of the WPF binding/XAML, and safety and record integrity of the text
cuts. Each finding was verified in the code before a fix. No item here was tried on the rack.

## Fixed

### Radiated
- **"EUT failed" drove a threshold search that could not see the operator.** `PlaybackRunner` entered the search on
  `eut == Fail` and judged every step with the monitors only. With no monitors (`NotMonitored`) or monitors that saw
  nothing (`Ok`), the first step read "recovered", and a `threshold.found` 1 dB under the test level went into the
  record. Now only a failure that the monitors saw starts the search. A mark from an operator records the point
  Fail at test level and logs `threshold.skipped` with the reason.
- `point.fail` said "EUT monitor failure (FailPoint policy)" for a mark from an operator. It now names whose
  failure it was.
- A mark was stamped with the current point but applied to the point whose dwell-end dequeued it. If the operator
  pressed it during the search of point i, its generator poll or the prompt before i+1, it failed i+1. A Fail mark
  now fails only the point that it is stamped with. Other marks get the note "after that point was judged; its
  record stands". `_inFlight` is set at RF-on, after the position prompt. Thus a mark during the prompt belongs to
  the point before. Marks after the last point and at the end of the run were printed as a raw tuple. They are
  destructured, with their stamp.
- Help: EUT failed described; "Cancel stops the run" → Stop run / Esc ask first.

### All three windows
- **Ctrl+C fired from any list.** Only TextBoxBase and DataGrid claim ApplicationCommands.Copy. A ListView, ListBox
  or TreeView does not. Thus an operator who selected an event-log line to copy it stopped the run. `StopKey.Bind`
  handles PreviewKeyDown and stops only when the focus is not in a text box, list, tree, grid or combo. Shift+F5
  stops in all three windows.
- The dialogs of the app ignore an Enter that is a key repeat or that arrives less than 300 ms after the dialog
  shows. The reason: the transient step prompt now defaults to Start, and an Enter held from the run confirmation
  must not fire step 1.

### Emissions
- The "over the limit" count of Measure none used `EmissionsPoint.MarginDb`. That is the scan limit alone (and null
  with no scan limit named). But the INCOMPLETE rule of the run uses the lowest limit of the chain (`Lowest`).
  `FinalCandidates` now has `OverLimit`, computed by the same rule.
- `_movedDuringPause` was set by Nudge and Go to but not by the held jog. It is set in `MoveAsync` (one place) and
  reset at run start. The choice panel and Measure all say that they, like Measure, stand for the chamber-clear
  answer. (The ask after the final-points choice can never be "only if jogged": the jog controls are disabled
  during the choice. Refer to the owner question.)
- The start confirmation keeps "CHANGES the receiver's settings" (EmissionsWindowTests:141 asserts on it). The
  alignment question says what No costs ("measures as it is, unaligned"). A phrase that was in the zoom tooltip
  two times was removed.

### Transients
- `_operatorEutFail` was reset only in RunAsync: a generator check after an EUT-failed test, stopped, became
  `eut-fail-stopped`. It is reset in `RunCoreAsync`. EUT failed is enabled for a test only (`_isCheck`).
- EUT failed + a stop that was not read back wrote no `eut.fail.operator` event at all (the remap required outcome
  "cancelled"). The event is written each time the operator pressed it. The outcome gets a new name only from
  "cancelled". `stop-unconfirmed` is the more serious fact and stays.
- `_rulesWaived` was set before the generator-check question and the run confirmation, and was cleared only in
  `RunCoreAsync`. Thus a declined run gave the open points of the previous template to the record of the next run.
  It is cleared on every early return and for a check.
- The step prompt says "Start this step — the generator fires?". `EutFailCommand` was assigned twice. The
  `TemplateReview` of the check keeps "(IEC 61000-4-5 Table 3)" (a record field).

### Station, pictures, text
- `RefreshStation` took Settings first. The Settings caption, its hint, the hint of the station bar and the
  write-up all say that the station of a radiated setup comes first. The code follows them. (A PC with both set
  named different stations on its radiated and transient records.)
- `ReadinessItem.Shorten` cut every line at " — ". That put "the receiver input must see no more than 200 mV DC"
  and "could damage the receiver input" into the tooltip only. A clause with a number and unit, or "damage"/"must",
  stays on the line.
- Turntable dial: the label-collision test was inverted (`< 170` on the signed angular difference). Thus 0° and
  359° overprinted and 180°/270° were dropped. `CorrectionChainControl` drew a negative-width Rect for a long
  chain in a narrow pane (an exception in OnRender stops the window). The width is clamped.
- Manual dips: the findings in the record keep the clause ("fewer than the three §8.3.2 asks for", "under the 10 s
  minimum of §8.3.2", "outside the ±5 % Table 4 allows"). The U_T and Supply tooltips say what the value is and
  where it is read. The constant-power refusal says how to clear it (the deleted sentence was the only hint).
- Help: Record folder, Ctrl+C beside "right-click to copy", the chamber-clear rule at a maximise pause, EUT failed
  on both windows.

## Left as found
| Where | What | Why |
|---|---|---|
| Emissions | After a manual final-points choice, the chamber-clear ask returns only if the positioner moved during the choice. It cannot move then (the jog controls are disabled during the choice). The old unconditional ask there was removed. | The rule of the write-up (a button pressed at the PC stands for "chamber clear") is applied consistently, and the panel now says so. The owner decides if that rule is correct for the lab: one line in `EmissionsRunner` (`marked.Paused = true` after any manual choice) restores the ask. |
| Transients | The early generator-check question is asked only after a status Read (`_status.Reachable` with a serial). A generator that was not read still gets the late ask after connect, with the cancelled record that the write-up says is gone. | The fix is a Read before the ask when `_status` is null. It was left for the next pass with its test. |
| Radiated | A Fail mark pressed during the threshold search of point i is noted, not applied to i (already recorded). | To open a recorded point again is a change of the record model. |
| Pictures | `Picture.P()` freezes the pen and with it the shared theme brush. | No effect today (the theme swaps whole dictionaries). But a `brush.Color =` on a token would throw. Clone before the freeze when the pictures are changed next. |
| Editor | The footer issue lines of the emissions editor have no Go link to the band that they name (those of the Plan pane do). | A design gap, not a bug. |
| Nits | `VideoViewModels` raises two glyph properties twice per toggle; the tooltip of the readiness counters is only over the numbers; `ImuGlossary` IMPEDANCE lost the 2 Ω / 12 Ω meanings. | Cosmetic. |

## Verified
Caffeinated.Tests 1102 (three new `FourthPassTests`), Caffeinated.App.Tests 145. The App suite had hung since the
window pass. Its new "Measure none?" question waited on a test with a `Confirm` that defaults to no. (The
`dotnet test` of 2026-10-27 21:10 never returned and held the DLLs until it was ended.) The pass found the cause of
two more of its test failures. In the first, the emissions start dereferenced `_main` without a main view model (a
headless test or tool). The second was the SIMULATED prefix on the transients banner. The two are fixed.

## Open questions for the owner
- The chamber-clear rule at a maximise pause and after the final-points choice (above).
- `stop-unconfirmed` with EUT failed: the outcome stays `stop-unconfirmed` and the reason is an event. Must the
  halt reason also name the EUT failure?
