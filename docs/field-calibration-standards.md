# Field calibration across the immunity standards — what each one actually asks for

Research note, 2026-09-22. Purpose: the Calibrate tab of Caffeinated EMC implements one rule. That rule is
the sixteen-point uniform field area of IEC 61000-4-3 with the constant-power combination. The lab
runs "a few" radiated-immunity standards. This note gives the requirements of each standard for the
field calibration. Thus the tab can grow to cover them on purpose and not by assumption.

How verified: IEC 61000-4-3:2020 clause 6.3 and Annex D, MIL-STD-461G §5.21 and ISO 11452-2:2004
§7–8 were read from the text of the standards. RTCA DO-160G §20, ISO 11451-2 and IEC 60601-1-2 come
from secondary sources (summaries from test houses and instrument makers) and are marked as such.
Examine the clause before you rely on a number. This note does not reproduce standard text. It
gives only short paraphrase.

## 1. IEC 61000-4-3 (Ed 4.0, 2020) — the uniform field area

Every generic standard and product standard that the lab will probably meet uses it: EN 61000-6-1/-2,
EN 55035, IEC 60601-1-2 (both the sweep and the proximity table), ETSI EN 301 489, IEC 61326, …

**Geometry.** The UFA is a *vertical plane* in front of the antenna. It is calibrated with no EUT
present. The preferred size is 1,5 m × 1,5 m, with sample points on a **0,5 m grid** (16 points).
A UFA can be any rectangle made from 0,5 m × 0,5 m squares (0,5 × 1,0; 1,0 × 1,0; 1,5 × 2,0; …).
Its characterisation is in 0,5 m steps. The **minimum UFA is 0,5 m × 0,5 m and it has a fifth point
in the centre**. The lower edge can now be at any height (Ed 3 fixed it at 0,8 m). Antenna-to-UFA
distance: **3 m preferred, 1 m minimum**. The distance is measured from the centre of a biconical
antenna, the front tip of a log-periodic / combination antenna, or the front edge of a horn. The
same distance is used for the test and is recorded. The full level setting is done again a minimum
of one time each year. It is also done again after any change to the chamber, absorber, antenna or
instrumentation.

**Uniformity criterion.** At each frequency the field is uniform when **a minimum of 75 % of the
grid points are in the range 0 dB to +6 dB** of the nominal (12 of 16). For the minimum 0,5 × 0,5 m
UFA **all five points** must be in tolerance. Up to 1 GHz, a window of **0 to +10 dB is
permitted for a maximum of 3 % of the test frequencies**, if the report says so. In a dispute the
6 dB result has priority. The same table applies above 1 GHz (minimum 0,5 × 0,5 m, 75 % if larger,
all five if not). *Partial illumination* covers EUTs that are larger than the UFA. It uses several
antenna positions, each with a full level setting. As an alternative, the EUT is moved so that
every part is in the UFA one time.

**Two level-setting methods, declared equivalent.**

- *Constant field strength* (6.3.2): at each point and frequency, adjust the forward power until
  the probe reads E_L. Record the power. Then, for each frequency, sort the powers in ascending
  order. Start at the highest power. Go down until a minimum of 12 readings are in the range −6 dB
  to 0 dB of the current reading. **P_L is the largest forward power of the readings that you
  keep** (the weakest kept point).
- *Constant power* (6.3.3): apply one forward power for each frequency (the power that gives E_L
  at the first point) at every point. Record the field. Then, for each frequency, sort the fields
  in ascending order. Start at the lowest field. Go up until a minimum of 12 fields are in the
  range 0 to +6 dB above it. The point where you stop is the reference, and **P_L is the power
  that puts E_L at that point**. The `UniformFieldCombiner` of Caffeinated EMC implements this
  rule. This rule reproduced the March 2026 EMC32 tables of the lab (734 of 736 rows).

