# Radiated emissions: the TDK tables and the MXE receiver

This document describes the first parts of radiated emissions (RE) in Caffeinated EMC. The first part is the
import of the lab's TDK Emissions Lab factor and limit files as Caffeinated EMC tables. The second part is a
**read-only** driver for the Keysight N9038A MXE EMI receiver, with its simulation twin. Nothing here runs a
scan or moves a mast. TDK Emissions Lab stays the tool for emissions tests until an RE engine exists and is
validated.

All the data below comes from TDK's files, TDK's user manual and the lab's own data. TDK's program was
not decompiled. The manual says that the software is furnished under licence, and this work did not
make a decompile necessary.

## Where TDK keeps things (lab share, 2026-10-16)

| What | Where |
|------|-------|
| User manual (v11.x, 282 pp) | `[share]\TDK Emissions Lab User Manual.pdf` |
| Factor and limit files | `[share]\TDK Factors and Limits\` (one folder per kind: `Transducer(.trf)`, `CableLoss(.clf)`, `PreampGain(.pag)`, `LimitLine(.lim)` …) |
| Test templates (`.set`) | `…\TDK Software\Emissions Templates\` |
| Run data | `…\TDK Software\Data\<date>\`: `.set` (binary, `TDKSTDEM`), `final.xml` (readable: devices, factor-file paths, RBW, detectors, tower/turntable), `.pkd` (tab text: Freq Pol EMI Ang Ht), `final TableN.txt` (tab text, every correction column) |
| An NI I/O Trace of TDK driving the MXE (2020) | `…\TDK Software\Error Report\FinalError.nitrace` |

## The factor and limit files

The manual specifies one format for all of them: a frequency in **MHz**, a tab, a value in **dB**, one
pair on each line. The values are positive "even though they represent a loss". `TdkFactorFile` reads
that format. The lab's ~840 files also contain:

| Seen | Caffeinated EMC |
|------|--------|
| spaces instead of tabs, or both on one line | accepted |
| a header `Freq H V` / `Freq X Y Z` (one column per polarisation or axis) | one table per column, named `<file> (H)` |
| several value columns and **no** header (`SAMPLEDU.TRF`) | refused: the program could only guess the meaning of each column |
| a decimal comma (`13,4`, one NSA file) | refused |
| empty files, frequency 0 (`No Transducer.trf`), `2+03` | refused |
| a frequency written two times in a factor file (cable and preamp files join two calibration sweeps at 30 MHz, 1 GHz, 18 GHz: `30 24.26` then `30 24.18`) | a **step**: each sweep applies on its own side. *At* the joint, the program uses the value that gives the worse result (larger loss or antenna factor, smaller gain). The import log lists each joint |
| a frequency written more than one time in a limit file (steps, FCC restricted bands at 1000 dBµV/m outside the bands) | a step: the first value applies below the frequency, the last value applies above it, and the **lowest** applies at the frequency (CISPR 32 / FCC: the lower limit applies at a transition) |
| frequencies that go **back** | refused, never sorted: see below |

Interpolation is linear in dB over log frequency, as in all of Caffeinated EMC (`SteppedTable`). The
program refuses a frequency outside the table.

### The sign of each factor, and the check against TDK

The extension gives the kind, and the kind sets the sign (`EmissionsFactorKind`):

| Extension | Kind | On the reading |
|-----------|------|----------------|
| `.trf` | antenna factor (dB/m) | added |
| `.clf` | cable / path loss (dB) | added |
| `.pag` | preamplifier gain (dB) | subtracted |

`EMI (dBµV/m) = receiver (dBµV) + AF + cable − preamp`. This was compared with TDK's own final table for
a 3 m, 30 MHz–1 GHz run with preamp (2026-10-15, seven peaks). The imported tables give TDK's cable and
preamp columns exactly. They give TDK's antenna factor to ±0.01 dB **when the factor is taken at TDK's
"Freq (Max)"**. That is the frequency at which the final measurement stopped (39.88464 MHz), not the
frequency of the prescan (40.02 MHz). At the prescan frequency, one point is different by 0.09 dB. A
Caffeinated EMC final-measurement engine must apply the factors at the measured frequency, as TDK does.

These kinds are not imported yet, and the log says so:

- `.flr` (filter response: the manual does not give its sign);
- `.fac` (amplitude response: the lab uses it for attenuators, the manual for a gain);
- the conducted and NSA kinds (`.lsn`, `.tri`, `.acl`, `.nsa`, `.mcp`, …).

A limit file does not give its unit (`LimitLine.Unit` stays empty until a person sets it).

### Problems found in the lab's files (2026-10-16)

The import refused these files. Each one is a data problem that the lab must correct at the source,
because TDK reads the same files:

1. **FCC 15 restricted-band limit lines** — all four (`3m`/`10m`, `Class B`/`non-Class A`): the line
   `152.52475 43.52` follows `156.52475 1000`. The FCC restricted band is 156.52475–156.52525 MHz. Thus
   the correct line is `156.52475 43.52`. With the line as it is, TDK draws a slope from 156.5 MHz back
   to 152.5 MHz.
2. **CISPR 25 ALSE limit lines** (classes 2, 3 and 5, peak and average): 1849.999 MHz follows the band
   1803–1882 MHz. These are two bands that overlap, written one after the other. CISPR 25 conducted
   probe class 3–5 peak lines do the same at 26 → 22 MHz.
3. An old cable file (`CableLoss(.clf)\Old\3m Cable Loss … 2025-10-01.clf`) contains two sweeps, one
   pasted after the other (… 0.62 MHz, then 0.01 MHz again).
4. Five names belong to files with different contents in different folders (e.g. the Boeing D6-16050-4
   RadEMI limits, `High Freq Preamp and 3m Cables`). The import refuses them until only the current
   file has the name. Byte-for-byte copies import one time.

The import does not read folders with the name `dnu` / `Do not use`.

### Running it

```
caffeinated-import --tdk "[share]\TDK Factors and Limits" <CaffeinatedData>
```

The 2026-10-16 run imported 101 antenna factors, 92 cable losses, 48 preamp gains and 457 limit
lines. It refused 30 files (all of the files above, and TDK's own sample files). It wrote
`CaffeinatedData\Tables\*.factor.json` / `*.limit.json`. Each table records its source file and the
SHA-256 of that file. An import never overwrites a table that is already in CaffeinatedData, and the
audit log records each write.

## TDK's test set-ups (.set) as templates (2026-10-24)

TDK keeps a test as a `.set` file (the lab's files are under `TDK Software\Emissions Templates`). The file
holds the ranges of the test, the devices and receiver settings of each range, and the limits. A test is
usually two files in one folder: the file of the prescan (`<name>.set`) and the file of its finals
(`<name> final.set`, "Final" in any case and place). `Import TDK…` (and
`caffeinated-import --tdk <folder> <CaffeinatedData>`) now also reads them and writes one emissions template
for each test (`CaffeinatedData\Templates\<name>.emissions.json`). It never overwrites a template that is
already there. Code:
`Caffeinated.Data.TdkImport.TdkSetupFile` (the reader), `TdkTemplateImport` (the mapping), `TdkSetupVerify` (the check).

### How the file was read

A `.set` is MFC object serialisation (it starts with the version, `21.25.00.00`, and `TDKSTDEM`). There is no
published layout. Each TDK run writes an `.xml` report adjacent to the `.set` that it ran. The report gives
the receiver settings of each range in full (`NumberOfSweeps`, `RBW`, `VBW`, `SweepMeasurementTime`,
`Detectors`, `FinalMeasTime`). The layout was decoded against those pairs from TDK's Data folder (19,530
reports; one run for each different receiver set-up, 233 runs):

| In the file | What it is |
|---|---|
| The header's strings | the notes (the string before `Notes:`), the custom entries (`Test title:` …), the limit files (`.lim` paths, the first is the prescan's) |
| Near the end: a count, then per range start, stop, step (doubles, Hz) and the step method (int32: 0 linear, 2 a frequency file, 3 the peaks of the last prescan) | the range list |
| Each range's receiver: a word array `09 00 29 05 2a 05 … 31 05` (the same in every file), then | +4 the input (index into the file's own list: `1, EMI, AC`, `2, EMI, AC`, … `1, EMI, DC`), +5 the RBW, +6 the VBW, +8 the sweep time, +9 the final time (indexes into the lists stored just before, which differ between TDK versions), +14 the number of detectors, +15 the sweeps (16-bit), +47… the detectors (0 PEAK, 1 AVG, 2 QP, 3 RMS, 4 CISPR AVG, 5 CISPR RMS) |
| Each range's devices, between its `Range Options` and the next | the antenna's name (after `none`), the factor files (`.trf`, `.clf`, `.pag`, `.flr`) |
| After the first `Tower` | the mast: highest, horizontal and vertical lows, step, fixed position (m, 20 bytes apart) |
| The first graph's frequency axis (MHz) | the test's span, where the graph holds it |

`caffeinated-import --tdk-verify <folder>` does the check again on any folder of runs (each `.set` with its
report). The result: 211 runs, **354 ranges, each report range found, each field in agreement** but three. All
three are in two old files (a 2020 final time, a 2023 DO-160 RBW and VBW, whose lists are different). The
device files also agree: each preamp file that a range names is in the report of its run (176 of 176).

The **mast's method** is the first of two int32 ids, some hundred bytes after the values of the tower:
0x06E2 fixed, 0x06E3 range (stepped low to high), 0x06E4 continuous. `--tdk-verify` compares it with the
tower Method of the reports: 209 ranges, and all agree.

The turntable has an id by the same scheme (the second of a pair after its values). Its values have the
layout of the mast: stop, start, a second start, step, position, 20 bytes apart. TDK's reports never record
the turntable. Thus the reader reads the turntable by that analogy, and this is not checked. All 131 of the
lab's templates hold 0–360° (107 continuous, 15 range by 90° — the manual's own example —, 9 fixed).

The numbers after the limits (−6, 8, 3, 120, 10 …) look like TDK's peak search (its 6 dB acceptance offset,
10 peaks). They are the same in all 117 current templates, and Caffeinated EMC's defaults agree. A template
does not embed the points of its limits (only the `.set` of a run does). The limits come from
CaffeinatedData by name.

The reader does not take the **attenuation, internal preamp and reference level** of the receiver, because
they are not in a `.set` (TDK keeps them in its analyzer states).

The reader refuses a file, with the reason in the log, when the file has:

- no receiver (cable calibrations, antenna patterns);
- no range list;
- a range list that does not pair one to one with its range set-ups.

TDK keeps one set-up for each range of the test. Where its list holds more ranges than set-ups, the span of
the graph selects the ranges of the test. Where the span cannot select them, the reader does not guess.

The reader does not read folders with the name `old`, `old …` or with `DNU`. A test with no antenna factor
is not a radiated test (conducted, site attenuation).

### The template

- Each range is a band **in the analyzer** (TDK's prescans sweep the Spectrum Analyzer application of the MXE).
  The band has: start, stop and step, RBW, VBW (Auto = the coupling of the analyzer), sweeps, sweep time
  (Auto = the receiver sets it), the detector of the prescan (PEAK, as in TDK's prescans), and the limit of
  the prescan as the scan limit.
- **Finals**: the detectors of the finals' set-up for the same range. Each detector is compared with the
  final limit whose name contains it (`PK`/`Peak`, `Avg`/`Average`, `QP`). The time is TDK's final
  measurement time (5 s in almost all runs since 2025). Since 2026-10-24, each TDK detector has its
  Caffeinated EMC detector: PEAK, QP, CISPR AVG, AVG (average), RMS (the power average of the analyzer) and
  CISPR RMS (RMS-average).
- **Tables** by the names that `Import TDK` gives them (the file names): the antenna factor, the cables and
  preamps, and the **filters**. A `.flr` filter response is a filter loss (positive = loss, added as a cable
  loss is). The lab's RS high-pass reads 74.8 dB at 1 GHz, its stopband, and 1.4 dB at 16 GHz. TDK's tables
  show it in this way in their "Filter" column. A `.fac` amplitude response is still not imported (gain or
  loss is not known), and the description says so.
- The **coupling** of the band, from TDK's input selection (`1, EMI, DC` → DC: its loop-antenna tests below
  30 MHz).
- The **prescan positions** from TDK's mast and turntable:
  range → the heights low to high by its step, the angles start to stop by its step (360 is 0);
  continuous → a prescan in motion (max hold during the motion);
  fixed → its one height or angle.
  The positions stay in the 1–4 m mast range of Caffeinated EMC. The turntable range of the template comes
  from TDK's range.
- **Finals maximised automatically** where TDK's finals move the mast or turntable continuously (its usual
  finals): the *Maximise automatically* of the template, across TDK's ranges, without the prompt to the
  operator (as in TDK).
- The **RF input** of the band, as TDK has it (Input 2 where the prescan or the finals use it).
- The settings that Caffeinated EMC makes and that TDK's `.set` does not hold: input attenuation 10 dB, the
  internal preamp off.
- The **description** of the template says, line by line, all of the items above that apply to it. TDK's own
  notes come first. **Review each template in the editor before you run it.**

### What the lab's set-ups and reports say

From the 2026-10-24 decode (the lab's Data folder: 7,195 prescans, 12,012 finals):

- **RF Input 2.** TDK measures the **30 MHz–1 GHz ranges of the 10 m chamber** (the heliax cable) on RF
  Input 2 of the MXE: each 10 m template, and 20 of the 30 decoded 30 MHz–1 GHz runs. The 3 m chamber and all
  ranges above 1 GHz use Input 1. Until 2026-10-24, Caffeinated EMC selected Input 1 for each run. Thus a
  Caffeinated EMC run in the 10 m chamber would have measured the incorrect input. Now each band has its
  **RF input** (`RfInput`, 1 or 2; the Analyzer tab of the editor). The import sets it from TDK's set-up. If
  the prescan or the finals are on Input 2, the band is on Input 2, and the description says so.
- **Sweeps and times.** Prescans hold 5 sweeps (6,251 of 18,070 ranges) or 1, sweep time Auto in 94 %; finals
  5 s (11,692 of 18,070).
- **VBW.** 1 MHz at 120 kHz RBW, 3 MHz at 1 MHz, 30 kHz at 9 kHz.
- **The mast.** Prescans step it: 1–4 m by 1 m in the 3 m chamber, 1–5.6 m by 1.53 m in the 10 m chamber.
  Finals maximise it continuously. The mast range of Caffeinated EMC is 1–4 m.
- **Above 1 GHz.** The current template (`3m 1G - xG, no Tx, CA & CB 10-23-25`) runs 1–3.6 GHz and
  3.6–18 GHz with the external preamp `3115-PA 100001, Orange …`. Its own note says "no PA" on 1–3.6 GHz,
  but its devices and 45 of 75 recent 1–3.6 GHz runs say the opposite. It uses the cable `3m Storm Cable,
  RE002 + BSight Mast cable (100400-001), 2025-07-18` and the horn `ETS-Lindgren 3117 Horn SN00000003`.
  Some runs have an RS high-pass filter above 3.6 GHz.
- **Limits** are embedded in a `.set` (the points and also the file name). Caffeinated EMC takes them by name
  from the imported tables.

## The MXE receiver (read-only)

`Caffeinated.Drivers.Keysight.MxeReceiver` reads, and never sets, these items: the application (`EMI` or
`SA`), the amplitude unit, if the receiver sweeps continuously, scan table 1 (start, stop, RBW), final
detector 1 and its dwell, and the marker with its reading. In EMI mode the reading is the meter at the
marker. In SA mode it is the analyzer marker.
Its full vocabulary is `MxeReceiver.Queries`, and a test makes sure that it uses nothing else. It refuses a
profile that has init commands or that asks for an error-queue drain. Each reading goes through the guard
layer (a clean `SYST:ERR?` after the reading).

Readings have the unit that the receiver gives (`ReceiverLevel`). `ToDbuv()` converts dBm across 50 Ω
(+106.99 dB) and refuses all other units.

The source of each query:

| Query | Source |
|-------|--------|
| `:INSTRUMENT:SELECT?`, `:INITIATE:CONTINUOUS?`, `:SENSE:FSCAN:SCAN1:BANDWIDTH:RESOLUTION?` (answered `1.000000000E+06`), `:CALC:MARKER:X?` / `:Y?`, `:CALC:FSCAN:MARKER:FUNC:MAM?` | sent by TDK to this MXE and answered (2020 trace) |
| `:SENSE:FSCAN:SCAN1:START?` / `STOP?`, `:SENSE:FSCAN:FINAL:DETECTOR1?` / `:DWELL?`, `:CALC:FSCAN:MARKER:X?` | query forms of setters TDK sent: **verify on the rack** |
| `:UNIT:POWER?` | X-Series amplitude unit: **verify on the rack** |

The lab's own radio-measurement tool connects
to the MXE as `TCPIP::<ip>::INSTR`. Thus the transport of the profile is `visa://TCPIP0::<ip>::inst0::INSTR`.

