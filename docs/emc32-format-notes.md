# EMC32 file format — reverse-engineering notes (for the importer)

Source: the EMC32 program directory, copied from the bench PC (`Execute/`). The directory is
gitignored and R&S-proprietary, and it is never committed. These are **interoperability
notes**. They come from the observation of the shipped example files. These notes reproduce
no R&S files and no R&S code.

## Container format
- **Encoding:** UTF-16 LE, BOM-prefixed.
- **Structure:** INI-style — `[Section Name]` headers, `Key = Value` pairs.
- **Numbers:** engineering exponent, e.g. `80.000000000E+6` (= 80e6). Space after `=`.
- **⚠ Hidden delimiter (2026-07-09, live lab dump):** the Device List `SignalPath SwitchPath`
  values are TAB-separated. They *also* end each sub-field with **U+007F (DEL)** —
  `TS-RSP<TAB>DC6180-NRVDA<DEL>`. `Trim()` does not remove DEL. A parser that trims only
  whitespace keeps this character, which you cannot see, in name comparisons. Then the
  comparisons fail and the parser gives no message. Split on `\t` and on `\x7F`.
- **Not-measured cells:** tables from before 2011 write `---` in value columns. Skip the row.
- **Tables:** a `[TableValues]` section has **tab-delimited** rows. A `[TableHeader]`
  block above it gives `Name`, `Unit`, `ColTyp`, `Intpol` (the interpolation flag of each
  column) and `Format` as tab-delimited header rows.
- Each file starts with `[FileInfo]`: `Author`, `Version`, `MeasClass`, `Start`, `Stop`.
  `MeasClass = 1 EMS radiated` is our target (also seen: `4 EMI conducted`).

## File types → Caffeinated EMC domain mapping
The list of extensions comes from the example `Data/` tree:

| EMC32 extension | Contents | Caffeinated EMC type (Caffeinated.Core) |
|-----------------|----------|------------------------|
| `.ReferenceCalib` | Uniformity calibration table (the playback input) | `CalTable` / `CalPoint` |
| `.EMSConfiguration` | Immunity test definition (level, modulation, dwell, steps, HW setup ref) | `TestTemplate` |
| `.HardwareSetup` | Signal path: generator/amp/probe/sensor roles + paths | `HardwareSetup` |
| `.Transducer` | Frequency/correction-dB table (antenna factor, probe, current probe) | `CorrectionTable` |
| `.Attenuation` | Path/cable loss table | `CorrectionTable` (role=Cable/Coupler) |
| `.LimitLine` | Pass/fail limit vs frequency | (EMI-side; out of scope for radiated immunity) |
| `.FrequencyList` | Explicit frequency point list | `FrequencyList` |
| `.EUTConfiguration` | EUT metadata | (session metadata later) |
| Device List (separate file, in the live data path — NOT in program dir) | role→instrument binding + GPIB addresses | `DeviceProfile` set |

## `.ReferenceCalib` (uniformity cal) — the key format
`[TableSettings] TableType = 45 Reference Calibration Table`. Frequency (MHz), then one
triple for each polarization:

| Header | Unit | → |
|--------|------|---|
| Generator Level | dBm | `CalPoint.GeneratorLevelDbm` |
| Transducer Level | W | `CalPoint.ForwardPowerW` |
| Immunity Level | V/m | `CalTable.CalLevel` (when constant — see below) |

**The polarization order is NOT fixed. Read it from the header.** The `[TableHeader] Name`
row gives each column the label `…/H` or `…/V`. The spacing is not constant
(`Generator Level/H`, `Generator Level / V`). In a live lab dump of 1,759 cal files,
**1,666 are H-first** and 36 are V-first. 42 files have one unlabelled triple (conducted),
2 are H-only and 11 have no header. An importer that assumes an order exchanges V and H and
gives no message. Caffeinated EMC did this until 2026-09-21. The error was found before it
got to a bench. The importer now finds the columns from the header. The importer reads a
file with no readable header as the single unlabelled layout, never as a pair from a guess.
V (or unlabelled) → table `name`; H → table `name (H)`.

**Immunity Level has two meanings.** In a true reference cal it is constant (10 V/m on each
row). It is the level to which the table was normalised. The importer imports it as
`CalTable.CalLevel`, and playback scales from this value. In the uniformity grid files for
each position (`…_01`…`_20`), it is the field *measured* at that probe position. There it
changes from row to row (17.5–18.5 V/m from an 18 V/m run). Those files are not playback
tables, and the importer imports them with `CalLevel = null`.