**Saturation and linearity.** For 80 % AM the level setting is done at **E_L ≥ 1,8 × E_T**, and the
test never goes above E_L / 1,8. At every level-setting frequency: decrease the generator level to
**5,1 dB** below the setting that gave P_L. The forward power must decrease by **3,1 dB to
7,1 dB**. If it does not, the system is not fit for the test. The test power is
P_T = P_L − 20·log10(E_L / E_T). Ed 4 also permits a test at a level *other* than the calibration
level if linearity is shown (Annex D). The conditions of Annex D are: a gain error within ±1 dB
across the full used range, in steps of 1 dB, at a minimum at the lowest, middle and highest
frequency of each amplifier band. If this check fails, level the forward power with a feedback
loop during the test. For other modulations, a saturation check on their peak power is necessary.

**Other rules that touch the software.** Frequency step ≤ 1 % of the preceding frequency, for
the level setting and also for the test. The level setting is CW, in both polarisations, with the
probe in the orientation of its calibration. The old −6 dBc limit for field harmonics no longer
applies. Multiple simultaneous signals are permitted (Annex I), with the linearity check applied
to the aggregate.

**IEC 60601-1-2 (medical).** Clause 8.9 is the 61000-4-3 sweep, 80 MHz–2,7 GHz, 3 V/m
(professional) / 10 V/m (home), 80 % AM 1 kHz. Clause 8.10 / Table 9 (proximity fields from RF
wireless equipment) is *spot frequencies* 385 MHz … 5,785 GHz with pulse (18 Hz, 217 Hz) and FM
modulation at 9 / 27 / 28 V/m. The 0,3 m in that table is the *assumed separation behind the
level*, not a test distance. **The test is run by the 61000-4-3 method at the 61000-4-3 distance**
(decreased to 1 m if necessary for power). Thus the UFA level setting must get to 28 V/m carrier
at those frequencies (the peak of pulse modulation is the carrier level), and PM/FM is necessary
in the template. Amendment 1 (2020) adds proximity *magnetic* fields through IEC 61000-4-39. That
is not a chamber test.

## 2. ISO 11452-2 (automotive components, ALSE) — one reference point, forward-power substitution

Read from the 2004 text. The 2019 edition keeps the substitution method and the "same ALSE
configuration for calibration and test" rule (clause 9.3.3 in 2019). Examine that clause for
geometry changes before you quote it.

**No UFA.** The calibration is done **without DUT, harness or peripherals**, with one probe. The
electrical phase centre of the probe is **150 ± 10 mm above the ground plane, 100 ± 10 mm in from
the front edge**. For 80–1000 MHz it is in line with the centre of the 1500 mm harness run. Above
1 GHz it is in line with the DUT position. The antenna is **1000 ± 10 mm from the phase centre of
the probe** (midpoint of a biconical antenna, nearest part of a log-periodic antenna or horn). The
antenna phase centre is 100 ± 10 mm above the ground plane. The radiating elements are ≥ 250 mm
from the floor, ≥ 500 mm from absorber and ≥ 1500 mm from walls. The calibration uses an
**unmodulated** carrier, in both polarisations. **Forward power** is the reference parameter. It
is recorded for each frequency and **replayed** during the DUT test (a probe can be above the
harness then, only as a monitor). Vertical polarisation 80 MHz–18 GHz, horizontal from 400 MHz.
Levels, modulation (CW, 80 % AM 1 kHz, pulse) and dwell come from the test plan. In practice that
is the OEM specification (Ford, GM, Stellantis …). The OEMs use this method again with their own
levels.

## 3. ISO 11451-2 (whole vehicle) — four-probe average on a reference line (secondary sources)

The field is calibrated without the vehicle at a vertical reference line. Four probes are at
**0,5 / 0,8 / 1,0 / 1,2 m** above the floor (roof below 3 m) or **1,2 / 1,5 / 1,8 / 2,1 m** (roof
above 3 m). The **average of the four** is levelled to the target, and the **forward power** is
recorded and replayed (the 2001 edition used net power). The antenna tip / phase centre is a
minimum of 2 m horizontally from the reference point. The 2025 edition extends the 4-probe method
to TLS systems and to 6 GHz. It also adds a position 1 m in front of the reference line. Levels
are typically 30–200 V/m, by the criticality of the vehicle system. This is not a test for a 3 m
chamber. It is in this note for completeness.

