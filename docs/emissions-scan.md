# Radiated-emissions scans with caffeinated-emissions (preliminary)

`caffeinated-emissions` does a radiated-emissions scan on the lab's Keysight N9038A MXE. The scan has three parts: a
peak prescan for each band and polarisation, a selection of peaks against the limit, and final measurements
(quasi-peak, CISPR average) at each selected peak.
The program uses the antenna factors, cable losses, preamp gains and limit lines that `caffeinated-import --tdk`
imported from TDK Emissions Lab. It writes a record with a report.

**Preliminary.** Nothing in this document is validated, and nothing is on the lab's scope of accreditation. Each
report says this. TDK Emissions Lab stays the tool for test reports until this program is compared with it on real
EUTs and comb-generator checks, and is validated.

[emissions-tdk-import.md](emissions-tdk-import.md) tells how the program reads the factors and limits. It also
gives the checks against TDK's own numbers.

## In the app: the Emissions window

The **Radiated emissions** tile on the front door of Caffeinated EMC (or `caffeinated.exe --emissions`) does the same
scan as the command line below. It uses the same `EmissionsRunner`:

- **Receiver**: select *Simulated MXE* or *MXE (VISA address)*. *Simulated MXE* is a rehearsal with emissions at
  known margins, and one emission is above the limit. For *MXE (VISA address)*, an IP address alone becomes
  `visa://TCPIP0::<ip>::inst0::INSTR`. **Check receiver** is the read-only `check`.
- **Find instruments…** (the top bar, and the Positioner tab):
  - It lists each instrument that VISA can reach. It asks each instrument for its identity only.
  - It suggests the receiver (the MXE), the masts and the turntable. The identity of a Sunol channel tells what
    the channel moves: the lab's controller answers `SC,110V,A,06` on the turntable (A, azimuth) and
    `SC,110V,L,09` on the two masts (L, lift). If the letter is absent, TDK's GPIB 22 and 9 decide. If they do not
    decide, the channel that answers `P?` decides.
  - **Use these** writes the three addresses into their boxes.
