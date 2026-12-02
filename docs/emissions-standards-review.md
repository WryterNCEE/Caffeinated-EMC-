# Radiated emissions against the measurement standards (review, 2026-10-20)

Caffeinated EMC's radiated-emissions procedure (`caffeinated-emissions`, the Emissions window) was compared with the
measurement standards that the lab uses. For each standard, this page says what the standard asks for (in our own
words, with the clause), what Caffeinated EMC now does about it, and what remains for the lab. **The texts of the
standards stay on the share** (the lab's standards library): read the clause there. Nothing here is a quotation.

Caffeinated EMC radiated emissions stays **preliminary**: not validated, not on the scope, not for a test report. This review
makes the procedure follow the standards. It does not validate the procedure.

## Which editions

- **ANSI C63.4:2014** is the edition that the A2LA scope names. Thus it is the edition that was checked.
- **CISPR 32, CISPR 11, CISPR 22 and ICES-003** are listed without a date. Thus the current editions apply. The
  CISPR 32 of the library does not have its 2019 amendment.
- **The CISPR 16 parts of the library (16-1-1, 16-2-3, 16-4-2) are older editions** than the current editions. The
  clauses cited below are the clauses of those older editions. Get the current editions before Caffeinated EMC
  emissions is considered for the scope. The share does hold EN copies of the current CISPR 16-1-6:2015+A1,
  16-4-2:2011+A1+A2 and 16-2-3:2010+A1, but they are FileOpen-locked PDFs. They open only in Acrobat with the
  FileOpen plugin. Thus nothing below was compared with them.
- FCC Part 15 (15.31, 15.33, 15.35, 15.109) and ANSI C63.5 (antenna calibration) were read for their statements
  about the measurement.

## Findings and what Caffeinated EMC does

| Topic | What the standards ask | Caffeinated EMC now |
|---|---|---|
| The level | Field strength is the receiver reading plus the antenna factor and cable losses, minus all amplifier gain, each at the measured frequency. | Formula as stated, each table at the measured frequency, interpolated linear in dB over log frequency (as TDK does), never extrapolated. The report gives the formula and the contribution of each table to each final. |
| Factor spacing | ANSI C63.5 Table 2 sets the largest frequency step of a swept antenna calibration (1 MHz below 200 MHz, 5 MHz to 1 GHz, 50 MHz to 10 GHz…). For tables with larger steps, an interpolation term in the uncertainty is necessary (CISPR 16-4-2; ANSI C63.23 5.4.3). No standard names a step for a cable-loss or preamplifier table. Refer to [Interpolating between frequency points](#interpolating-between-frequency-points) below. | **Warned** when the points of an antenna factor are further apart than the table permits. Cable-loss and preamplifier tables are compared with the same reference, and the warning says that it is the antenna reference. |
| Decision rule | Compliance is decided on the measured value without uncertainty (C63.4 10.2.8.2; CISPR 32 clause 11). The uncertainty of the lab (CISPR 16-4-2) is reported. | `UncertaintyDb` for each band (k = 2), reported with the results, never used to decide. **Warned** when it is not given. |
| Detectors and bandwidths | Quasi-peak is defined up to 1 GHz only, with a reference bandwidth for each CISPR band: 200 Hz (A), 9 kHz (B), 120 kHz (C/D) (CISPR 16-1-1 Table 1). Above 1 GHz the limits are peak and average with 1 MHz (FCC 15.35(b); CISPR 16-2-3 7.3.5; CISPR 32 Tables A.3/A.5). | **Refused:** a quasi-peak final above 1 GHz, a quasi-peak band that goes across two CISPR bands, quasi-peak at a different bandwidth. **Warned:** a non-CISPR bandwidth, and all bandwidths but 1 MHz above 1 GHz. |
| Meter settling | The quasi-peak and average meters have time constants of 100–160 ms (CISPR 16-1-1 6.4.3 and Table 1). A final must also be longer than the cycle of the EUT (CISPR 32 C.2.3). | **Warned:** a quasi-peak or average final dwell under 1 s. |
| Prescan speed | CISPR 16-2-3 Table 1 sets the fastest speed that is permitted for a peak scan: 100 ms/kHz in band A, 100 ms/MHz in B, 1 ms/MHz in C/D. Faster scans do not find intermittent emissions. | **Warned** when the dwell for each step is under that. |
| What a prescan can pass | A peak reading under a quasi-peak or average limit passes that frequency (CISPR 32 A.1; C63.4 4.2.3 d; FCC 15.35(a)). Only a reading under the limit passes: for a reading over it, the final detector is necessary (CISPR 32 C.3–C.5 decision trees; C63.4 8.3.2). | For PASS, each prescan point must be under the lowest applicable limit, or have a final near it. A stretch over the limit with no final makes the run **INCOMPLETE**, and the report lists it. A wide hump over the limit is always a peak. |
| Tuning the final | Stay tuned on the emission (CISPR 16-2-3 6.2.1; C63.4 H.4). A step of half the RBW can put the emission up to approximately 1.5 dB down the filter. | Each final is **re-centred**: the meters look at quarter steps within half a step and measure at the maximum. The report gives the two frequencies. |
| Maximising | The final result is taken at the maximum of the emission over azimuth, height and polarisation (CISPR 32 C.3.4, normative; C63.4 8.3.2.1). One fixed position for each polarisation is not a final measurement. | **Each final waits for the operator to maximise it** with the meters live. The Position of the final says what was done, with the mast and turntable as read. This is off only when it is set to off intentionally, and the report then says NOT maximised. |
| Readings near the limit | A reading near the limit that can fluctuate is monitored for a minimum of 15 s (CISPR 16-2-3 8.5). | Within 3 dB of the limit, the final is measured again for 15 s, and that reading is the result (`LongDwellWithinDb`, `LongDwellS`). |
| Noise | A signal reads within 1 dB only when it is approximately 6 dB above the noise (CISPR 16-1-1 4.7.1). | A final within 6 dB of the noise of the scan gets a note. |
| Overload | The measurement must be free of receiver and preamplifier overload. The margin of a preamplifier is shown when a 6–10 dB attenuator ahead of it moves the reading by the same amount, within 0.5 dB (C63.4 8.2.4; CISPR 16-2-3 7.3.6.2). | The program reads the latched overload status of the MXE around each scan and final. An overload makes the run **INCOMPLETE**. A preamp in the chain gets a **warning**: the record of the attenuator check is the task of the lab. |
| Distance | A limit applies at its own distance. A conversion at 20 dB/decade is permitted only when the derivation is reported (FCC 15.31(f); CISPR 32 C.2.2.4). The distance is reported (C63.4 10.2.5; CISPR 32 clause 9). | **Refused:** a limit whose name gives a distance different from that of the template. Caffeinated EMC converts nothing. **Warned:** no distance given, or a mast named for a different distance. |
| Frequency range | The upper frequency depends on the highest internal frequency of the EUT (FCC 15.33(b)(1); CISPR 32 Table 1). | **Warned** when the template stops below 6 GHz. The warning says up to which internal frequency the template is sufficient. |
| Report | The six highest emissions relative to the limit, for each detector, and the noise level when fewer qualify (C63.4 10.2.8.4; CISPR 32 clause 9). | Report table for each detector across polarisations. When fewer than six come within 20 dB of the limit, the noise level of each scan is given. 20 dB includes the rules of the two standards. |

## Interpolating between frequency points

Added 2026-10-21, after the library was read for what the standards say about how to fill the gaps between
frequency points. "Interpolation" has three different meanings, and the standards have a different rule for each.

### 1. A correction factor between its calibration frequencies

An antenna factor, cable loss or preamplifier gain is calibrated at a list of frequencies. The measurement is
between them. Each standard that addresses this specifies *linear* interpolation between the two nearest points.
Each one treats the error of the interpolation as a contributor to the measurement uncertainty, not as something
to prevent.

- **ANSI C63.5-2017 4.4.4, Table 2** sets the largest frequency step of a swept antenna calibration, with the
  specific purpose that the interpolation between the points stays small. Annex L.3 adds that the
  discrete-frequency method (a short list of fixed frequencies) has a noticeably larger interpolation term than a
  swept calibration. The correction tables of Annex G are to be interpolated linearly. In the calibration procedure
  itself, it is permitted to fill a point masked by an ambient with a straight line from its adjacent points, but
  only within the Table 2 step.
- **ANSI C63.4a-2017 Annex D** (site validation): antenna factors at frequencies that are not in the C63.5 report
  come from simple linear interpolation between adjacent points. The step of the discrete method is limited to
  5 MHz (30–200 MHz) and 25 MHz (200 MHz–1 GHz), and the step of the swept method to 2 MHz and 5 MHz. C63.4-2014
  D.5 permits a linear curve fit to the discrete points.
- **ANSI C63.23-2012 5.4.3 / 5.5.3**: when the antenna factor is interpolated between calibration frequencies, the
  uncertainty depends on the interval and on the rate at which the factor changes with frequency. Plot it to judge.
  Ask the calibration laboratory for many points (it names 1601). 5.6.4.3: only a Type B evaluation is possible for
  this contributor. Its example budget uses a half-width of 0.25 dB, rectangular.
- **CISPR 16-4-2 (library edition 2003) Annex A, note 13 and Tables A.5/A.6**: contributor "antenna factor
  frequency interpolation", estimate zero, rectangular, half-width 0.3 dB for biconical and log-periodic antennas
  below 1 GHz. It is not necessary at a frequency where a calibrated value exists. UKAS LAB 34 (2002) has the same
  row at 0.25 dB. ETSI TR 100 028 puts the factor at an unmeasured frequency between the two nearest measured
  factors, and has an explicit "interpolation between correction factors" term in its budget.
- **MIL-STD-461G 4.3.10.3.4** asks only that the displayed data include each correction factor (transducer,
  attenuator, cable). It names no interpolation rule for emissions. Its one mention is RS103 reverberation
  calibration, where interpolation between calibration points is mandatory.

None of them says if "linear" is over linear or logarithmic frequency. At the C63.5 Table 2 spacing, the two agree
to much less than the term in the budget, and for this reason the standards do not specify it. Caffeinated EMC
interpolates linearly in dB over log frequency (as TDK does, and as the receivers do with a log-scaled transducer
axis). The two are different only on a table with large steps, and the spacing warning is for that case.

**Caffeinated EMC:** interpolates each factor as above and never extrapolates. It gives a warning when the points
of a table are further apart than C63.5 Table 2. Antenna factors are compared with the table itself. Cable-loss and
preamplifier tables are compared with the same reference, because no standard names one for them, and the warning
says so. The interpolation term itself belongs in the uncertainty budget of the lab, which Caffeinated EMC takes as
one number for each band.

### 2. A limit between its breakpoints

- **CISPR 32** (Annex A and Annex C preambles): where a limit changes across a frequency range, it changes linearly
  with the logarithm of frequency. At a step, the lower value applies at the transition frequency. CISPR 22 (table
  notes) and CISPR 11 say the same.
- **47 CFR 15.107 / 15.207** table footnote: the limit decreases with the logarithm of frequency. 15.107(c) and
  15.109: the tighter limit applies at the band edges.
- **MIL-STD-461G** gives limits as figures and gives no rule. Its appendix reasons in dB per decade. Thus straight
  segments on a log-frequency axis are the convention of the drawings: implied, not written. DO-160 was not checked
  (the copy on the share is password-locked).

**Caffeinated EMC:** `LimitLine` does exactly this (linear in dB over log frequency, lowest level at a transition, no
extrapolation).

### 3. A gap in the measured spectrum

No standard permits the interpolation of an emission level across frequencies that were not measured. The
standards prevent the gaps:

- **CISPR 16-2-3 (library edition 2006) 6.5.3**: the step of a stepping receiver is approximately 50 % of the
  resolution bandwidth or less. This limits the error of a narrowband emission that is between steps. 6.5.4: for a
  purely broadband emission, a larger step is permitted, and the spectrum is drawn as a polyline envelope through
  the sampled points. The step is selected so that no significant variation of the envelope is missed. ANSI
  C63.4-2014 Annex B and D use the same half-bandwidth step. MIL-STD-461G 4.3.10.3.4 asks for plots at a frequency
  resolution of 1 % or two times the bandwidth, whichever is less stringent.
- **The one exception, CISPR 22 10.8 b)**: in a band where the ambient is more than the clause 8 criterion, it is
  permitted to interpolate the level of the EUT from its values on each side. The level must be on a continuous
  curve through them. The CISPR 32 text of the library does not have that wording, and ANSI C63.4 does not have
  it. Thus for the scope of the lab it is a legacy option, not an option to rely on.

**Caffeinated EMC:** gives a warning when the step is more than half the RBW and when the prescan is faster than
CISPR 16-2-3 Table 1. It records what was scanned. It never fills a gap in a scan.

## The prescan on the move, the sweep and the max hold (added 2026-10-21)

Caffeinated EMC can now take the prescan while the run moves the mast and turntable. The run stops at listed
positions, or it moves continuously with the trace of the receiver in max hold. A swept scan can replace the
stepped scan. This was compared with the same editions (ANSI C63.4-2014, fixed by the A2LA scope; CISPR 16-2-3:2006
with its amendments as the lab holds them; CISPR 32:2015), paraphrased, with the clauses cited. Nothing here changes
what a *final* is. The operator still takes each final at the maximum over height, azimuth and polarisation, at the
prompt (CISPR 32 C.3.4; C63.4 8.3.2.1). The function of the prescan is to find the frequencies and the start
position.

| The standard says | What Caffeinated EMC does | What stays the operator's |
|---|---|---|
| **C63.4 8.3.1.1 a, e** — exploratory measurements monitor the spectrum while the turntable azimuth, antenna polarity and height (1–4 m) are changed, with a remote-controlled turntable and positioner (5.1.4, 5.1.6: continuous rotation, continuously variable height). b) cautions that, if heights or azimuth are not fully explored, complete tests can become necessary later. Annex E gives the step-by-step maximisation. | The two modes with motion do exactly this. The record keeps each position and read-back. The plan gives a warning when the travel in motion stops short of 1–4 m or a full turn. It also gives a warning when fixed positions leave azimuths more than 90° apart (c: a minimum of 16 azimuths, 22.5° apart, when the azimuth is not searched continuously). | Cable and wire manipulation (c), the attitude of the EUT (d), and the selection of the configuration (CISPR 32 Annex E) are set up manually. The final maximisation is the task of the operator. |
| **C63.4 8.2.3 / CISPR 16-2-3 7.2.4** — at 3 m or 10 m the antenna height is varied 1–4 m, in the two polarisations. For vertical polarisation the minimum height is increased so that the lowest element clears the ground plane by 25 cm. | The mast range is 1–4 m and cannot be widened. The vertical limits of the controller (VL/VU, the lab's setting for each antenna) are read before any move. A listed height outside them, with V measured, refuses the run. | The VL/VU setting on the controller for the antenna in use. |
| **CISPR 16-2-3 p.127 and Table 4** — for a prescan in 30 MHz–1 GHz, a preset of the antenna to fixed heights is permitted. Table 4 gives the heights that guarantee signal interception, by distance, polarisation and frequency range (3 m, H and V: 1, 1.5, 2, 2.5 m). | `EmissionsPlan.Table4HeightsM`; the **Table 4** button of the editor fills the heights for the distance, bands and polarisations of the template; the plan says which recommended heights a fixed-position prescan does not include. | Above 1 GHz the table has nothing (below). |
| **CISPR 16-2-3 6.5.2, 6.5.4; C63.4 4.2.3 d** — intermittent signals are intercepted by a single sweep that is sufficiently slow at each frequency, or by multiple fast sweeps with maximum hold. For multiple sweeps, the observation time at each frequency must be sufficient, and the clauses recommend the maximum number of scans. The clauses also recommend that the start times of the scans are varied to prevent synchronism. The total observation time must be longer than the time between emissions. Multiple sweeps with max hold are the efficient overview of an unknown emission (Figure 4: sweeps continue until each component is intercepted). | In motion, the receiver sweeps continuously in max hold for the full travel (approximately 120 s for 1–4 m and a full turn at the fastest speed of the controller, approximately 120 sweeps of 30 MHz–1 GHz). The plan says how long the hold monitors, and gives a warning for fewer than five sweeps. One sweep for each fixed position gets the single-sweep caveat. | The period of the sweep is the receiver's and is fixed. For an emission that is in step with it, or that recurs less frequently than the duration of the hold, a longer observation at the final (the 15 s long dwell near the limit) or a changed sweep time is necessary. The plan says so. |
| **CISPR 16-2-3 6.5.2 (1), 6.5.3, Table 1** — a sweep no faster than k·span/RBW² (the analyser's own coupling), a stepped scan with a dwell for each step, and the minimum scan times of the table for each CISPR band (0.97 s for C/D with the peak detector). | The swept scan asks for the longer of the minimum of Table 1 and the receiver's own calibrated sweep time, which it reads first. A template sweep time under the minimum is used, with a warning. The dwell of a stepped band is checked for each step. | — |
| **CISPR 32 C.3.2, Annex E; C.3.3** — the prescan finds the frequencies and the configuration that gives the highest emission relative to the limit. The formal measurement uses that configuration. When there was no prescan, the full range is measured. | The operator selects the final points from the trace of the prescan (the maximum over the positions, or the max hold). The operator does this in Review mode, after each band and polarisation is scanned — the full prescan on one chart, as the clause reads it. All readings over the limit without a final make the run INCOMPLETE. | The selection of the configuration; the formal site. |
| **CISPR 32 C.2 note on video bandwidth** — with a spectrum analyser in a prescan, the note recommends a video bandwidth that is not less than the resolution bandwidth. | This applies to the analyzer scan type (the Spectrum Analyzer application of the MXE, TDK's prescan on this receiver). The program sets the VBW of the band, or leaves the analyzer's own coupling. The plan gives a warning when a VBW is narrower than the RBW (TDK's own 30 MHz–1 GHz state has 30 Hz under 9 kHz). This does not apply to the stepped and swept scans in the EMI receiver application, whose CISPR peak detector has no video filter to set. | The selection of the VBW. |
| **CISPR 16-2-3 p.127 (the 15 s observation)** — while an emission is monitored for 15 s to find if it is steady, nothing is moved: no turntable, no antenna. | The long dwell near the limit (15 s) comes after the moves of the final and after the operator maximises. Nothing moves during it. | — |
| **C63.4 8.3.1.2, 8.3.2.2; CISPR 16-2-3 7.3.6.1** — above 1 GHz the antenna is aimed at the source, in the two polarisations, and the EUT is rotated. The final elevation maximises the emission within 1–4 m. Where the EUT is wider than the 3 dB beam of the antenna at the distance (w = 2·d·tan(θ/2), reported), the antenna must cover all of it. | The 1.8–8 GHz template moves in the same way (heights and angles, or in motion). The plan has no Table 4 heights to offer above 1 GHz. | The aim of the horn, and the beamwidth arithmetic for the size of the EUT (w goes into the report manually). |
| **C63.4 10.2.8.4; CISPR 32 clause 9** — report the six highest emissions relative to the limit, the polarisation of each, and (clause 9) the test conditions that are useful to record, such as antenna height and azimuth. | The report has the six highest for each detector, with polarisation. Each final has the position at which it started (the maximum of the prescan, or the sample in motion) and the position read when the operator confirmed. | — |

The standards do not settle these items, and the lab decides them: the positions at which a fixed-position prescan
stops in addition to Table 4 (angles are the lab's), the travel of a prescan in motion, and the mode that a
template uses. TDK's own prescans on this receiver sweep in the Spectrum Analyzer application with max hold (its
states: Mode Analyzer, 5 sweeps). The 2020 trace that showed a stepped EMI-application scan was an error trace of a
final measurement. The analyzer scan type reproduces TDK's prescans. The max hold in motion is the
spectrum-analyser practice that C63.4 4.2.3 d describes. The resolution filters of the analyzer are the CISPR 6 dB
filters only when the receiver accepts `:SENSe:EMC:STANdard CISPr` in that application. The program reads this
back, and it is to be confirmed on the rack.

## Left to the lab

- **Uncertainty values.** One for each band, from the CISPR 16-4-2 budget of the lab, entered in each template.
  That budget contains the interpolation term (0.25–0.3 dB half-width, rectangular, in the examples of the
  standards).
- **The preamplifier check.** Do the attenuator check for each preamp and band. Record it with the run (Notes).
- **The highest internal frequency of the EUT** sets the upper frequency of each test. That is the decision of the
  test plan, not of the template.
- **The maximising procedure.** The procedure of the lab says how much of 360° and 1–4 m the operator covers, and
  how. Caffeinated EMC records what the operator says at each prompt.
- **Limit file names.** The example template measures quasi-peak against TDK's
  *"FCC 15 Radiated 30 MHz-100 GHz 3m (Class B) AVG"*. Below 1 GHz, the limits of FCC 15.109 are quasi-peak. Make
  sure that the file holds the 15.109 numbers below 1 GHz. Think about an import of the file with a name that
  says so.
- The TDK limit-file typos that were already found (FCC restricted bands, CISPR 25) are in
  [emissions-tdk-import.md](emissions-tdk-import.md).

## Still to see on the rack

- Bit 12 of the Questionable Integrity register of the MXE, set by a real overload and read with
  `:STATus:QUEStionable:INTegrity:EVENt?`.
- The meters left continuous at a final frequency while the operator maximises, with no -221 when the measurement
  continues.
- Re-centring readings at 50 ms each on the real meters.
- The named masts on GPIB 22 and 30, and the turntable on 9, read by Check positioner.