## 4. MIL-STD-461G RS103 — the sensor stays in, the field is levelled live

Read from the text of the standard. This is **not** a substitution method. The E-field sensor
stays in position during the test. The field is adjusted to the limit at every frequency while the
EUT is exposed.

- The sensor is **at the same distance from the antenna as the EUT**. It is in the plane of the
  edge of the test-setup boundary that is nearest the antenna, directly opposite the antenna. It
  is **≥ 30 cm above the ground plane at or below 1 GHz**, and at the height of the illuminated
  area above 1 GHz. It is never at a corner or edge of an EUT component. The sensor must read the
  fundamental, not harmonics.
- Antennas **≥ 1 m from the test-setup boundary**. 2–200 MHz: one centred position if the boundary
  is ≤ 3 m. If the boundary is larger, N = ⌈edge-to-edge / 3 m⌉ positions. From 200 MHz:
  sufficient positions so that each enclosure and the first 35 cm of its cables (7 cm above 1 GHz)
  are in the 3 dB beamwidth of the antenna.
- **1 kHz pulse modulation, 50 % duty, ≥ 40 dB depth**. Vertical polarisation across the full
  range, with horizontal added above 30 MHz. 2 MHz–18 GHz (18–40 GHz optional). Levels from
  Table XI by platform (5 to 200 V/m). Scan rates and dwell from Table III. The report contains
  the correction factors of the sensor for peak detection of the modulated waveform. A mode-tuned
  reverberation chamber is the alternative (5.21.4).

## 5. RTCA DO-160G Section 20 — probe at the EUT position, levels replayed (secondary sources)

§20.5 anechoic: the field is **calibrated without the EUT, with the probe at the position where
the EUT will be** (or at a different position in the chamber with the identical antenna-to-probe
geometry). The drive level for each frequency is recorded and **replayed** during the test. The
antenna is ≥ 1 m away and, in DO-160G, at the same distance for calibration and test. More antenna
positions are used when the beam does not cover the EUT. Every EUT face is directly exposed, or
the omission is justified. Modulations: CW, square-wave AM (1 kHz) and pulse. 100 MHz–18 GHz.
Categories from 1 V/m (S) to the hundreds of V/m. §20.6 reverberation: validation of the field
uniformity at up to nine probe positions and a loading check before first use. DO-160G moved it
from mode-tuned to mode-stirred.

## What this means for Caffeinated EMC

