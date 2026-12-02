# The test signal: what the standards define and how Caffeinated EMC drives it

Written 2026-09-22 to give sources for the modulation model (`Caffeinated.Core/Template.cs`,
`Modulation`). The lab runs IEC 61000-4-3 and ISO 11452-2. It has no pulse option on its SML03 and
runs no pulse tests. Thus pulse is built for other labs and stays behind an explicit quirk.

## 1. Two readings of "80 % AM"

| | IEC 61000-4-3 | ISO 11452-1 |
|---|---|---|
| What the calibrated level is | the **carrier** (CW) | the **peak** of the modulated signal |
| Carrier during the dwell | at the calibrated level | 20·log(1+m) = **5,1 dB below** it (m = 0,8) |
| Modulation peak | (1+m)² = 3,24 × the CW power, **+5,1 dB** | equal to the calibrated level |
| Calibration level | 1,8 × the test level | 1 × the test level |
| Amplifier headroom needed | +5,1 dB above the CW cal | none |

ISO 11452-1 calls the second reading the *constant peak test level*. It is Annex C in the 2015
edition (informative, "Constant peak test level"). It is Annex C again in the 2025 edition, where
it is **normative** and has the title "Constant peak test level for amplitude modulation". §5.4 b)
refers to it: "sine wave amplitude modulated (AM) by 1 kHz sine wave at (80) % (modulation index
m = (0,8)) [see Annex C]".

In Caffeinated EMC: `Modulation.PeakConserving`. The runner always verifies forward power CW at the
calibrated level. Then, when the modulation is peak-conserving, the runner sets the carrier
`CarrierOffsetDb` lower and switches AM on for the dwell. `PeakPowerFactor` is 3,24 for the held
carrier and 1 for the constant peak. The plan compares this factor with the amplifier rating and
the measured headroom of the cal.

## 2. Pulse modulation

ISO 11452-1 leaves the modulation to the test plan ("The characteristics of the DUT determine
the type and frequency of modulation to be used. If no values or specific modulation techniques
are agreed …"). Its defaults:

| Edition | Pulse pattern | On / period | Rate, duty |
|---|---|---|---|
| ISO 11452-1:2015 (and 2005) | PM, GSM-like burst | 577 µs / 4 600 µs | 217 Hz, 12,5 % |
| ISO 11452-1:2025 §5.4 c) | PM type 2, "similar to radar" | 3 µs / 3 333 µs | 300 Hz, 0,09 % |
| ISO 11452-1:2025 §5.4 d) | PM type 3, "similar to digital mobile services" | 500 µs / 1 000 µs | 1 kHz, 50 % |

The OEM test plans that are built on ISO 11452-2 use the 577 / 4 600 µs pattern above
800 MHz (e.g. "PM1 over 800 MHz–1,2 GHz and 1,4–2,5 GHz, repetition 217 Hz, t_on 577 µs" in the
IEEE 802.3bp automotive EMC review). The same figures are in datasheets of components that were
tested to ISO 11452-2 of the 2000 vintage. ISO 11452-2:2019 itself specifies no modulation. Its §4
refers to ISO 11452-1 for "modulation, dwell time, frequency step sizes".

In Caffeinated EMC: `Modulation.Kind = "PM"`, `PulseOnUs`, `PulsePeriodUs`; presets
`Iso11452Pulse()` (577 / 4 600), `Iso11452PulseType2()` (3 / 3 333), `Iso11452PulseType3()`
(500 / 1 000). The carrier is gated at the calibrated level. Thus `PeakPowerFactor` is 1. A
power meter that responds to the average reads carrier × duty cycle under pulse (−9 dB at 12,5 %).
That is one more reason why the forward-power check is made CW.

## 3. How R&S generators are driven

The two R&S families that the lab owns document the same division. The **modulator** (source,
polarity, state) is in `SOURce:PULM`. The **timing of the internal pulse generator** is in
`SOURce:PULSe`. There is no `PULM:INTernal:PERiod` on these instruments.

R&S SML01/02/03 operating manual (option **SML-B3** "Pulse Modulator", 1090.5403.02):
- §4.14 Pulse Modulation (Option SML-B3): source Off / Ext / Pulse Gen; period, width, delay;
  polarity Normal ("RF on with HIGH level present") / Inverse.
- §6.26 SOURce:PULM: `PULM:POLarity NORMal|INVerse` (*RST NORM), `PULM:SOURce EXTernal|INTernal`
  (*RST INT), `PULM:STATe ON|OFF` (*RST OFF), `PULM:EXTernal…` — all marked "Option R&S SML-B3".
- §6.27 SOURce:PULSe: `PULSe:PERiod` 100 ns–85 s, `PULSe:WIDTh` 20 ns–1,3 s, `PULSe:DELay`,
  `PULSe:DOUBle:STATe ON|OFF`, `PULSe:DOUBle:DELay`.

