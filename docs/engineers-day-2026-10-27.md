# The engineer's day — 2026-10-27

This review used Caffeinated EMC as a test engineer uses it, from the first start to the report, on three days. The days
were: a radiated-immunity day on the R&S rack, a radiated-emissions day on the MXE and the Sunol, and a
conducted-immunity day on the IMU3000. The subject is the workflow: what blocks the day, what causes a delay, and what
does the incorrect thing with no message. The quantity of text and the pictures are the subject of the other audit
(`ux-audit-2026-10-27.md`). This document does not repeat them.

Method: a UI Automation harness operated the published build on a copy of the bench data. The reviewer read the code
behind each step. `caffeinated-emissions plan` ran on all 60 of the lab's imported TDK set-ups. `caffeinated-selftest`
ran on the data copy. No test on the rack was done for any item in this document.

Tiers: **BLOCK** — the day stops unless a developer helps. **NUISANCE** — it costs time or causes an incorrect record
every day. **POLISH** — it is good to do, but it is not urgent.

## Fixed today (outside the windows; see the changelog)

- Refused TDK set-ups: 23 of the 60 named a table that the lab renamed after the import ("FCC Part 15 …" is now
  "FCC 15 …", "CISPR12 …" is "CISPR12_2007 …", the name of a cable now includes ", Input 2"). The plan now gives the
  nearest names. It compares the words of the names, not a shared prefix. Thus the refusal shows the answer for the
  editor's combo. `EmissionsPlan.Nearest`.
- An analyzer band that stayed at Sweep Time Auto (every TDK import) swept the band in about 10 ms. Only the run log
  said so. The plan says it before the run, and gives the Table 1 time to set.
- A witness probe that did not answer in the middle of a run (its TCP server was not available) stopped a radiated run
  as a bus fault. The witness probe is evidence, not the leveller. The run now continues without its readings and says
  so one time. The points without a reading say so.
- Automation and screen readers read the items of the template combo as "Caffeinated.Core.TestTemplate".

## Blockers

| | Where | What the engineer meets |
|---|---|---|
| BLOCK (I think) | EFT on the IMU3000 | The runner accepts only `s` as the EFT counter unit (`TransientRunner.cs:287, 505`, "assumed until captured"). If the generator gives `sec` or `min`, every EFT step stops on its first poll. Capture the unit on the rack before the lab books an EFT job. |
| BLOCK (I think) | Dips on the IMU3000 | There is no dips preset (`TransientPresets.cs:258`), no DIPS_AC glossary and no rule check. The engineer writes a dips template one parameter at a time, and the run still asks for the surge generator check. Today dips are the manual record of the NSG 3040. |
| BLOCK (day one) | Radiated, a 10 V/m template on an EMC32-imported cal | The program refuses it until Test → Linearity check passes (`SweepPlan.cs:739`). You can clear it in the app, but RF at test power is necessary one time. The message says so. |

## Nuisances the windows should fix (the window files are being reworked in another session today; not touched here)

1. **Run with a rejected plan does nothing that you can see.** The Run button stays enabled while the readiness box
   says "Not ready". If you click it, the status bar shows "Run state: plan rejected" and the program writes event-log
   lines. There is no dialog and no jump to the issue (`ViewModels.cs:1294`). Disable Run, or show the issues that
   block the run.
2. **A radiated run has no pause / resume / start-from.** Stop = cancelled. After a watchdog halt, an EUT reset or a
   bus fault at 2.9 GHz, the operator must expose every position again from the first point. This is the largest cost
   in time on a real day.
3. **A watchdog halt has no dialog.** It has only outcome text and event-log lines (`ViewModels.cs:1465`). Bus faults
   have a dialog.
4. **A crash of a background thread closes Caffeinated EMC with no dialog** (`App.xaml.cs:63`). The program sends RF OFF
   and writes caffeinated-crash.log. Then the window goes out of view with no message. Show the crash before the
   process stops.
5. **The default for Emissions final points is Manual with no point ticked.** Thus for every run it is necessary to
   use Auto-select + Measure, or to press Space for each point (`EmissionsViewModel.cs:397`). Make the ticked list the
   default.
6. **There is no "more finals" after the verdict.** INCOMPLETE says "raise Max peaks and run again", and that is a full
   prescan. The "measure more?" round is in the program, but it is off by default (`EmissionsViewModel.cs:1519`).
7. **The Device List is in the Radiated window only** (`MainWindow.xaml:1026`). The program refuses a transients day
   when it connects, until the IMU3000 and the CDN are in the Device List. The Transients window has no path to the
   Device List. Camera ROIs also come from the Rehearse tab of the Radiated window.
8. The program asks **"No generator check today?"** for EFT templates with the Table 3 wording for surge
   (`TransientsRunViewModel.cs:514`).
9. **The Windows login becomes the operator on the record with no message** when the box is empty
   (`ViewModels.cs:907`). No readiness line says so. Each PC has its own operators (`ui.settings.json`).
10. **There is no "test connection" for each device.** The operator first finds an instrument that is off when the
    operator clicks Run. Each refused start writes a record folder ("refused-by-safety") (`PlaybackRunner.cs:695`).
11. **Refusals name the band, not the field**, in the emissions editor (`EmissionsTemplateWindow.xaml:136`). The limit
    combo has 457 entries and no filter. The factor combo has 273 entries.
12. **A manual-dips record gets the time of entry as its time stamp**, not the time of the test (`ManualDips.cs:115`).
13. **Reports are HTML only.** The customer PDF is a print from the browser. There is no "export for the customer"
    (report + manifest in one folder or zip). There is no comparison of two emissions runs and no second measurement
    of one final.
14. **Emissions buttons have no automation names** (the glyph-first Run/Stop). Screen readers and harnesses cannot
    click them. They can click the buttons of the radiated window.

## Set-up chores that are files, not screens

The uncertainty budgets are files (`CaffeinatedData\Uncertainty\*.json`): copy an example and edit it. The validity of a
calibration method is 365 days in every preset, and a JSON edit changes it. The equipment register has no editor
(`caffeinated-emissions paths --init`). CAFFEINATED_DATA for a shared folder is an environment variable for each
Windows account. Each chore is necessary only one time for each station. But all four are necessary for the first
accredited run on a new PC, and the app only points to them.

## Found sound

The review found these items correct: start-up and the data lock (the program ignores a stale lock, and tells a second
PC who holds the lock), the surge confirmation flow and its read-backs, the behaviour of transients when the
connection is lost (stop, then PULSE KILL on a new session), the chamber-clear confirmations and the motion
confirmations, Stop (it keeps the record), the order in which a record closes (record, journal, audit, anchor),
verification (`--verify` on the data copy: 4 verified, 4 pre-manifest), the bus-fault wording for an incorrect VISA
address, DPI and the position of windows, and the public export.

## Open questions for the owner

- The EFT counter unit of the IMU3000, read on the rack (if it is not `s`, there is one line to change).
- Does the lab want dips on the IMU3000 at all, or does the NSG 3040 stay the dips path?
- Calibration validity: the presets say 365 days. The standards say nothing. We recommend that the lab's QMS sets it.
- A resume for radiated runs: from the last completed position, or from a selected frequency. This is a design
  decision that has an effect on records (one record or two).