The 2020 trace also shows TDK's failed final scan. It sent `:SENSE:FSCAN:SCAN1:STOP 18000000:FSCAN:SCAN1:START 3600000000 HZ`:
two commands joined with `:` and not with `;`, and a stop below the start. `ReadScan` refuses a scan table
in that condition and does not report it as a scan.

### The twin

`VirtualMxe` (`virtual://mxe`, LAN-only and thus not on the simulated bus) holds the state of the receiver
and a spectrum (noise floor + narrowband emissions in dBµV). It answers in the X-Series style
(`+1.200000000E+05`, `POS`, `+0,"No error"`) and accepts TDK's setters. Thus a later driver that writes can
be tested against it. It makes one assumption: an FSCAN header in SA mode gets −113. The device pack
lists that as an item to confirm, together with the unverified query forms.

## Next

The scan itself is now `caffeinated-emissions` ([emissions-scan.md](emissions-scan.md)). These items remain:

1. On the rack: `caffeinated-emissions check` in the two modes, if possible together with a new NI I/O
   Trace of a current TDK run. That confirms the query forms and the transport of today.
2. A positioner driver (Sunol SC99V tower and turntable): read-only first, then motion behind an
   interlock.
3. Validation against TDK and the lab's comb-generator checks (`…\Comb Generator\Comb Gen RE\2022–2026`).