- **Positioner** tab: select *Simulated SC99V* or *SC99V (GPIB)* with the addresses of the tower and the turntable.
  Start with TDK's GPIB 22 and 9. A number alone is a GPIB address.
  - **Check positioner** is the read-only `check --positioner`. For each channel, it gives the position,
    polarisation, motion, soft limits, set-up and events. If TDK is open, it asks first.
  - **Manual jog**, with an operator at the controls:
    - Mast **▲ Up / ▼ Down** and turntable **⟲ CCW / ⟳ CW**: hold the button to move, and release it to stop. One
      click moves one step (cm or °).
    - **Go to** moves to a height (m) or an angle (°). **H / V** turns the antenna.
    - **STOP** (or Esc in the tab) stops the move in progress. If no move is in progress, it also sends `ST` to
      the two channels.
  - Before the first move on the real controller, the program asks if the chamber is clear and if TDK is closed.
  - Each move is a bounded `GOTO` through `Sc99vMover`, with all its checks: the positioner limits of the selected
    template (the mast always in 1–4 m), the soft limits of the controller, continuous rotation off, and no move
    already in progress.
    - A held button sends `GOTO` to the end of the permitted range in that direction. When you release the button
      (or go out of the window), the program sends `ST` and reads back the stop.
    - The program never sends `UP`/`DN`/`CW`/`CC`. Those commands continue to the soft limit of the controller.
      Thus, after a lost connection or a release that the program did not see, the positioner would continue to
      move. In the worst case, a bounded `GOTO` stops at the edge of the range.
  - If the template has no turntable range, the turntable jogs in the soft limits of the controller.
  - If you close the window, the program first stops a move. A run moves the mast and turntable itself only
    through the prescan positions of its template ([below](#the-moving-prescan)), and it asks first. During such a
    run, **STOP** (or Esc) stops the move and stops the run.
- **Template**: the lab's own templates (`CaffeinatedData\Templates\*.emissions.json`) come first, then the shipped
  examples. **Edit** opens the template editor. On an example, the editor saves a copy as the lab's own, and the
  example never changes. **New…** starts from one 30 MHz–1 GHz band. While you type, the editor does a check of
  the plan against the tables in CaffeinatedData. The audit log records each save. **Import TDK…** is
  `caffeinated-import --tdk` on a folder that you select.
- **Plan** pane: it shows each band (points, dwell, finals) and each table that the template names (✔ found,
  ✖ missing, with the frequencies that the table covers). For a signal path, it also shows the date and validity of
  the calibration and the equipment of the path. It shows the problems and warnings of the plan. **Run** stays off
  until there are no problems.
- **Template** (the run strip): the picker lists the lab's own templates first, then the shipped examples (with a
  badge). Each template has a line that tells what it is: the standard, the bands, and how the run does the prescan.
  Below the picker, **chips** tell what the selected template does: if a run can start (green *ready*, amber with
  warnings, red with the problems that the Plan pane lists), the standard, the polarisations, each band with its
  scan (*analyzer, 5 sweeps*; *stepped, 1 ms*), the finals, the motion (*on the move: mast 1, 2, 3, 4 m ×
  turntable 0, 359°, max hold*) and the names of the station's mast and turntable. **Edit** opens the template in
  the editor (the editor changes an example as a copy, and saves the copy as the lab's own). **Duplicate** makes a
  copy with a new name (the quick procedure to make a variant). **New** makes a blank template.
- **The editor** has cards. One card has the name and standard of the template. The **bands** card lists each band
  with its RBW, step, points, scan and finals. The run scans the bands in that sequence for each polarisation before
  any final. The **Antenna, mast and turntable** card has a sentence that tells what the run will do with them, and
  three presets: *TDK's way* (on the move through 1, 2, 3, 4 m × 0–359° in max hold, with each stepped band changed
  to an analyzer band), *Table 4 heights* and *By hand*. The heights and angles are chips (each half metre of
  1–4 m, each 45° and 359) that you click on and off. A + box adds a value that is not in the chips. The station's
  names and the limits are below an expander. The selected band is on **two tabs** (the lab's list of 2026-10-23,
  item 7). **Band** has the range, bandwidth and step, the scan type with the presets *TDK's way* / *Stepped* /
  *Swept* and a sentence that tells what the scan does, the dwell, then the corrections of the reading, the limit
  and peaks, and the finals. **Analyzer** has each setting that the MXE takes for the band: attenuation, the
  internal preamp and its type (full or low band), the scan detector, the reference level (TDK's 100 dBµV when
  empty), the sweep time (auto or a time), the video bandwidth and the number of sweeps held. While you type, the
  verdict and each problem or warning show at the bottom.
- **Run** asks before it changes the settings of a real receiver. It gives a warning when TDK Emissions Lab is running
  on the PC. **The run scans every band and polarisation first.** Then the final points are selected one time for
  the full run, and the run measures the finals polarisation by polarisation, band by band. Without prescan
  positions, the run pauses before each scan, and you set the antenna, mast and turntable. It pauses one more time
  before the finals of each polarisation, and you set the antenna. It pauses before each final, and you maximise
  the emission. Each pause is an amber bar above the tabs (not a dialog), with Scan / Continue / Measure (Enter
  does the same) and Stop. At a maximise prompt, **Measure all** measures that final and the other selected points
  without a pause. It measures each point where the run is (at its prescan maximum when the run moved there), and
  does not maximise more. The record of each final says this. The pause for each final starts again when points
  are selected again. The Positioner tab operates during a pause (jog, Go to, H / V, Check positioner), and
  Measure waits until a move stops. After the controller says that the antenna turned, the run waits for the time
  of the boom (*turn … s* on the Positioner tab, 10 s by default, remembered on this PC). The reason: the lab's
  SC110V answers P? with the new polarisation immediately, while the boom still rolls, and a scan started while
  the antenna turned (2026-10-22). A template with **prescan positions** makes the run move the mast and turntable
  itself, and there are no position pauses. The run asks one time, before it starts, if the chamber is clear for
  the full run. The chart grows as the run scans each position (the highest level until then at each frequency).
  The run turns the antenna itself for the finals of each polarisation. Each final starts at the position of its
  prescan maximum, and then the maximise pause comes as before.
- The program remembers the receiver and controller sources (simulated or real) on this PC. After a run,
  **Report** and **Folder** on the run strip open the new record. If you double-click a record on the Records tab,
  its report opens.
- **Final points** (the run bar): *Automatic* or *Manual* (the default). Refer to "Who chooses the final points"
  below. In Manual, the run pauses on the Chart tab after it scans every band and polarisation. The chart then
  shows the full run, the candidates are in a list **under it** (with band and polarisation), and no point is
  marked. A **cursor** on the trace is the marker. You move it from the keyboard, as you move TDK's marker with the
  mouse. ← → move it one point at a time (Shift: ten; Ctrl: candidate to candidate). Tab (or H, V) puts it on the
  trace of the other polarisation. Space (or Enter) marks or unmarks the point below it. A click puts it at the
  pointer. The readout under the chart gives its position, the level, the margin, and if the point is marked. When
  the run moved the positioner, the readout also gives the mast height and turntable angle at which the prescan
  saw the point highest (the chip of each candidate gives them too). A **loupe** follows the cursor. The loupe is a
  zoomed square over the trace ±60 points around the cursor, drawn over the far side of the chart. The full band
  stays in view below it. The wheel over the loupe makes it wider or narrower. A click in the loupe puts the
  cursor accurately. The *loupe* box hides it. **Auto-select** marks in one click each point that the prescan
  suggests (the points that Automatic would measure). Clear unmarks all points. A typed frequency adds a point.
  Then click **Measure marked**.
- **Chart (live)**: **every band of the template on one axis** (1–3.6 and 3.6–8 GHz are one 1–8 GHz chart, with the
  band edges marked and named). The chart fills as the scans come: the H and V traces show when each scan is
  complete, or grow when the scan is on the move. The scan limit is a solid line, and the limits of the finals
  (peak, average…) are dashed lines. Each line has its own colour, with its label at its right end and in the
  legend. You set the colour and label of each line in **Settings → Emissions** of the launcher. A line without a
  setting gets a colour from the palette of Caffeinated EMC and its file name as its label. The chart also shows
  the limit for each band, the peaks (○) and the finals (▲ quasi-peak, ■ average; green below the limit, red above
  it). The **Show** box shows only one band. When you hover, the chart shows the levels at the pointer (for the
  band below it). To look closer: the wheel zooms around the pointer (Ctrl+wheel zooms the level axis). A dragged
  box zooms to that box. Shift+drag or the middle button pans. +/− and the arrows operate from the keyboard.
  Right-click or Home (or the Reset button) resets the view. A click on a legend entry hides that polarisation.
  **vs limit** plots each level relative to the limit (the limit at 0). If you double-click a final in **Finals**,
  the chart shows it. The other tabs are **Finals**, **Log (live)** and **Records** (report and folder buttons).
- The banner gives the verdict: PASS, FAIL with the worst margin and its location, PRESCAN ONLY, ABORTED, or the
  reason why the run could not start.

## On the emissions PC

1. **Install.** Copy a published Caffeinated EMC folder. (`build\publish.ps1` makes `publish\CaffeinatedEMC-<version>\`.
   The folder contains `caffeinated-emissions.exe`, `caffeinated-import.exe` and the app.) .NET is not necessary. VISA
   is necessary: NI-VISA is already on that PC for TDK. Caffeinated EMC keeps its data in `CaffeinatedData` in the
   folder of the exe, or in the folder that `CAFFEINATED_DATA` gives.

2. **Import the factors and limits** (the import reads the share and changes nothing on it):

   ```
   caffeinated-import --tdk "[share]\TDK Factors and Limits" <CaffeinatedData>
   ```

   Read the import log that the command names. On 2026-10-16, the import refused 30 files. The log gives the
   reasons line by line.

3. **Find the receiver's address.** NI MAX lists it, and System > I/O Config of the MXE also lists it. Use
   `visa://TCPIP0::<ip>::inst0::INSTR` through the LAN (the lab's radio tool reaches it this way), or
   `visa://GPIB0::18::INSTR` through GPIB (TDK's address in 2020).

4. **Look before you change anything. This step is read-only and changes nothing:**

   ```
   caffeinated-emissions check visa://TCPIP0::<ip>::inst0::INSTR
   ```

   This prints the identity, mode, unit, scan table 1, final detector and marker. The first time on the rack, it
   also confirms the six queries for which no answer from this unit was seen until now
   (`packs/keysight-n9038a.pack.json` lists them). To read the mast and turntable also, add
   `--positioner tower=visa://GPIB0::22::INSTR,turntable=visa://GPIB0::9::INSTR`
   ([below](#the-mast-and-turntable-sunol-sc99v-read-only-status)).

5. **Do a check of the template** (`emissions\*.emissions.json` in the folder of the exe, or
   `CaffeinatedData\Templates`). Each factor name and each limit name must be a name that the import made, and each
   must be the **current** calibration:

   ```
   caffeinated-emissions plan fcc15-classB-3m-30M-1G
   ```

   Three examples ship beside the exe. `fcc15-classB-3m-1G-8G` is the lab's program above 1 GHz as it ran at the
   chamber on 2026-10-21: the horn, 1 MHz RBW, peak and average finals, the prescan in the Spectrum Analyzer
   application on the move (mast 1, 2, 3, 4 m × turntable 0, 359°, max hold — TDK's way), in **two bands split at
   3.6 GHz** — the MXE switches its RF bands there, and a sweep carried across the switch is not one measurement, so
   the lab's TDK programs end one range at 3.6 GHz and start the next there (5,201 and 8,801 sweep points at a
   500 kHz step). It is the window's first choice on a new PC. `fcc15-classB-3m-30M-1G` is 30 MHz–1 GHz with the
   ACL-6000 and quasi-peak finals, stepped and standing still; `fcc15-classB-3m-30M-1G-analyzer` the same band in
   the analyzer on the move (mast 1–4 m, turntable 0–359°). All name the lab's current tables. The moving ones name
   their mast and turntable "Mast" and "Turntable": rename them to the Positioner tab's if they differ.

   This shows the points and dwell of each band, the finals, and each refusal or warning. It does not touch an
   instrument.

6. **Rehearse** on the simulated receiver. The rehearsal does the full run with emissions at known margins:

   ```
   caffeinated-emissions rehearse fcc15-classB-3m-30M-1G
   ```

7. **Run.** Close TDK Emissions Lab first: two programs that control one receiver corrupt the settings of each other.
   While Caffeinated EMC sees that TDK is open, it does not continue unless you tell it that TDK is idle.

   ```
   caffeinated-emissions run fcc15-classB-3m-30M-1G --receiver visa://TCPIP0::<ip>::inst0::INSTR --eut "<EUT, serial, mode>" --operator <name>
   ```

   For each band and polarisation, the program asks you to set the antenna, mast and turntable. Then it scans,
   selects peaks and measures them. `q` at a prompt, or Ctrl+C, stops immediately: the program tells the receiver to
   abort its operation, and stops a move. In the two cases, the result is still a record.

   For a template with prescan positions, the channels of the controller are necessary. The run moves them itself
   ([below](#the-moving-prescan)):

   ```
   caffeinated-emissions run <template> --receiver <uri> --eut "…" --operator <name> --positioner "mast 3 m=visa://GPIB0::22::INSTR,turntable=visa://GPIB0::9::INSTR"
   ```

   It tells what will move and where. It asks if the chamber is clear for the full run, then asks to start. If
   there are two or more masts, the program selects the mast of the template by name. Ctrl+C during a move stops
   the move (`ST`, read back) and stops the run.

## What it does to the receiver

The program sends the documented commands of Keysight's EMI Receiver Mode reference (N6141-90001; `MxeScanner`
cites the page):

- `:INSTrument:SELect EMI`, then `:CONFigure:FSCan` (the measurement preset).
- **The program stops the scan that the preset starts before it sets anything.** After the preset, the Frequency
  Scan runs continuously, and while a scan sequence runs, the MXE refuses its settings. On 2026-10-20, the lab's MXE
  answered the first set-up of Caffeinated EMC with *"-221, Settings conflict; Function not available while
  measurement is running"*, three times. Those settings are the EMC standard, the sequence, the scan type and
  control, the sweep count, the scan table while two or more ranges run, and the single/continuous setting of the
  meters.
  - Caffeinated EMC sends single (`:INITiate2:CONTinuous OFF`), then Stop (`:SENSe:FSCan:SCAN:ABORt`, p.574), then
    waits for completion (below).
  - The sequence is important (p.573): when a scan runs, single *finishes the current scan*; when no scan runs, it
    *starts one*.
- Then the CISPR EMC standard, with the amplitude unit set to dBµV.
- **The receiver's alignment, first** (the lab's list of 2026-10-23, item 5). The X-Series aligns itself when it
  drifts (Auto Align ON), in the middle of any operation in progress. The chamber's run of 2026-10-22 got "+1066,
  Align 20 Hz to 30 MHz required". Before a real run, Caffeinated EMC reads `:CALibration:AUTO?` and the
  alignment-needed bits of `:STATus:QUEStionable:CALibration:CONDition?`, and logs them. (The program never sends
  `:CALibration:EXPired?`: it is not a report but the manual's Execute Expired Alignments, and it does them. A
  receiver that answers neither query is "cannot say".) The window asks only when the receiver says that an
  alignment is overdue. **Yes** does Align Now, All (`:CALibration:ALL?`, one or two minutes, 0 = passed) and then
  sets auto align to off for the run. **No** sets it to off without an alignment. **Cancel** does not start the
  run. A receiver that aligns itself (ON or PARTial) and is current gets no question. The program sets auto align
  to off for the run, thus the receiver cannot align in the middle of a scan, and the log says this (the lab,
  2026-10-23: "check if the analyzer needs alignment before offering to align; otherwise just disable auto align when
  scanning"). `caffeinated-emissions run` does the same at the console, with a third answer (run as it is) when it
  asks. At the end, Release sets again what the run set to off, and the record says this. An alignment that does
  not pass stops the run before any scan. **Check receiver** shows the auto-align state.
- Scan table **range 1 only** (ranges 2–10 off): start, stop, RBW, step, dwell, input attenuation and the internal
  preamp as the band says. The preamp is off (the lab's preamps are external), or on, and then the band says
  **which one**: `:SENSe:POWer:RF:GAIN:BAND FULL` by default (the lab's list of 2026-10-23, item 4: "preamp default
  to allband") or `LOW`, the low-band preamp that stops at 3.6 GHz. The program reads it back in the two
  applications. The plan gives a warning of the low band on a band that goes above 3.6 GHz. The scan is stepped
  (`DISCrete`) and single, with the peak detector on trace 1. The program sets up range 1 while it is **off**, and
  sets it to on last.
- **Stepped or swept** (`ScanType` per band; the *Scan* box of the editor). Stepped (the default) is the Discrete
  scan of the receiver: it steps to each frequency and dwells there for the dwell of the band. This is a
  measurement at each point, and TDK's own prescans on this receiver do the same (its 2020 traces: `SCAN:TYPE
  DISCRETE`, `SCAN:CONTROL SDWELL`). At the chamber, it took 96 s for 30 MHz–1 GHz at a 60 kHz step. **Swept** is
  the Smooth scan: one sweep across the band, as a spectrum analyzer sweeps (p.481). It takes approximately one
  second for the same band. This speed makes a moving prescan at sixteen positions a task of minutes.
  - The program sets a swept range by **points and scan time** (`SCAN:CONTrol STPoints`, `SCAN1:POINts`,
    `SCAN1:STIMe`), not by step and dwell. With the other step control, those keys are grey and the receiver
    refuses their commands (p.451). The receiver also snaps a step that is given directly to a smooth scan to a
    whole number of sweep points, and queues a −221 (p.459). The step is then span / (points − 1). The program
    reads it back and compares it. The dwell per point follows the scan time (p.457).
  - The sweep time is the `SweepTimeS` of the band. **0 (the default) lets the receiver set it**: the program
    sends `STIMe:AUTO ON` (Scan Time Auto, p.461) and `TIME:AUTO ON` (Dwell Time Auto, p.457) and does not change
    them. It reads back the receiver's own calibrated time for the span, bandwidth and points. It reads back the
    two autos as ON and records them (`sweep_time_auto`, `dwell_auto`). The program writes nothing over them: a
    time written after `STIMe:AUTO ON` sets the auto to off. That occurred until 2026-10-23 (the lab's list,
    item 1: the chamber's trace of 2026-10-22 shows the analyzer's own 34.7 ms read and 2.6 s written). With a
    time in the band, the program sets the longer of that time and the receiver's own time, and reads it back
    (auto then reads back OFF). **CISPR 16-2-3 Table 1's minimum** for a peak scan of the band is the reference:
    100 ms/kHz in band A, 100 ms/MHz in band B, and 1 ms/MHz in C/D and, because the table stops at 1 GHz, above
    it (0.97 s for 30 MHz–1 GHz, 6.2 s for 1.8–8 GHz). If a time left to auto comes back below the minimum, the
    warnings and the log of the run say this (set a time in the band to keep the minimum). If a time is set below
    the minimum, the program obeys it and gives a warning. A time below the receiver's own time would be "Meas
    Uncal", and the program never sets it.
  - What a sweep cannot do: the sweep sees an emission only while it goes through the frequency of the emission
    (6.5.4). Thus a sweep can fail to see an intermittent emission, but a stepped scan dwells at each frequency.
    The plan says this on each swept band. The settings in the record contain `scan_type`, `scan_time_s`,
    `receiver_calibrated_sweep_time_s`, `sweep_time_auto` and, for a smooth scan, `dwell_auto`.
- **Analyzer** (`ScanType: Analyzer`): the prescan in the **Spectrum Analyzer application** of the MXE. TDK does the
  same on this receiver. Two sources say this. The first is its state screenshots on Z: (`12) TDK Software and
  States\TDK Software\state screen shots`, 2020-02-13: *Mode: Analyzer*, 5 sweeps, max hold, sweep time Auto, RBW
  9 kHz / VBW 30 Hz below 1 GHz and 1 MHz / 3 MHz above, input "1, EMI, AC"). The second is TDK's manual ("TDK
  Emissions Lab turns Max Hold on in order to capture the highest emissions"). The 2020 NI trace that showed an
  EMI-application scan was a final-measurement error trace. For an analyzer band, the run never selects the EMI
  application (since 2026-10-23: its finals stay in the analyzer, below). It selects SA and sets up the swept SA
  measurement with the commands of the X-Series Spectrum Analyzer mode. In SA, it also does the Input/Output
  operations of the EMI set-up (the band's RF input, no External Gain, the receiver's own corrections off, the RF
  preselector read):
  `:CONFigure:SANalyzer`, single, `:SENSe:EMC:STANdard CISPr` (the 6 dB CISPR bandwidths), dBµV, start/stop, the RBW
  (`:SENSe:BANDwidth:RESolution`, auto off), the **video bandwidth** (`:SENSe:BANDwidth:VIDeo`, or its auto coupling
  when the band gives none), **a sweep point per step** (`:SENSe:SWEep:POINts`), the detector (`:SENSe:DETector:TRACe1
  POSitive`), fixed attenuation, the internal preamp as the band says, the band's **reference level** (TDK's 100 dBµV
  when it names none; the editor's Analyzer tab), trace 1 clear-write and
  shown (2–6 blank), the **hold number** (`:SENSe:AVERage:COUNt`, the band's sweeps) and the sweep time as for the
  swept band. When the band gives no time, the program sends `:SENSe:SWEep:TIME:AUTO ON`, reads the analyzer's own
  calibrated time and does not change the auto, as TDK's states do (the lab's list of 2026-10-23, item 1). When the
  band gives a time, the program writes the longer of the template's time and the analyzer's time. The program
  reads back and compares each setting, and also Sweep Time Auto.
  - **At a fixed position** the scan is TDK's: trace 1 in max hold, the trace marked, `:INITiate:IMMediate` (single
    with a hold trace does the hold number of sweeps and stops), then `*OPC?`. The program then examines the trace
    (`:TRACe:DATA? TRACE1`, amplitudes on the grid of the sweep) as it examines the trace of a scan (each point
    swept, the point count of the band, no "no data"). Then it sets the trace type to clear-write again.
  - **On the move** it is the max hold of the continuous prescan below, in the analyzer. Trace 1 is in max hold.
    The analyzer has its **Avg Mode set to Exponential** (`:SENSe:AVERage:TCONtrol EXPonential`, read back), thus
    the hold continues through the full travel. In Repeat, the analyzer clears a hold trace after each hold number
    of sweeps (5 for the band) and starts again, and it is possible that the last user of the receiver set this
    mode (the lab's list of 2026-10-23, item 3). Then: the trace marked, `:INITiate:CONTinuous ON` until the
    positioner completes its travel, one more sweep, the trace, then single and clear-write. The record of the scan
    says that the hold was never cleared. The band's sweeps apply at a fixed position.
  - **The finals stay in the analyzer, zoomed to each emission.** This is TDK's current procedure on this receiver
    (its manual p.190, "Running a Final Measurements Test"; the lab, 2026-10-23: "it leaves it in SA and cuts span
    down, then uses clear write"). Before, each final selected the EMI application for its meters, and then the
    analyzer again. The receiver set its path again at each final, and centred the preselector six times each (the
    meters centre again at quarter steps). The chamber heard it: "the analyzer was clicking a bunch on this newest
    version's final". Now, for each final, the program sets the **final span** of the band (`FinalSpanHz`; 0 =
    twice the RBW, TDK's zoom: 240 kHz at 120 kHz, 2 MHz at 1 MHz; the Analyzer tab of the editor) around the
    prescan point. It sets the span first, then the centre, thus the centre never moves the sweep out of the range
    of the receiver. It sets 201 points, trace 1 to the peak detector and traces 2 and 3 to quasi-peak / EMI
    average as the finals ask (`:SENSe:DETector:TRACe<n>`), each trace to clear-write, the other traces to off,
    and single. It reads back the centre, span, points and detectors. Above 3.6 GHz, it puts marker 1 at the
    frequency and sends `:SENSe:POWer:RF:PCENter` **one time** (`CentrePreselector`, on by default; when it is
    off, the preselector stays as it is and the notes of each final say this). Then the analyzer does one sweep at
    its own time. The software finds the peak from `:TRACe:DATA? TRACE1`, centres the sweep on the peak and sweeps
    again. It centres a third time only when the peak rose by 1.5 dB or more (TDK's rule; with `RecentreFinals`
    off, the program measures the prescan point itself). Then the analyzer does one sweep of a minimum of the
    dwell of the final, and the program reads each detector at the point of the peak. (The sweep time is
    `:SENSe:SWEep:TIME`, or the analyzer's own time when that is longer, because an EMI detector takes the time
    that is necessary for it. The program reads it back, and sets auto again after the sweep.) The program never
    touches the attenuator, preamp, input and application between finals. While the operator maximises, the live
    display is the same zoom in a continuous sweep, and the program reads its traces for the pause bar. The
    record: `finals` per scan says how (span, points, traces, the preselector). The notes of a final say
    "re-centred from the prescan point … (the analyzer's peak search in a 2 MHz span)", the sweep time when it is
    longer than the dwell asked, and that the preselector was centred or why not. The noise reading names only the
    detectors that the finals use. At the end, the run leaves the receiver in the analyzer, and the analyzer
    sweeps the zoom of the last final. The finals of a stepped or swept band are the meters, as before.
  - The plan gives a warning of a video bandwidth narrower than the RBW (CISPR 32 C.2: the video filter would
    average the peak to a lower level; TDK's own 30 MHz–1 GHz state has 30 Hz with 9 kHz). It refuses a hold of no
    sweeps. The minimum sweep time of Table 1 applies as it does to the swept band. The record says
    `scan_type: analyzer`, `vbw_hz`, `sweeps`.
  - **On the rack**: the commands of the prescan operated on the lab's MXE (2026-10-22 and 23). **Not seen on the
    rack yet**: the centre/span of the finals, a detector per trace, `TRACE2`/`TRACE3` reads, marker 1 and Presel
    Center in the analyzer. The first run will show which commands, if any, the receiver refuses (the program
    reads the error queue after each one, and reads back each setting).
- **A maximum of 40,001 points.** A Frequency Scan range holds 40,001 points, and all ranges together hold the same
  number (p.460). Above that number, the receiver sets the range to OFF by itself and queues no error. A scan then
  runs for its time and writes nothing. The lab's MXE did exactly that on 2026-10-21 with 1.8–8 GHz at a 60 kHz
  step (103,334 points): each setting read back as set, 96 s of "scan", and the trace of the previous scan stayed,
  with each point at "no data" (−1000 dBm, −893 dBµV). Thus the plan refuses a band of more than 40,001 points and
  gives the smallest step that fits. The program reads back the state of range 1 after the set-up, and OFF stops
  the run. At the first fetch, the program refuses a trace in which each point is "no data", or a trace that has
  the frequencies of a different scan. It does not wait for such a trace. The receiver examines the points of a
  range when the range is set to on and when its step changes. For this reason, the program sets up the range
  while it is off: if the range were on, the step of the previous scan with the span of this scan could go above
  the limit for a short time.
- The meters: fixed attenuation (autorange off), the band's RBW, meter 1 peak and meters 2–3 the other detectors
  of the finals (quasi-peak and EMI average when the finals ask nothing else). The detectors (2026-10-24): peak,
  quasi-peak, CISPR average (`EAV`), **average** (`AVER`, voltage averaging), **CISPR RMS** (`RAV`, RMS-average)
  on the meters; **RMS** (power averaging) in the analyzer only, as its average detector with `:SENSe:AVERage:TYPE
  RMS` (average: `SCALar`, voltage), read back. The plan keeps the rules of the MXE: a maximum of two EMI detectors
  (quasi-peak, CISPR average, CISPR RMS), the average detector never with them, average and RMS not in one band,
  two detectors in addition to peak (three meters). In the analyzer, each final detector has its own trace (1 peak,
  then 2, 3 … in sequence).
- **The coupling** (the band's `InputCoupling`): `:INPut:COUPling AC|DC`, read back. At the end, the program sets
  the receiver's own coupling again. AC (the preset) is specified from 10 MHz up. DC is specified down to 20 Hz
  with no more than 200 mV DC at the input. The plan gives a warning of each of them below 10 MHz. TDK uses DC
  below 30 MHz.
- **The program reads back every setting** before any operation starts. If a receiver rounded the RBW or refused
  an attenuation, the run stops. The record never describes a scan that nobody asked for.
- **The receiver's own amplitude corrections are set to off for the scan** (p.183–193). The MXE can hold a maximum
  of eight correction sets, and it adds them to each reading while *Apply Corrections* is on. They stay after a
  measurement preset and a power cycle, and it is possible that TDK or a front-panel user left them on.
  Caffeinated EMC applies the antenna factor, cable loss and preamp gain itself. Thus a receiver correction that
  stays on would count the chain two times, and the read-back of the settings cannot see that.
  - Caffeinated EMC reads *Apply Corrections* and the state of each set, sets *Apply Corrections* to off and reads
    it back.
  - The record says what was on (`receiver_corrections` in the settings of each scan, plus a warning). The program
    does not change the sets themselves.
  - At the end, the program sets *Apply Corrections* to on again if it was on, and the record says if that read
    back.
  - Sets 1–4 are in all firmware. The program asks for sets 5–8 without the bus ladder, because older firmware
    gives no reply for them.
- **The program can prove that the trace of each scan is from this scan.** Before the scan, the program writes
  each point of trace 1 to −150 dBµV (`:TRACe:FSCan:DATA TRACE1,…`, p.587). No reading reaches this level.
  - The list must be as long as the trace is *now*, and a trace keeps the length of the scan that last wrote it.
    The lab's MXE refused a list of the length of the next scan with *-222 "Invalid list data"* (2026-10-20). Thus
    Caffeinated EMC asks the trace for its length (`:TRACe:FSCan:DATA? TRACE1`) and marks all of it.
  - An old trace of a different length is then all marks, and an empty trace has nothing that could look like a
  result. Then `:INITiate2:IMMediate`, the wait for completion, and `:FETCh:FSCan2?` returns (Hz, dBµV) pairs.
  - While any point still has the mark (or the receiver's "no value", 9.91E+37), the program fetches the trace
    again. That covers a completion that the receiver reports before the scan sequence is complete.
  - **Waiting for completion (2026-11-04).** Before, each wait on the receiver (a scan, the sweeps of a hold, the
    dwell of a final, an alignment) was one `*OPC?`. `*OPC?` holds the bus until the operation is complete, thus
    Stop could reach the receiver only after the full scan. Now the program sends `*OPC` (it sets bit 0 of the
    standard event status register when the overlapped commands are complete and does not hold off; N6141-90001,
    2015 edition, p.150) and polls that bit with `*ESR?` (p.149) each 250 ms. A Stop between two polls sends the
    Stop key: `:SENSe:FSCan:SCAN:ABORt` in the EMI application (p.645), `:ABORt` in the analyzer (the SA mode
    reference). The program waits for it with `*OPC?`, and the run stops with a record that says this ("stopped by
    the operator: :SENSe:FSCan:SCAN:ABORt sent to the receiver, and answered"). If a completion does not come in
    the timeout of the scan, the program stops the receiver the same way. That is an error of the receiver, not a
    bus fault (the receiver answered each poll). The analyzer's `:ABORt` was not sent to the lab's MXE until now.
  - If points are still marked when the time of the scan is up, the program refuses the scan.
  - Thus the program can never record the trace of the previous polarisation as this trace, although it has the
    same frequencies and point count.
  - A receiver that refuses the mark stops the scan before the scan starts.
- The final measurement of a stepped or swept band (the meters of the EMI receiver) does `:FREQuency:CENTer <peak>`,
  then `:METer:DETector:DWELl`, single, `:INITiate:IMMediate`, the wait for completion, and
  `:CALCulate:METer:POWer?` (the finals of an analyzer band are the zoomed sweep above).
  - Before the final, the meters read at quarter steps, not more than half a step from the prescan point
    (5 readings, 50 ms each). The program measures the final where the peak reading is highest (re-centring).
  - While the operator maximises, the meters are tuned there and stay continuous (`:INITiate:CONTinuous ON`), thus
    the meter display of the MXE follows the emission. The run reads them two times each second
    (`:CALCulate:METer:POWer?`, nothing started or stopped). It shows the corrected level of each final detector,
    with the worst margin, in the pause bar of the window. The program records nothing from that.
- **Overload is asked, not assumed.** The MXE latches an input overload (ADC over range, I/Q over range, its RF
  Preselector Overload) in **bit 4** of the Questionable Integrity event register. It latches an uncalibrated
  measurement in bit 3, the summary of the Uncalibrated sub-register in which bit 0 is Meas Uncal (X-Series
  Instrument Messages, N9020-90095, "Condition Errors 101 to 199"; bit 0 is the Signal summary, bit 13 Settings
  Alert, bit 12 has no message there). The EMI Receiver reference (p.275) was read as a document that names bit 12
  for the receiver's own overload. Thus bit 12 still counts in the EMI application. It does not count in the
  Spectrum Analyzer application: there, the lab's MXE set it after each sweep of the first analyzer prescans
  (2026-10-21) with no overload, and the scans were incorrectly marked. The MXE does not put overloads in the error
  queue unless a command tells it to (`SYST:ERR:OVER`). Caffeinated EMC reads
  `:STATus:QUEStionable:INTegrity:EVENt?` (a read clears it) immediately before each scan and each final, and again
  after. It keeps the bits that it read in the record, with the verdict. When the summary bit of the Signal or
  Uncalibrated sub-register is set, it also keeps that sub-register.
  - The program records a scan or final that has one of the two bits set, with the words of the receiver. Such a
    scan or final decides nothing: the run is INCOMPLETE. Add attenuation to the band and do the run again.
  - If a receiver does not answer the query, the warnings say this one time, and the run decides as before.
  - Still to see on the rack: a real overload that sets bit 4 (and if bit 12 ever means an overload in the EMI
    application).
- At the end, the meters go to continuous again. Then the receiver goes to the **Spectrum Analyzer** application
  again (`:INSTrument:SELect SA`), in a continuous sweep. TDK leaves it in that state (its 2020 traces show this at
  the end of each run), and the next person at the front panel expects that state. If a run is refused before it
  touched the receiver, it does not change the receiver. TDK sets up the receiver itself at the start of its own
  runs.
- **TDK's own prescan is in the EMI application too.** Its traces (NI I/O Trace, 2020) start in SA. Then they send
  `:INSTRUMENT:SELECT EMI;:CONFIGURE:FSCAN` and `:SENSE:FSCAN:SEQUENCE SASEARCH` (scan and search, with the
  receiver's signal list), start the scan with `:SENSE:FSCAN:SWEEP:COUNT`, wait on an SRQ, and read
  `:TRACE:DATA? TRACE1` in binary. TDK makes its finals in SA with a narrow span and a peak marker, and each run
  stops in SA. Thus, from the front panel between runs, the MXE is always in SA. For this reason, it looks as if
  TDK "runs in analyzer mode". The scan itself is a Frequency Scan, as the scan of Caffeinated EMC is.

The `InternalPreamp` of a band (the box in the editor) sets the receiver's own preamplifier to on for the scan of
the band and the meters of the finals. The program reads it back and records it (`internal_preamp`). The receiver
corrects its gain internally, thus no table is listed for it. It gives sensitivity above 1 GHz without the external
preamp. The alternative is 0 dB of attenuation, at which the MXE clips the 100 dBµV reference level to −20 dBm and
says this with −222. (Two runs were refused on 2026-10-22. Now the program accepts the clip and reads back the
level, `reference_level_dbuv`.)

Protection: the program refuses a band below 10 dB of input attenuation, unless the template sets
`AllowLowAttenuation` intentionally. The program does not take control of a receiver while the receiver does an
alignment. If a receiver stops its answers, the run stops as `bus-fault` after a device clear and one retry.

## What Caffeinated EMC does with the numbers

- **Corrections:** `level = reading + antenna factor + cable loss − preamp gain`. The program takes each factor at
  the frequency of the point itself. For finals, it takes each factor at the frequency to which the meters were
  tuned (TDK does the same).
- **Peaks** go to finals when all of these conditions are true:
  - they are local maxima of the corrected trace;
  - they are a minimum of `PeakExcursionDb` (6 dB) above the trace on the two sides, in `PeakSpacingHz`
    (default 10 × RBW);
  - they are not more than `PeakThresholdDb` (20 dB) from the scan limit.

  The peaks nearest to the limit go first, to a maximum of `MaxPeaks` per polarisation. A point above the limit is
  a peak with any excursion: a wide hump above the limit is still an emission that must be measured.
- **Who chooses the final points.** CISPR 16-2-3 8.4 lets the user decide. Thus the peaks of the prescan are
  *suggestions*. The runner scans every band and polarisation first. Then it asks the operator one time for the
  full run (`IEmissionsOperator.ChooseFinals`, one answer per scan; the default asks `ChoosePeaks` scan by scan,
  and the console does this). After those finals, it asks again for more points, until the selection is empty. The
  finals go polarisation by polarisation (the antenna turns one time per polarisation, by the run or at a prompt),
  band by band (the program sets up the receiver again for a band that it is not on). You can select any point of
  the trace. The program snaps a point that is not on the trace to the nearest point.
  - The **Final points** box of the window: *Automatic* (the suggestions as the program selected them), *Manual*
    (the default: the run pauses on the Chart tab with the suggestions in a list and no point marked; the cursor
    and Space mark points, Auto-select marks each suggestion, then Measure marked). A setting that an earlier build
    saved as *Review* loads as Manual. *Ask for more after these finals* (off by default) adds the "measure more?"
    pause after the finals, one time for the full run. A rehearsal without prompts is automatic. The program keeps
    the two settings in the settings of this PC.
  - `caffeinated-emissions run|rehearse --review` does the same at the console: a numbered list, `<n>` toggles,
    `a <MHz>` adds, Enter measures, `none`, `q`.
  - The `PeaksChosenBy` of each scan in the record: `automatic`, or `the operator: 3 of 4 suggested kept, 1 added`.
    The report says this below the band. The `Peaks` of the scan are the points that were measured.
  - If you remove a point that is above the limit, that does not make it pass: the run is INCOMPLETE (below).
- **The receiver's switching kept down** (2026-10-26): the measurement preset and the application switch occur one
  time per run (later set-ups write each setting over the current setting, and read it back as always). The finals
  go band by band, thus each band is set up one time for them. The antenna turns more, and the attenuator relays
  and preamp relays of the receiver switch less.
- **Which peaks are suggested** (the band's `PeakSelection`). **Across the band** (the default since
  2026-10-24; the lab: "we usually try and grab a few peaks across the band regardless if it's close to the limit
  — close to the limit is important, but for consistency"): the program estimates the noise floor of the trace
  itself point by point (the 20th percentile of the corrected level in approximately 2.5 % of the trace on each
  side, thus it follows the slope of the antenna factor). A local maximum is a candidate when it is a minimum of
  `PeakAboveNoiseDb` (6 dB) above the noise floor and has the excursion above its valleys. A local maximum above
  the limit is always a candidate. The candidates that are not more than `NearLimitDb` (6 dB, TDK's acceptance
  offset) from the limit get the first places, nearest first. The places that remain, to a maximum of `MaxPeaks`,
  are spread across the band: one segment each (by octaves when the band spans a decade), with the candidate
  nearest its limit in each segment. Places that still remain go to the next nearest candidates. **Nearest the
  limit**: as before, only peaks that are not more than `PeakThresholdDb` from the limit, nearest first.
- **Each final**, in this sequence:
  1. **Re-centred** on the emission (`RecentreFinals`, on by default): the meters at quarter steps for a stepped
     or swept band, the peak search of the analyzer in its zoomed span for an analyzer band. Without this, the
     program would read an emission between two steps on the skirt of the filter, as much as approximately 1.5 dB
     low with a step of half the RBW.
  2. **Maximised automatically** (`AutoMaximiseFinals`, off by default; TDK's way): the receiver is live on the
     emission (the meters, or the zoom of the analyzer). The run sweeps the turntable through the turntable range
     of the template from its nearer end, and reads the level at each position that the controller reports. It
     leaves the turntable at the highest reading. Then it sweeps the mast through the mast range of the template
     (1–4 m when the template has none) in the same way. The final's Position:
     "maximised automatically (n live readings): turntable swept 0–360°, highest at 205° (52.1 dBµV), then mast swept
     1–4 m, highest at 1.62 m (54.0 dBµV)". The run refuses before any move when the station has no mast (or no
     turntable for a turntable range), or when the controller would refuse the ends of the sweep. It asks one time
     if the chamber is clear. With step 3 also, the prompt of the operator starts from that maximum.
  3. **Maximised by the operator** (`MaximiseEachFinal`, on by default). The run stops with the receiver live on
     the emission (the meters, or the analyzer zoomed to it). The operator turns the turntable, moves the mast and
     examines the cables, then clicks OK. The final's Position records what the operator said, and the mast and
     turntable as read (Positioner tab channels). Cancel stops the run. Off: the finals are at the position set
     for each polarisation, and the report says NOT maximised.
  4. **Measured** with every final detector at the longest final dwell.
  5. **Measured again for `LongDwellS` (15 s)** when a reading is not more than `LongDwellWithinDb` (3 dB) from its
     limit. That reading is the result, and the note keeps the short reading.
  6. A reading that is not more than 6 dB from the noise of the scan (the 10th percentile of its trace) gets a
     note: it includes noise.
- <a id="the-moving-prescan"></a>**The moving prescan.** A template can list the positions at which the run does
  its prescan (`PrescanHeightsM`, `PrescanAnglesDeg`; the *Positioner* box of the editor: mast heights in m,
  turntable angles in °). The run then moves the mast and turntable itself, and there is no position pause:
  - **Positions:** each listed height at each listed angle, height by height. The mast climbs one time, and at
    each height the turntable goes through its angles: in the listed sequence at one height, in the opposite
    sequence at the next. Thus the scan sees each angle at each height. (On the move, the turntable goes around at
    each height, as TDK's prescan does. Before 2026-10-22, the path went up at the first angle, around at the top
    and down at the last angle.) The run turns the antenna after the mast is at the first height (the run keeps a
    vertical antenna between the vertical limits of the controller). Heights only, or angles only, move that axis
    alone. The mast is always necessary, to turn the antenna. For any angle, the turntable range of the template
    is necessary.
  - **The scan** is the same Frequency Scan at each position. The trace of the scan itself is the **highest level
    at each frequency** across the positions. An operator who steps the mast manually keeps the same result. The
    program also keeps the trace of each position. The final points are selected from the maximum.
  - **Or on the move, in max hold** (`PrescanMotion: Continuous`; the motion box of the editor). This is TDK's way.
    The run goes to the first position and turns the antenna. It puts trace 1 in **max hold**
    (`:DISPlay:WINDow:TRACe1:MODE MAXHold`, p.580) and starts the scan **continuous** (`:INITiate2:CONTinuous ON`:
    with the sequence Scan Only and no scan in progress, that starts a scan, and it does sweep after sweep,
    p.573). Then it travels through the other positions and does not stop. During the travel, the program reads
    the max-hold trace each second (at each poll in a rehearsal), together with the position at that time (the
    chart draws again at most each 5 s on the real receiver). For each point, the run keeps the read at which the
    hold first showed the level that it held at the end. That is the position where the emission was seen
    highest, for each point individually, and also for a point that the operator adds (`FirstSeen`; the review of
    2026-10-22 found the samples sorted again by peak, and most finals started at the position of a different
    peak). A point that rose only in the last sweep is put where the motion stopped. A read made while an axis
    overshot is put at the edge of the range. After the last move, one more sweep covers the position where the
    motion stopped. Then the program takes the trace and examines it as the trace of a scan (each point swept a
    minimum of one time, because the trace was marked first; the frequencies of the band; no "no data"). It stops
    the scan with `:SENSe:FSCan:SCAN:ABORt` and sets the trace mode to clear-write again (in the analyzer:
    `:INITiate:CONTinuous OFF` and `:TRACe1:TYPE WRITe`). This mode needs **swept or analyzer bands** (the plan
    refuses a stepped band: a 97 s scan would see each frequency one time, at one position) and a minimum of two
    positions. The plan gives a warning when fewer than five sweeps fit the motion. The `Motion` of each scan in
    the record gives the number of moves, the duration, the approximate number of sweeps and how accurately a
    point is put (the travel between two reads). Its `Positions` are the samples from which the finals started, in
    the sequence of the reads. The CSV of the scan gives the first-seen mast and turntable of each point
    (`first_seen_mast_m`, `first_seen_turntable_deg`).
  - **Each final starts at the position of its prescan maximum** (the run moves there). If a sampled position is
    out of the range by no more than the tolerance of the mover (400.02 cm at the 400 cm limit), it is the edge of
    the range. Then the operator maximises the final as before, with the receiver live on it. The
    `PrescanPosition` and `Position` of the final record the two positions. `MastM` and `TurntableDeg` are the
    positioner read immediately before the measurement (the columns of the Finals tab, `mast_m` and
    `turntable_deg` in `finals.csv`, the Mast · turntable column of the report). With `MaximiseEachFinal` off, the
    program measures the final at the prescan maximum, and the report says that it was not maximised more than the
    positions.
  - **Before anything moves:** the plan refuses a height out of the mast range (the range of the template, or
    1–4 m when the template has none), an angle without a turntable range or out of it, and a position that is
    listed two times. It tells how long the positions will take when that is more than half an hour. At the start
    of the run, the program reads the controller. A height out of its soft limits, a height out of its vertical
    limits (VL/VU) while V is measured, an angle out of the soft limits of the turntable, or continuous rotation
    on: each of these refuses the run with the reason. A station that has no mast set up (or no turntable, for
    angles) also refuses the run.
  - **Every move** is the bounded `GOTO` of `Sc99vMover` with all its checks, read back and recorded (`MastReadM`,
    `TurntableReadDeg`). **Stop**, STOP in the Positioner tab, Esc there, or Ctrl+C at the console stops the move in
    progress (`ST`, read back) and stops the run as aborted. A refused or failed move stops the run with the
    reason.
  - **The chamber is clear for the whole run:** the window asks one time before a run on the real controller (the
    jog then does not ask its own first-move question again), and `caffeinated-emissions run` asks at the console.
    A rehearsal on the simulated receiver with the real controller asks the same question, because the mast
    really moves.
  - **Time:** a stepped Frequency Scan takes approximately 6 ms for each point on the lab's MXE (96 s for
    30 MHz–1 GHz at 60 kHz). Thus four heights at one angle are approximately 7 min per polarisation on that band,
    and four heights at four angles approximately 26 min. The two bands of the 1–8 GHz example (5,201 and 8,801
    points) take approximately half that. A **swept** band (above) takes approximately one second for each
    position on 30 MHz–1 GHz: sixteen positions in approximately one minute. On the move, the time is the travel.
    A full turn of the turntable at each of two heights and the 1–4 m climb between them are approximately two and
    a half minutes for each polarisation at the fastest speed of the controller, with approximately 150 sweeps in
    max hold. The warning of the plan gives the estimate when it is more than half an hour.
  - **The record:** `Positions` per scan (asked and read-back, the highest point at each, the report of the
    receiver at each), a CSV per stepped position with the CSV of the scan, the position table of the report below
    the band and a *Positions* line in its header, and `prescan_position` in `finals.csv`. The first warning of the
    run says that Caffeinated EMC moved the prescan.
- **Verdict**, in sequence:
  - FAIL when a final is above its limit and the receiver reported nothing about it.
  - INCOMPLETE in these cases: a part of the prescan is above the lowest applicable limit with no final near it
    (increase `MaxPeaks`); the receiver reported an overload in a scan or final; an alignment occurred during a
    scan or final (its "… - CLEARED" message: an alignment starts the measurement again); a different condition
    that the receiver reported occurred in a scan or final; or a final is above its limit only because of the
    receiver's own noise (**not sensitive enough**). Before the finals of a band, the meters read the noise at a
    quiet point of the trace with each detector (`NoiseMeters`). A final that could not reach its limit with the
    noise of that detector subtracted (10·log10(10^(R/10) − 10^(N/10))) decides nothing. A final that is clear of
    the noise is valid, and this includes a FAIL. The `Sensitivity` of the scan and the warnings of the run name
    the parts where the corrected noise of the trace is not more than 6 dB from the limit for its detector.
  - PASS when each final is at or below its limit and each other prescan point is below the lowest limit. A peak
    reading below a quasi-peak or average limit is sufficient. Thus a template with a scan limit and no finals can
    pass.
  - PRESCAN ONLY when there is no limit for a decision. In other cases, the outcome (ABORTED, ERROR, BUS-FAULT,
    REFUSED).
- **Uncertainty** (`UncertaintyDb` per band, k = 2) is reported with the results. The program never uses it to
  decide them.

### The plan, against the measurement standards

`EmissionsPlan` does a check of each template against the measurement standards before the program touches an
instrument. [emissions-standards-review.md](emissions-standards-review.md) gives the reasons, with clauses.

| Refused | Warned |
|---|---|
| A quasi-peak final above 1 GHz | An RBW that is not a CISPR 16-1-1 bandwidth; not 1 MHz above 1 GHz |
| A quasi-peak band that spans two CISPR bands | A step of more than half the RBW |
| Quasi-peak at an RBW that is not the reference RBW of the band | A prescan faster than CISPR 16-2-3 Table 1 permits (the dwell per step of a stepped band; the sweep time of a swept band) |
| A negative sweep time, or a sweep time of more than the MXE's 4000 s | A swept band: the scan can fail to see an intermittent emission between sweeps (6.5.4) |
| A continuous prescan with a stepped band, or fewer than two positions | Prescan heights without the heights of CISPR 16-2-3 Table 4 for the distance (the Table 4 button of the editor); azimuths more than 90° apart; on the move, a travel of less than 1–4 m or less than a full turn (C63.4 8.3.1.1); the time of the max hold itself (6.5.2, C63.4 4.2.3 d) |
| A limit written for a distance that is not the distance of the template (no conversion) | A quasi-peak or average final dwell of less than 1 s |
| | Points of a factor coarser than ANSI C63.5 Table 2 (antenna factors; cable-loss and preamp tables against the same reference) |
| | A preamplifier in the chain (the lab must record its overload check) |
| | A template that stops before the range that FCC 15.33 / CISPR 32 Table 1 can ask for |
| | No measurement distance; no uncertainty; finals not maximised |
| | A mast named for a distance that is not the distance of the template |

## Reports: the lab's report templates

The report that the program issues when a run closes (report.html in the record) contains everything. In addition,
the run writes the **report templates** that are ticked in the test template ("Reports at close" in the template
editor), each to `CaffeinatedData\Reports\<record>\<report template>\`. It never writes them into the record: the
files and manifest of the record stay as they were at close. The page names the record and says when it was drawn.
The report templates are the lab's. You make them in **Settings → Reports** of the launcher (the same location for
radiated immunity and radiated emissions): a name, the persons that it is for, and a **layout**. The
layout is the blocks of the report in the sequence in which you read them, each with its settings. There are two
types of blocks. The first type is the sections that the page has (the verdict; identity — EUT, serial, job,
operating mode, supply, chamber, operator, station, receiver — the Test details go into the record now; times;
methods; the bands and settings as scanned; the scans; one chart over every band; a chart per band; the prescan
positions; the finals; the six highest; what was left over the limit; warnings; notes; equipment with serials and
calibrations; tables with hashes; the receiver read-back; the preliminary banner). The second type is the blocks
that any report can have as many times as necessary: a heading and a paragraph (the program fills placeholders
such as {EUT}, {Serial}, {Job}, {Date}, {Operator}, {Template}, {Outcome} from the record), the lab's logo, a page
break, and signature lines with the necessary roles. **Edit layout…** opens the editor. Drag a block to move it
(or press Alt+↑/↓). + Add puts a block after the selection. The eye hides a block, and the block is not lost. The
page, drawn from the newest record (or the current record), is adjacent to the outline in a WebView2 pane and
follows each change. A click on a section selects its block. **Open in browser** opens the same page for the last
look. Each lab starts with *Full report* and *Results*. Settings → Reports also holds the name of the lab, a line
below it, a footer and the logo file that each such report has. **Report…** on the run strip, or on a record in
the Records tab (and on any record in the Review tab of the radiated window), selects a report template. You can
change its layout for that one report, and you can keep the changed layout as the layout of the template. **As
PNG images** draws each chart with the window's own chart control, in print colours, at two times the size, into
`charts\` in the folder of the page. It puts them in the position of the vector drawing of the page. **Charts as
PNG only** writes only those images, for you to paste into the lab's own test report. If a test template names a
report template that Settings no longer has, the log says this and the program writes nothing. The command line
writes only the issued report.

## The order of a run, and what it costs

A run scans every band and polarisation first, then measures the finals. This sequence keeps the receiver in a
scan, and prevents travel of the positioner while there is no scan:

- **Band by band, the polarisations alternating**: band 1 H then V, band 2 V then H, and so on. The program sets up
  the receiver one time per band (approximately 4 s on the MXE). The antenna turns one time per band change, never
  two times in sequence.
- **The prescan's path walked from the near end**: the positions of a moving prescan (the turntable through its
  angles at each height, one climb of the mast) stop at the far end of the path. The next scan starts there and
  goes through the path in the opposite direction. Before this, the turntable turned back from 359° to 0° between
  each pair of scans: 20 s each on the rack's SC110V, with no scan in progress. The record keeps the positions in
  the sequence of the path and says "from the far end".
- **Both axes at once**: on the way to the first position of a prescan, and to the prescan position of each final,
  the mast moves and the turntable turns at the same time (two controllers, each with its own bounded GOTO and all
  checks). Thus the approach takes the time of the longer move, not the sum.
- **The finals from where the run stands**: first the polarisation in which the antenna is, then the other. First
  the band for which the receiver is set up. In a scan, the next point is the point with the nearest prescan
  position (the full travel of the mast counts as much as a full turn). The operator selects the points in the
  sequence of the template. The report sorts the finals by frequency.

The rack's trace of 2026-10-21 (four analyzer scans of 1–3.6 and 3.6–8 GHz, H and V, 389 s): 284 s with the receiver
in a sweep on the move, 60 s for the turntable to turn back between scans, 17 s to the first position, and the
remaining time for set-up, trace reads and the turns of the antenna. There are no return trips now. The first
approach takes the time of the longer of the two moves.

## The record

`CaffeinatedData\Results\Emissions\<date-time> <template>\` contains:

- `run.json` — the template, the EUT, the operator, the receiver's identity and address, the software version,
  every table used with its source file's SHA-256 and a content hash, each scan's settings as read back, the
  peaks, the finals, warnings and the outcome.
- `scan <band> <pol>.csv` — every point: frequency, reading, corrected level, limit, margin, and if it went to
  finals.
- `finals.csv` and `report.html` (one page, readable offline, with a chart per band).
  - The report gives the measurement distance, how the program gets a level (reading + antenna factor + losses −
    gains, each at the measured frequency), the uncertainty per band (reported, not used to decide), if the finals
    were maximised, and the mast and turntable by name and address.
  - Each final shows its prescan frequency and measured frequency, RBW and dwell, the contribution of each table,
    the position, and its notes (re-centred, long dwell, noise, overload).
  - The six highest emissions relative to the limit, per detector. When fewer than six are less than 20 dB from
    the limit, the report gives the noise level of each scan as an alternative.
  - Parts of the prescan above the limit that no final measured, when there are any.
  - `finals.csv` adds `prescan_mhz`, `rbw_khz`, `contributions`, `position`, `notes`, `prescan_position`, `mast_m`
    and `turntable_deg` (the position of the final: the positioner read immediately before the measurement).
- `manifest.sha256` — the hash of each file. The audit log records the folder and its verdict.

A rehearsal says REHEARSAL in its folder name and on its report.

The record is closed as the radiated and conducted records are: the audit log has a `session.closed` line with the
hash of the manifest, and the hash goes to the anchor folder when the lab has one. After the run:

- **A note** (the Records tab of the window, or Review → Add note) goes into `notes.log`, with date and signature.
  The program draws a numbered `report-amendment-NN.html` again from `run.json` and the scan CSVs, with the notes
  added. The report issued at close stays as it was. The program writes the manifest again, and logs and anchors
  the amendment. A record that does not verify now gets no addition.
- **Archive** (Review) moves the full folder to `CaffeinatedData\Archive\Emissions\<record>`. The program deletes
  nothing.
- **Verify** (Review, File → Verify records, `caffeinated-selftest --verify`) verifies each record in
  `Results\Emissions` and `Archive\Emissions`.

## Equipment and signal paths

A correction is a calibration of a **signal path**: the equipment through which a sweep was made. An antenna
factor is a path of one item. A cable loss is frequently a path of two or more items: of the lab's 92 cable-loss
tables, 45 name two or more cables and pads ("Storm cable RE002 + 100200-002, 4 m mast"). A preamp gain comes
"with blue cable". Thus the calibration belongs to the path, the path names its equipment, and a template names
the **path**. A new sweep is a new calibration of the same path: no template changes.

The **equipment register** is `CaffeinatedData\Equipment\signal-paths.json`:

```json
{ "Schema": 1, "Source": "hand-made",
  "Instruments": [ { "Serial": "RE002", "Model": "Storm cable 3 m", "RequiresCalibration": false },
                   { "Serial": "10000002", "Model": "ACL-6000", "Manufacturer": "ComPower", "RequiresCalibration": true,
                     "LastCalibration": "2026-08-27", "CalibrationDue": "2027-08-27", "Certificate": "…" } ],
  "Paths": [ { "Name": "3 m chamber · storm + mast cable", "Kind": "CableLoss", "Station": "3 m chamber", "Input": "Input 2",
               "Instruments": [ "RE002", "100200-004" ],
               "Calibrations": [ { "Id": "CL-2", "MeasuredOn": "2026-06-23", "ValidUntil": "2027-06-23", "Method": "in-house sweep",
                                   "Table": "3m Storm Cable (RE002) + 4m Mast cable (100200-004), X1 Under Floor, 2026-06-23", "Status": "current",
                                   "Instruments": [ "RE002", "100200-004" ] } ] } ] }
```

- The `Table` of a calibration is an emissions factor table in `CaffeinatedData\Tables` (imported from TDK, as
  before). The name of a per-polarisation pair has no "(H)"/"(V)". `Status` is `current`, `superseded` or
  `withdrawn`. `Method` is `in-house sweep` or `external certificate` (that of an antenna, with its `Certificate`).
- A path is a **slot** in the chamber ("the 3 m antenna cable run"), and it is possible to replace its cables
  through the years. The `Instruments` of each calibration tells what was in the slot at the time of the sweep.
  Thus a record is never incorrect about a sweep. When the list of the path does not agree with the list of its
  current calibration, the plan gives a warning ("swept through … the path now lists …") and the report tells
  through what equipment the sweep was made. The program does not compare a calibration that has no list.
- This file is the contract. Where a lab has an equipment database, the database writes the file. The fields above
  are the data that such a database holds for a path (its calibrations, each with the chain through which it was
  swept) and for its equipment. Caffeinated EMC itself never reads a database.
- An instrument is named by its serial: the serial of the manufacturer, or the lab's tag for a cable.
  `RequiresCalibration` is true for an item that has a calibration of its own (an antenna, a preamp, the receiver).
  A cable that was swept as part of a path needs none. `Condition` is the word of the equipment database:
  operational, suspect, damaged, out_of_service, lost.
- **A database is not necessary.** The station selects the source of the file (Settings → Equipment register, or
  `caffeinated-emissions paths --source`). There are three sources. The first is the local file alone, written
  manually. The second is a `signal-paths.json` in a different location, or the folder that contains one: a share
  on which the lab keeps it, or the folder where the export of an equipment database arrives. The program reads it
  at each start and copies it to the local file. Thus, when the share is not available, the station uses the copy
  and says this. The third is an import from a file, one time (`--import`, Settings → Import now), through the
  audit log.
- `caffeinated-emissions paths --init` writes a first register from the tables in CaffeinatedData (the tables that
  the lab's templates name, or all tables if they name none). It makes one path per table name without its date.
  Tables that are different only by date become one path with one calibration each (the newest is current; each
  is swept through the serials that the name of its own table contains). It reads serials and dates from the
  names, and gives a validity of one year. Each line is a guess that you must read and correct.
  `caffeinated-emissions paths` lists the register and its state.

**What the plan checks** when a template names a path (ISO/IEC 17025 6.4). Refused: a path with no current
calibration, a calibration that expired, a table that is not found or is of a different kind, an item that is
retired or not operational, an item that needs calibration and has no due date or is past its due date. Warned: a
calibration or an item that is due in 30 days or less; no validity stated; a serial that is not in the register;
an item calibrated after the sweep of its path (it is possible that the sweep is out of date); a path with cables
that are not those of the sweep of its current calibration; a table named directly (nothing to check); and each
problem of the register itself. At the start of the run, the program finds the real receiver by the serial in its
`*IDN?` reply and examines it the same way. If the receiver is not in the register, the program says this and does
not refuse it.

**What the record keeps:** each table used, with its path, the id, dates, method and certificate of the
calibration, the equipment in the path now and the equipment through which the calibration was swept; each item of
equipment with its calibration due date; and the source of the register. The report prints them as *Equipment and
calibrations*. The template editor gives the paths first, then the tables. The Plan pane shows the calibration and
equipment of each path.

## Not there yet

- **No automatic maximisation of a final.** A run moves the mast and turntable only through the prescan positions
  of its template, and starts each final at the best of them. The operator still does the search for the maximum
  of the emission (height and azimuth on the meters, CISPR 32 C.3.4) at the prompt, and the record says this. The
  moving prescan itself did not run on the real controller until now: the first run with positions is a rack check
  of `GOTO`, `PV`/`PH` and the vertical limits on the lab's SC110V.
- **The equipment register is hand-made or copied.** The equipment database does not write it at this time. When
  its export exists, the only change here is to set the source to the export folder.
- **Untested on the real MXE.** The commands are those of the manual, and the simulated receiver obeys them, but
  no Caffeinated EMC scan ran on the lab's unit until now. Firmware A.26 is newer than the 2014 manual. Keysight
  keeps the commands, but the first `check` and the first `run` are the proof.
- **Not validated.** After a first real run, we recommend that you do a run with TDK on the same EUT and setup,
  and the comb-generator check (`[share]\Comb Gen RE`). Compare the results
  point for point.
- No conducted emissions, and no bands above the range of the factor tables.

### The mast and turntable (Sunol SC99V): read-only status

The tower and turntable of the chamber are on a Sunol Sciences SC99V. **Each channel is its own GPIB device**, and
TDK's state files address them as tower `GPIB0::22::INSTR` and turntable `GPIB0::9::INSTR`. To look at them
(this changes nothing):

```
caffeinated-emissions check visa://TCPIP0::<ip>::inst0::INSTR --positioner tower=visa://GPIB0::22::INSTR,turntable=visa://GPIB0::9::INSTR
caffeinated-emissions check --positioner tower=visa://GPIB0::22::INSTR
caffeinated-emissions check --positioner virtual://sc99v
```

The second form looks at the positioner without the receiver, and the third form looks at the simulated
controller. Close TDK first, for the same reason as for the receiver: only one program can own the bus.

**Several masts.** The lab's controller has two masts (GPIB 22 and 30) and a turntable (GPIB 9). Give each its
name after the kind: `--positioner "mast 3 m=visa://GPIB0::22::INSTR,mast 10 m=visa://GPIB0::30::INSTR,turntable=visa://GPIB0::9::INSTR"`.
In the window, they are the **channels** of the station (Positioner tab → Channels; kept in the settings of this
PC):

- Each mast and turntable has a name, a kind and an address. An older settings file becomes one "Mast"
  (GPIB 22) and one "Turntable" (GPIB 9).
- **Find instruments…** has a Name column. Each Sunol channel gets its role, and a channel that is found again
  keeps the name that the station gave it. The program refuses two channels with one name.
- **A template selects its mast and turntable by name** (the Mast and Turntable boxes of the editor). When you
  select the template, the Positioner tab selects them, and a run takes them again at its start. The positions of
  the finals and the report name them (`mast '10 m' at visa://GPIB0::30::INSTR`).
  - Empty: the mast selected in the tab.
  - A name that this station does not have is a warning, not a refusal: it is possible that the template is from a
    different station.
- Check positioner reads each channel. STOP with no move in progress sends `ST` to each channel.
- The simulated controller has two masts (`virtual://sc99v-tower`, `virtual://sc99v-tower2`) and a turntable. They
  represent the first two masts and the first turntable of the station, in that sequence. Each channel prints its
identity, its position (height in m, angle in °), the antenna polarisation (tower only), if it moves and in which
direction, the soft limits of the controller, and any events. A channel that does not answer is reported on its
line, and the exit code is 2.

It also prints the set-up, where the controller has it (p.23):

- **Both channels:** the tolerance (`TOL` 0–2: the distance from a `GOTO` target at which the controller accepts
  that the move arrived) and over-shoot correction (`OSC`).
- **The tower:** the vertical limits (`VL`, `VU`), the mast heights between which the antenna can be vertical.
- **The turntable:** continuous rotation (`CR`). When it is on, the limits of the controller are off: the soft
  limits show as *NOT enforced*.

These are optional reads. The program asks them without the bus-recovery ladder, and a command error or no reply
means that the controller does not have that mnemonic. The program lists such a mnemonic as *not answered* and does
not ask it again.

**Where the commands come from.** No SC99V programming manual was found, on the share or from Sunol (its site now
redirects to AMETEK). The commands are those of the **SC110V manual**: Sunol Sciences, "Motion
Controller Model SC110V", SC110V-Ed.03, the lab's copy.
This is the same family, and a third-party copy of its command list has the title "SC99V_GPIB". The page numbers
below are those printed on the pages, and they agree with the PDF.

- **The dialect (p.14, §3.5.2).** A mnemonic alone **reads** (`CP`, `UL`), and a mnemonic with a number after it
  **writes** (`CP 125`). There is no `CP?`.
  - `CP <n>` defines the position again and does not move the positioner. It can make the position disagree with
    the hard limits (p.20, §4.1). Caffeinated EMC never sends it, and the tests hold each driver to a declared list
    of exact strings.
- **The guard.** The controller has no `SYST:ERR?`. Each reply counts only after `*ESR?` (p.15; bits on p.18)
  shows no command error (bit 5) and no query error (bit 2).
  - The program keeps bit 3 (not responding, or at a hard limit: E1), bit 4 (refused by a soft or vertical limit:
    E5/E6) and bit 7 (power on), and shows them as events.
  - A read of `*ESR?` clears it, thus `check` does consume those events. That is a read, and it changes no setting.

**Unverified, for the first rack check.** The lab's SC99V was not seen to answer any of these until now:

| Command | Source | What to confirm |
|---|---|---|
| `*IDN?` | p.15 | **Seen 2026-10-20.** The lab's controller answers `SC,110V,A,06` (turntable, GPIB 9) and `SC,110V,L,09` (tower, GPIB 22; GPIB 30 answers the same). It is an SC110V, the model of the manual from which the commands come. The pack matches `SC,110V` and also `SC,99V`. |
| `*ESR?` | p.15, p.18 | It answers 0–255 and clears. Is bit 7 (power on) set after the controller is set to on? |
| `*OPC?` | p.15, p.23 | **Seen 2026-10-21, and not reliable.** It answers `1` for a moment after `GOTO` before the mast starts to move, and `1` or `0` at random while the turntable turns at full speed (the trace: 1, 0, 1, 1, 0 … while `CP` increases 2.5° per poll). Thus the mover reads motion from the position alone. A move is complete when `CP` did not change (by more than 0.1) for half a second: it arrived if it is in tolerance of the target, or it is a stall after the controller's own 6 s. The antenna turned when `P?` said so for that time. The program still reads `*OPC?` before a move (and in Check positioner) as the controller's own statement. |
| `*STB?` | p.16–17 | Bit 0 is "moving" and bit 3 is "increasing". |
| `CP` | p.14, p.23 | The current position: cm for the tower, degrees for the turntable. How many decimals? (TDK reports cm to 2 decimals.) |
| `P?` | p.14, p.23 | Tower only: `0` for vertical, `1` for horizontal. What does a turntable answer? (The driver never asks it.) |
| `UL`, `LL` | p.23 | The soft limits as whole numbers. The program does not use the aliases `WL`/`CL`. |
| `TOL`, `OSC` | p.23; set-up L.11–L.12 (p.9) | Optional. Does the SC99V have them? `TOL` 0, 1 or 2 (cm or °); `OSC` 1 = on. |
| `VU`, `VL` | p.23; set-up L.7–L.8 (p.9) | Optional, tower only. The vertical limits, in whole cm. |
| `SP` | set-up p.9 | Optional read (the speed setting, 0–3), and the only set-up value that the mover writes: `SP n` before a `GOTO`, only when the template or the Positioner tab sets a speed (2026-10-23, item 14). Does the SC110V accept it through GPIB, and does `SP` read back the new value? What are the four rates on the lab's tower and turntable (the twin assumes 2.5/5/7.5/10 cm/s and 1.5/3/4.5/6 °/s)? |
| `CR` | p.23 and its footnote; §3.4 (p.13) | Optional, turntable only, but **the program does not move the turntable without it**. Confirm that `1` means continuous rotation off (limits on), as the footnote says. |
| the transport | p.14 | GPIB only. Does the reply end with a line feed and EOI? Does a rejected query send no reply (then the bus ladder reports a bus fault), or something else? |

**The move API (tested on the twin; used by the manual jog, and by a run through the prescan positions of its
template).** `Caffeinated.Drivers.Sunol.Sc99vMover` sends `GOTO <n>`, `PH`, `PV` and `ST` (all p.23). `Jog` is a
`GOTO` to the end of the range, and a release stops it with `ST`, read back. The moves of a run go through
`Caffeinated.Engine.Sc99vRunPositioner`, the same mover on the channels of the station. It also reads the soft
limits, the vertical limits and `CR` before the run. Thus a position that the controller would refuse refuses the
run first. Before any real use, do a check of these on the rack also:

- `GOTO`. The datasheets call TARGET part of an "expanded command set", thus it is possible that an older SC99V
  does not have it. The command table of the SC110V manual itself (p.23) lists it with the basic commands.
- `PH` and `PV`, and the E6 refusal out of the vertical limits.
- `ST`.

The mover's limits:

- **Mast:** the `Positioner.MastMinM`–`MastMaxM` of the template (1–4 m without them, the range that the standards
  scan), kept in the **travel** of the mast. The travel is that of the equipment itself, from the set-up of the
  station (Channels on the Positioner tab, per mast, kept on that PC; `--mast-travel lo-hi` for
  `caffeinated-emissions run`; 1–4 m until the station gives it). `MastTravel` in Core, `PositionerRange.Travel` in
  the mover: a template that asks for more than the travel of the mast is a `SafetyException` when the positioner
  of the run opens, before any move. The lab's masts travel 1–5.6 m (2026-11-04). The TDK import no longer clamps
  TDK's heights to 4 m, and makes the range of the template wider to include them.
- **Turntable:** only the `TurntableMinDeg`–`TurntableMaxDeg` of the template. Without them, the program never
  turns the turntable.

Before it sends anything, the mover refuses:

- a target out of those limits, or out of the controller's own soft limits;
- any move while the positioner already moves;
- a turn of a turntable with **continuous rotation on** (`CR 0`). The limits of the controller are then off (§3.4),
  thus the soft limits would not apply. The angle also wraps from 359.99 to 0, thus a `GOTO` could go the long way
  around the cables of the EUT;
- a turn of a turntable that **does not answer `CR`**, because it cannot show that its limits are on.

A move counts as arrived when it is in the tolerance of Caffeinated EMC (2 cm on the mast, 1° on the turntable), or
in the `TOL` of the controller when that is wider: with `TOL 2`, the controller stops at 88° for `GOTO 90` and
reports the move as complete. `TOL 0` does not make the tolerance of Caffeinated EMC itself smaller.

During a move, the mover monitors `CP`, `*OPC?` and `*ESR?`. On any error, it stops with `ST` and reads back the
stop with `*OPC?`. An error is any of these:

- a rejected command;
- a hard- or soft-limit event;
- the position out of the permitted range by more than the overshoot allowance (25° on the turntable, 10 cm on the
  mast; the controller's own soft limits always bound each move);
- a bus fault;
- a timeout;
- cancellation.

The lab's turntable overshoots its target by one or two degrees at speed 3 and stays there (2026-10-21: `GOTO 0`
stopped at −1.25°, and `GOTO 359` one time continued to 380 while the program still trusted `*OPC?`). Thus the
mover sends again a move that stops near its target, in the allowance (a maximum of two times). The move arrives
when the position stayed in tolerance for the settle time. The move record counts the corrections. A turntable
that is out of the template range at the start (at −20.75°, for example) is moved into the range and not stopped
at the first poll: the range monitor operates only when the position is farther out than its start position plus
the allowance.

The mover never sends `UP`/`DN` (they continue to a limit), and never writes a limit, the position or any set-up
value (`CR`, `TOL`, `OSC`, `VU`, `VL`). It writes the speed (`SP 0–3`, set-up p.9) only when the template or the
Positioner tab sets one, and reads it back before the `GOTO` (the lab's list of 2026-10-23, item 14). The sample
program of the manual itself (§5.2.1) writes `CP 0` and `UL` and then sends `UP` to move. Caffeinated EMC does not
move that way.

**The twin** (`virtual://sc99v-tower`, `virtual://sc99v-tower2`, `virtual://sc99v-turntable`) follows the same
manual. Its assumptions are part of the rack check:

- the `*IDN?` reply `SC,99V,0,SIM`;
- speeds of 2.5/5/7.5/10 cm/s for the tower and 1.5/3/4.5/6 °/s for the turntable (SP 0–3);
- a 4 s polarisation turn;
- a turntable that rejects `P?`/`PH`/`PV` (and `VU`/`VL`) as a command error, and a tower that rejects `CR`;
- set-up values of `TOL 1`, over-shoot correction on, vertical limits 100–400 cm and continuous rotation off.

`rehearse` uses the twin: at each prompt, the simulated operator turns the antenna and sets the mast to its lowest
height, and the driver reads back the state of the twin. With prescan positions in the template, the run moves the
first mast of the twin and its turntable itself. The receiver twin reads each of its emissions strongest at one of
the positions (6 dB per metre and 1 dB per 10° away from it). Thus the rehearsal shows that the run keeps the
maximum.

A trace of TDK while it controls the controller would give the exact bytes, as the 2020 trace did for the MXE.
Capture it with NI I/O Trace on the emissions PC, while TDK moves the tower and the turntable one time each.

## The lab's list of 2026-10-23

The second round of recommendations (`recommendations.txt` on the lab's share), one row per item: what
changed (the CHANGELOG has the detail, one entry per item), what the rack must confirm, and what the lab must
decide. Each rack check is written for one run to answer it. Each question includes the proposed answer.

| # | The item, verbatim | What changed | Rack check | For the lab to decide |
|---|---|---|---|---|
| 1 | check that auto dwell and sweep are issuing to the analyzer | They were not: the trace of 2026-10-22 12:55 shows `SWEep:TIME:AUTO ON`, the analyzer's own 34.7 ms read, then `SWEep:TIME 2.6` written, and that write sets auto to off. Now a blank sweep time keeps Sweep Time Auto (and the Dwell Time Auto of the smooth scan) ON. The program reads back the two autos and records them, and the run says when the auto time is below the minimum of CISPR 16-2-3 Table 1. | Do a run with a template that has a blank sweep time (the analyzer example). On the MXE, the Sweep Time softkey reads *Auto* during the scan. In *Receiver settings (read back)* of the record, the band says `sweep_time_auto on` and `scan_time_s` near the analyzer's own time (approximately 0.035 at 1–3.6 GHz, 1 MHz RBW, 5201 points). The warnings of the run say that it is below the 2.6 s of Table 1. | — |
| 2 | change limit line colors (per limit in settings) + descriptions or file name | Settings → Emissions: a colour and a label for each limit line. The chart draws each line in its colour, with its label at its right end and in the legend. Lines without a setting get the palette and their file name. | — | — |
| 3 | maxhold not resetting every 5 sweeps | That is by design on the move, and the program now makes sure of it: the trace of 2026-10-22 shows that the hold grew for 39 s (approximately 15 sweeps of 2.6 s) and did not decrease. The maximum across the full travel is the scan, and the program reads from it where each point was first seen highest. The run now sets the Avg Mode of the analyzer to Exponential before the hold starts and reads it back, and the record says this. (In Repeat, the analyzer clears the hold each 5 sweeps. A receiver that stayed in Repeat would lose the maximum of the travel.) The 5 sweeps apply at a fixed position (one single sweep of 5, then the trace). | Do a moving prescan: the hold count of the MXE increases to 5 and stays there, the trace never decreases while the mast and turntable travel, `:SENSe:AVERage:TCONtrol?` answers EXP, and the scan line of the record says "never cleared". Then use a template with *Stop at each position*: at each position, the trace starts again and holds 5 sweeps. | Was a hold that starts again each 5 sweeps necessary somewhere? Proposed: no. On the move, the hold continues through the travel (the program now makes sure of this). A hold per position is the *Stop at each position* motion. If the lab wants the screen of the receiver to show that the hold is cleared between positions on the move, say this, and the run can clear it at each listed position as an alternative. |
| 4 | preamp default to allband | When a band sets the internal preamp to on, it is the full-band preamp of the MXE by default (`:SENSe:POWer:RF:GAIN:BAND FULL`, in the EMI application and the analyzer, read back). In the band editor, you can select the low-band preamp (to 3.6 GHz) intentionally, and the plan gives a warning of it on a band above 3.6 GHz. The record says which preamp. | Do a run with the 1.8–8 GHz example and the internal preamp on: the Amplitude › Internal Preamp softkey of the MXE reads *Full Band* during the scan, `:SENSe:POWer:RF:GAIN:BAND?` answers FULL, and the 3.6–8 GHz levels are no longer low by the gain of a preamp. A receiver without the full-band option refuses the run with the reason (then select low band in the band, or an external preamp). | — |
| 5 | check for analyzer alignments at start and then offer the option to align then turn off auto alignment | Before a real run, the program reads the alignment state (`:CALibration:AUTO?` and the alignment-needed bits of `:STATus:QUEStionable:CALibration:CONDition?`) and logs it. (The program never sends `:CALibration:EXPired?`: it does the expired alignments and does not report them.) Only when an alignment is overdue, the window gives these answers: Yes = Align Now, All, then run with auto align off; No = run with auto align off; Cancel = do not start (the console gives the same answers plus "run as it is"). With auto align ON/PARTial and no alignment overdue, the program sets auto align to off for the run without a question (the lab, 2026-10-23). At the end, the program sets auto align again as it was (the record says this). Check receiver shows the state. | The first real run: `:CALibration:AUTO?` answers ON/PART/ALER/OFF as System › Alignments of the MXE shows it. The alignment-needed bits of `:STATus:QUEStionable:CALibration:CONDition?` read clear on an aligned receiver, and are set after an alignment becomes due (no answer is "cannot say"). Yes does Align Now, All in one or two minutes, and `:CALibration:ALL?` answers 0. During the run, the MXE shows Auto Align Off and no "+64/+1066 Align … required" advisory shows. At the end, Auto Align is as it was before, and the warnings of the record say this. | — |
| 6 | whittle down text further | Nothing changed at this time: the selection of the text is a decision of the lab. Thus the proposal is below, and the cut waits for the answer. | — | **Proposed cuts, each with a one-line answer:** (a) the chips of the run strip: remove *finals maximised by the operator* (the default; show a chip only when it is OFF), and move *prescan ≈ N min* and the mast/turntable names into the tooltip of the ready chip. This leaves ready · standard · polarisations · one chip per band · finals · motion; (b) the Plan pane: the *corrections* line below each band only when a preamp table is not found or the internal preamp is on, and the warnings behind an expander that shows their count; (c) the pause bar: the title and the buttons only, with the two-sentence text as the tooltip of the button; (d) the final-points panel: the key hint ("Walk the trace with ← →…") into the ⓘ tooltip, and the shorter title "Choose the final points (N suggested, M over)"; (e) the template editor: the hint sentence below each card title (corrections formula, limit, finals, reports at close, bands) as the tooltip of the title, but keep the two sentences that tell what the run will do (positioner, scan); (f) the Run confirmation: one paragraph (what runs where, TDK open or not, chamber clear) with the PRELIMINARY line, and the other text in the Plan pane. Proposed answer: (a)–(e) yes, (f) no, because the Run dialog is the one text that the operator must read. Say which cuts you accept, and name any other text that was an obstacle at the chamber. |
| 7 | second analyzer tab in template set up for all analyzer settings | The right pane of the band editor has two tabs: **Band** (range, RBW, step, scan type and presets, dwell, corrections, limit and peaks, finals) and **Analyzer** (attenuation, the internal preamp and its band, the scan detector, the reference level — now a per-band setting, TDK's 100 dBµV when empty — the sweep time, the VBW, the sweeps held), with a line about the settings that are set at each run in all cases. | — | Is anything absent from the Analyzer tab? The tab lists the settings that Caffeinated EMC sets at each run (EMI application, dBµV, CISPR bandwidths, the three detectors of the meters, corrections off, Avg Mode on the move). You cannot select them. |
| 8 | right click on candidates box to delete unselected candidate | A right-click on the chip of a candidate gives *Remove this candidate* (available only while the candidate is unmarked; a marked candidate tells you to unmark it first, a measured candidate stays) and *Remove every unmarked candidate* (the marked candidates become the list of finals to measure). Delete or Backspace in the chart removes the chip on which the cursor is. The cursor moves to the next chip and the chart removes the marker. Only the suggestion is removed: the trace and record of the prescan keep each point. | — | — |
| 9 | auto selector refinement options in system settings. per ban references, | Nothing changed at this time: the lab decides what Auto-select must mark. Today it marks each point that the prescan suggested (the *Max peaks* of the band nearest the limit, in its *Within dB*). | — | **Proposed:** Settings → Emissions gets an *Auto-select* group: (1) mark the suggestions that are not more than [N] dB from the limit (default: the *Within dB* of the band itself), (2) a maximum of [N] per band and polarisation, worst margin first (default: the *Max peaks* of the band), (3) always mark each point above the limit (on), (4) also the [N] highest levels with any margin (off). Each defaults to the number of the band itself. Thus the template stays the reference and Settings only makes it tighter. The numbers of the band itself are the "per band references", as read here. Say which of the four are necessary and their defaults, and if "per band" means the bands of the template or the CISPR bands (A/B/C/D). |
| 10 | prescan plot/report printing | **Print…** on the Chart tab prints the chart as shown (the selected band, vs limit as set; the live run or the opened record) through the standard print dialog, with landscape proposed, in print colours below a title line: template, EUT, verdict, date and time, operator. The report page has a Print button at its top right (not on the paper itself). The preview of the layout editor does not have it. A PDF printer makes a file in the two cases. | — | Is a printed chart per band necessary on the Chart tab, or the full run on one page as now? (One page as shown; Show first shows only one band.) |
| 11 | report modifying, table settings(columns, decimal points, twr tt positions...), block options for what it includes | Nothing changed at this time: the blocks of the report already take settings in the layout editor (Settings → Reports → Edit layout…: the outline on the left, the settings of the selected block on the right). Thus the question is which settings each block gives. | — | **Proposed:** the *Final measurements* block gets Columns (ticks: reading dBµV, factors and their breakdown, level, limit, margin, limit line, RBW · dwell, mast · turntable, prescan point, position and notes), Decimals (1 or 2), Sort (frequency / margin / band then frequency) and Group by band; *Prescan positions* gets Columns (read-back, highest level, receiver) and one table per polarisation; *Six highest* gets How many and Per detector / overall; *Identity* gets its fields as ticks; the chart blocks get Height and Show the finals' limits. Say which columns are necessary for the lab's test report (TDK's set?) and 1 or 2 decimals for levels and margins. With the answer, the blocks get those settings. A *choice* setting type is the one new part of the editor. |
| 12 | launcher should be able to be closed | If you close the launcher while a tool window is open, the launcher goes out of view (Caffeinated EMC stays open in the tool windows). ⌂ in any station bar shows it again. Caffeinated EMC closes when the last tool window closes, or when you close the launcher with no tool window open, through the old guards. | — | — |
| 13 | launcher settings menu should not hold progams (prevents dragging, minimizing, using) | Settings is now a window of its own, not a modal dialog (in WPF, a modal dialog disables each window of the process). You can use the launcher and the tool windows while it is open. Only one Settings window is open at a time. Save and Cancel close it, and the save applies from its Closed event. | — | — |
| 14 | template and positioner settings for moving speed of mast and TT | `Sc99vMover.Speed` writes `SP 0–3` and reads it back before each move when it is set (refused out of 0–3 or by a controller that does not have it; then nothing moves). The template has a speed per axis (*Station names, limits and speeds*), the plan does a check of it, and the time estimate follows it. Check positioner reads the speed. The *Speed* boxes of the Positioner tab hold the station's own speed per axis (kept on this PC): the jog moves at that speed, and the positioner of a run gives each mover the speed of the template, or the speed of the station if the template has none. Empty in all locations = the controller as it is. | A template with mast speed 1: the log shows `SP 1` before the first `GOTO`, the controller answers `SP` as 1, and the 1–4 m climb takes approximately two times as long as at the 3 of the front panel. Compare the rates of the twin (2.5/5/7.5/10 cm/s, 1.5/3/4.5/6 °/s) with those of the lab. If the SC110V refuses `SP` through GPIB, the move is refused with the reason. Then the speed stays a front-panel setting and the fields are removed. | — |