**Checked against the texts on 2026-09-23** (IEC 61000-4-3:2020, ISO 11452-1:2005, ISO 11452-2:2004,
ISO/IEC 17025:2017 from the lab's library): the corrections and the work that results from them
are in `docs/roadmap-1.0.md`, section "What the standards settled". They are: the direction of the
saturation check, forward power as the test reference, the Annex D linearity record before a scaled
test, the Annex J two-stage budget, reflected power at calibration, harmonics, and the report
clause (10, not 9).

**Built the same day (branch `ux`): the calibration method as data.** `Caffeinated.Core/CalibrationMethod.cs`
holds the probe positions (cm on the plane that the operator faces), the level-setting method, the
uniformity rule, the level factor, the linearity check (step and 3,1–7,1 dB window) and the
validity in days. The uniformity rule holds the window, the fraction inside (1 = every point,
0 = no criterion), and the relaxed window with its share of frequencies. It also holds which
reference sets the power: the weakest kept point, the mean of the probes or the one point.
`UniformFieldCombiner.Combine(positions, target, name, rule)` applies
any of the three references. The report names the method and the window that each frequency used.
The standards are supplied as presets in `calmethods/` (16-point UFA, 5-point minimum UFA, ISO 11452-2
reference point, ISO 11451-2 four probes low/high roof, DO-160 §20.5). A lab copies one into
`CaffeinatedData\CalMethods` and edits it. The METHOD box of the Calibrate tab lists them. It also
lists a plain single point and the grid of the lab from Settings. The picture draws the positions
that the method has. Thus, of the gaps below, 1, 2, 5 and the report half of 3 are done. These
items remain: the constant-power mode of the runner, the Annex D level sweep, the validity
warning, pulse/FM modulation, the live-levelled RS103 mode and per-antenna-position areas.

**Also built (same branch, later the same day): the test signal as the standards define it.**
`Modulation` in `Caffeinated.Core/Template.cs` now holds CW / AM / pulse. It holds the
*peak-conserving* interpretation of AM from ISO 11452-1 Annex C (the runner verifies forward power CW
at the calibrated level, decreases the carrier by 20·log(1+m) = 5,1 dB and modulates for the dwell;
peak factor 1, no headroom). It holds the IEC held carrier (peak +5,1 dB) and pulse
577 µs / 4 600 µs gated at the calibrated level. It also holds a per-band override on
`BandSegment`. Thus one ISO 11452-2 template runs AM to 800 MHz and pulse above. The generator
driver arms PULM only on a profile that declares a pulse modulator (quirk `pulseModulator=true`).
On other profiles the plan refuses a pulsed band. `docs/test-signal-modulation.md` documents the
signal definitions and the R&S command syntax, with sources. `docs/records-and-auditability.md`
tells what the records give an ISO/IEC 17025 assessment, and what the lab must add. The session
records the signal for each point, and the report records it for each band. Test Templates has a
"New ISO 11452-2" button and the help has a Standards section. Still open: the constant-power
runner mode, the Annex D level sweep, the validity warning, FM, the live-levelled RS103 mode,
per-antenna-position areas.

Already correct before that:
- Substitution on forward power, calibrated without the EUT, replayed with modulation. This is
  the common core of 61000-4-3, ISO 11452-2 and DO-160 §20.5.
- The constant-power combination (6.3.3) exactly, and the lab's E_L = 1,8 × E_T (18 V/m level
  setting for a 10 V/m test) with `CalLevel` scaling.
- 1 % steps, CW level setting, one area per polarisation, measured headroom at +5,1 dB.

Gaps, in the order of their effect:
1. **UFA geometry.** The grid of the standard is 0,5 m and the smallest UFA is 0,5 m × 0,5 m *with a
   fifth point in the centre and all five within tolerance*. `UniformFieldLayout` is rows ×
   columns × spacing. It cannot express the 5-point minimum UFA or the "all points" rule. The
   4 × 4 grid of the lab at 15 cm (a 0,45 m square) is not an Ed 4 geometry. We recommend that
   the lab asks what the March calibration was intended to satisfy, before the next accreditation
   visit.
2. **The +10 dB allowance** (≤ 3 % of frequencies up to 1 GHz, stated in the report). The combiner
   flags non-uniform frequencies. We recommend that it applies this allowance, counts them, and
   prints the percentage.
3. **The linearity check as the standard words it**: −5,1 dB from the P_L setting, the forward
   power must decrease by 3,1–7,1 dB, pass/fail for each frequency in the report. Also an Annex D
   ±1 dB gain sweep, so that a test at a level other than the calibration level is permitted. (The
   gain survey already exists at one level. Extend it to a level sweep at the lowest, middle and
   highest frequency of the band.)
4. **Calibration validity**: a "level setting valid until" date on the table (a minimum of one
   time each year, and after any setup change; the hash binding already finds a setup change).
5. **ISO 11452-2 preset**: the single-position calibration of Caffeinated EMC *is* this method. Add a
   preset that names the reference point (150 mm / 100 mm / 1 m), forces CW level setting and both
   polarisations (H only from 400 MHz), and puts "substitution method, ISO 11452-2 §8.3" in the
   report.