R&S SMR20/27/30/40 operating manual (2009): the pulse modulator is standard (external source at
the PULSE input). The internal pulse generator is option **SMR-B14** (1104.3982.02).
- §6.31 SOURce:PULM: `PULM:SOURce EXTernal|INTernal` (INTernal = "Internal pulse generator
  (Option R&S SMR-B14)", *RST INT), `PULM:POLarity NORMal|INVerted` (*RST NORM), `PULM:STATe
  ON|OFF` (*RST OFF), `PULM:EXTernal:IMPedance`.
- §6.32 SOURce:PULSe (Option SMR-B14): `PULSe:PERiod` 100 ns–85 s (*RST 10 µs), `PULSe:WIDTh`
  20 ns–1,3 s (*RST 1 µs), `PULSe:DELay`, `PULSe:DOUBle[:STATe]`; `TRIGger:PULSe:SOURce
  AUTO_trig|EXT_trig|EXT_Gated` (*RST AUTO). Datasheet: repetition 100 ns–85 s, width 20 ns–1 s.

In Caffeinated EMC (`ScpiGenerator.ConfigureModulation`, defaults in `DeviceProfile`):
`AM:STAT OFF` → `PULM:SOUR INT` → `PULM:POL NORM`, `PULS:DOUB:STAT OFF` (the *RST state,
sent again) → `PULS:PER <s>` → `PULS:WIDT <s>` → `PULM:STAT OFF`. Then each dwell toggles
`PULM:STAT ON|OFF`. The profile must declare the option (`pulseModulator=true`). If it does not,
the plan refuses the band and the driver refuses the command. The reason: a generator without the
option would run a "pulsed" band CW. A different make overrides the syntax with the quirks
`pulseSourceCommand`,
`pulsePeriodCommand` / `pulseWidthCommand` (`{s}` = seconds), `pulseStateCommand`
(`{state}`), `pulseInit1..N`. The SML of the virtual bench accepts exactly this vocabulary with the
ranges of the manuals and rejects all other commands. Thus the tests would catch a change back to
an undocumented command.

## Sources

- ISO/FDIS 11452-1:2025 sample (iTeh): §5.1 general conditions, §5.4 modulation a)–d), Annex C
  title — <https://cdn.standards.iteh.ai/samples/83225/aa6085c8baee4137b86e945994912fdc/ISO-FDIS-11452-1.pdf>;
  the published edition: <https://www.iso.org/standard/83225.html>.
- ISO 11452-1:2015 sample (iTeh): contents (5.4 Modulation, 5.5 Dwell time, 5.6 Frequency step
  sizes, Annex C informative "Constant peak test level"), terms 3.2 AM and 3.30 PM —
  <https://cdn.standards.iteh.ai/samples/59609/33e0f1ca76f1452e96fbd429d5cc1e75/ISO-11452-1-2015.pdf>.
- ISO 11452-2:2019 sample (iTeh): §4 test conditions per ISO 11452-1, §7.6 antenna placement —
  <https://cdn.standards.iteh.ai/samples/68557/8d73a54b021d4f569eef0d57059e2d7d/ISO-11452-2-2019.pdf>.
- Pulse pattern in OEM plans: IEEE 802.3bp "Review of main automotive EMC test requirements"
  (PM1 217 Hz / 577 µs over 800 MHz–1,2 GHz and 1,4–2,5 GHz) —
  <https://www.ieee802.org/3/bp/public/jul13/bunlon_3bp_01_0713.pdf>; a component datasheet
  tested to ISO 11452-2:2000 with "PM t_ON 577 µs, period 4600 µs" —
  <https://c9controls.com/wp-content/uploads/formidable/2/M01-Pressure-Sensor.pdf>.
- R&S SML operating manual: §4.14 pulse modulation (ManualsLib p. 92), §6.26 SOURce:PULM
  (p. 208), §6.27 SOURce:PULSe (p. 209) —
  <https://www.manualslib.com/manual/2930908/Rohde-And-Schwarz-Sml01.html?page=208>;
  contents and option list — <https://manuals.repeater-builder.com/te-files/R&S%20SML%20User/01_SML.pdf>.
- R&S SMR20/27/30/40 operating manual (2009), §4 "Pulse Modulation" / "Pulse Generator",
  §6.31 SOURce:PULM, §6.32 SOURce:PULSe, §6 TRIGger:PULSe —
  <https://scdn.rohde-schwarz.com/ur/pws/dl_downloads/dl_common_library/dl_manuals/dl_user_manual/smr_20-40_Manual_en.pdf>;
  datasheet (pulse modulator standard, SMR-B14 pulse generator option) —
  <https://www.testequipmenthq.com/datasheets/Rohde-Schwarz-SMR20-Datasheet.pdf>.