**The frequency grid is not exact arithmetic.** EMC32 builds its 1 % grid in this way: it
rounds each step to ~10 significant digits and calculates the next step from the *rounded*
value. The 50th point of a real cal is 131.5705459 MHz, but 80 × 1.01⁵⁰ is 131.57054574751.
This is a relative difference of 1.2e-9, and the difference continues to increase.
`CalTable.SamePointTolerance` (1 ppm) is there for this reason. At a tolerance of 1e-9,
playback of each real cal was not possible above 131 MHz.

**One frequency can occur two times.** A cal that goes across an amplifier boundary has the
boundary frequency in the two subranges (…991.74, **1000.0**, **1000.0**, 1010.0…). There is
one row for each amplifier, and the drive levels are different. Caffeinated EMC uses the
first row (the amplifier of the lower band). This is correct for a segment that *ends*
there. For a segment that *starts* there, it under-drives (the safe direction). The table is
not yet split for each subrange.

EMC32 does not store `HeadroomDb`. The importer imports it as 0. The AM-headroom validator
gives a warning (one time for each segment) until a Caffeinated EMC calibration measures it.
A test below the cal level gives this headroom.

**Look at the table before playback.** Real cal tables contain points that no person would
select to reproduce. The live 2015 H-pol table drives +10 to +13 dBm across 88–110 MHz for
only ~50 W out. The amplifier MaxInput in the Device List of the same lab is 0 dBm. Thus the
amplifier was ~20 dB into compression when the point was recorded.
`caffeinated-import --report` prints the drive and power extremes of each table. The plan
validator refuses each point above the drive ceiling of the generator before RF.

## `.EMSConfiguration` (test template) — key fields
`[Immunity] RCTable` gives the name of the reference cal table (`folder\table`). If that
table was imported, the importer binds the segments to it by leaf name and logs the binding
for review. `ImmunityLevel` is **per subrange**. A live template that the lab uses
frequently runs 3 / 3 / 1 V/m against a 10 V/m cal. EMC32 scales, and Caffeinated EMC also
scales, through `BandSegment.TargetValue`.
`[Subrange1]`: `ImmunityLevel` (V/m), `Generator ModType`/`ModFreq`/`ModAmDepth`
(→ `Modulation` — depth 80, rate 1000), `StepMode`/`StepSize` (1 = 1 % log),
`DwellTime`, `Upper/LowerTolerance`. `[Immunity]`: `LevelUnit`, `HWSetup` (path
reference like `EMS radiated\IMS Radiated`), `SubrangesNo` (→ our band segments).

## `.HardwareSetup` — key fields
`[Subrange N]`: `Generator`, `Sensor` (field probe), `Amplifier`, `FwdPwrMtr`/`RevPwrMtr`
(power-meter sensor roles), and explicit path names (`GenAmpPath`, `AmpFwdPath`,
`AmpRevPath`). Roles are logical names that are resolved against the Device List.
`StartFrequency`/`StopFrequency` per subrange → one Caffeinated EMC `BandSegment` each.

## Importer — BUILT (P0, 2026-07-07)
`Caffeinated.Data/Emc32Import/` (`Emc32File` reader + `Emc32Importer` parsers). Imported
objects have the flag **ReviewRequired = true** (design-plan §7.4). An import log records
each unmapped key and each unresolved device-role binding. The import is one-way
(EMC32 → Caffeinated EMC). It never writes EMC32 files.
It is connected to the app: File → Import EMC32 folder.

**Smoke-test result against the real shipped examples (`Execute/Data`, 2026-07-07):**
**175 objects imported, 0 failures** — 36 cal tables, 12 templates, 40 hardware setups,
87 correction tables. The `EN61000-4-3 Example.ReferenceCalib` came in as 255 points,
80–1000 MHz, first point −10.99 dBm / 35.0 W. This agrees exactly with the source, which
was read manually. EMI-conducted hardware setups import with empty roles, because they use
Receiver/Transducer and not the radiated roles Generator/Amplifier/Sensor. This was
expected and is out of P0 scope. The importer logged these setups and did not count them as
failures.

**Remaining:** the binding of device roles to Caffeinated EMC device profiles needs the live
Device List of the lab (not in the program dir). Until then, imported setups have role names
that the user must bind.