6. **Pulse and FM modulation** in templates and the generator driver (60601-1-2 Table 9, DO-160,
   MIL-STD), with the saturation check on the peak of the modulation and not on the 80 % AM factor.
   *Pulse, peak-conserving AM and the peak-of-signal check are built; FM is not.*
7. **A live-levelled test mode** for MIL-STD-461G RS103: the calibration leveling loop runs at each
   frequency *with the EUT present*, the position rules of the sensor are in the setup, and the
   watchdog does not change. This is the one mode that is really different. All the other items
   above are substitution.
8. **Partial illumination**: one calibration area for each antenna position, and a template that
   runs the same sweep for each position. The existing "positions" list can hold it if each
   position can name its own cal table.

## Sources

- IEC 61000-4-3:2020 Ed 4.0, clause 6.3 (UFA, constant field / constant power level setting),
  clause 8.4 (step size), Annex D (amplifier linearity), Annex H.4 and I (read from the text).
- Changes in Ed 4.0 versus 3.2: [Ametek CTS](https://www.ametek-cts.com/ar-amplifiers/knowledge-center/resources/changes-introduced-with-iec-61000-4-3-2020-edition-4-0/changes-introduced-with-iec-61000-4-3-2020-edition-4-0),
  [Microwave Journal](https://www.microwavejournal.com/articles/34850-iec-61000-4-32020-fourth-edition-containing-multiple-signal-test-option-has-been-published).
- Constant power vs constant field methods explained: [Absolute EMC](https://absolute-emc.com/article/iec-61000-4-3-uniform-field-calibration-fast-multi-probe-methods),
  [EMC Live Q&A](https://emc.live/2020/successfully-performing-an-iec-61000-4-3-field-calibration-qa/).
- ISO 11452-2:2004 §7.4–7.6 and §8.3 (read from the text); 2019 edition scope and "same ALSE
  configuration" from the [ISO sample](https://cdn.standards.iteh.ai/samples/68557/8d73a54b021d4f569eef0d57059e2d7d/ISO-11452-2-2019.pdf);
  method overview: [In Compliance](https://incompliancemag.com/automotive-emc-testing-cispr-25-iso-11452-2-and-equivalent-standards-part-1/).
- ISO 11451-2: [RadiWiki](https://wiki.radimation.com/wiki/index.php/ISO_11451-2),
  [ISO/FDIS 11451-2 sample (2025 changes)](https://cdn.standards.iteh.ai/samples/83228/ff244995deb7491bab160d9a8a66bfb4/ISO-FDIS-11451-2.pdf),
  [TESTUPS](https://www.testups.com/iso-11451-2-vehicle-radiated-immunity/).
- MIL-STD-461G §5.21.2–5.21.3.5 (read from the text, NASA-hosted copy);
  overview: [Interference Technology](https://interferencetechnology.com/review-of-mil-std-461-rs101-radiated-susceptibility-magnetic-field-and-rs103-radiated-susceptibility-electric-field/).
- RTCA DO-160G §20: [Interference Technology](https://interferencetechnology.com/new-emc-requirements-for-commercial-avionics-rtcado-160f/),
  [ATEC](https://www.atecorp.com/compliance-standards/rtca-do-160/section-20),
  [Keystone](https://keystonecompliance.com/rtcado-160/radio-frequency-susceptibility/).
- IEC 60601-1-2: [Interference Technology review of the 4th edition](https://interferencetechnology.com/review-iec-60601-1-2-2014-4th-edition/)
  ("Table 9 is sometimes misread…"), [Element](https://element.com/nucleus/2023/medical-emc-testing-details-of-iec-60601-1-2-2014-a1-2020-edition-4-1),
  [Johner Institute](https://blog.johner-institute.com/systems-engineering/iec-60601-1-2/).
- IEC 61000-4-39 scope: [ANSI webstore](https://webstore.ansi.org/standards/iec/iec6100039ed2017).
