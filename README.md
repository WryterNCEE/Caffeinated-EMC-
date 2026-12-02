# Caffeinated EMC

**Open-source software that automates EMC tests in a laboratory: radiated immunity, radiated emissions and
conducted emissions. It also operates the old instruments that commercial software does not support.**

Caffeinated EMC does radiated RF immunity tests on the hardware of a laboratory: signal generators, power
amplifiers, power meters, field probes and RF switch units. It operates GPIB instruments that are twenty
years old. It also operates the LAN instruments that replace them.

Caffeinated EMC also does radiated emissions scans and conducted emissions scans on an EMI receiver. These
two areas are preliminary (refer to [Emissions](#emissions-preliminary)).

> ⚠ **Safety.** Caffeinated EMC operates RF power amplifiers. A field probe that a laser supplies with power
> can be connected. The limits, the watchdog and RF KILL are **software** interlocks. They do not replace
> the hardware interlocks of the chamber: the door switches, the interlock of the amplifier, and an
> emergency stop that removes RF. Before you rely on Caffeinated EMC, validate it on your own bench. Start
> at a low level.

## Status

**Before version 1.0 (0.x).** All functions operate on the simulated bench that is in the program. The
laboratory of origin made supervised runs on its R&S EMS rack. These runs used instrument control,
signal-path routing, a field-probe witness and a chain-gain survey. Version 1.0 waits for a comparison
with EMC32 on that rack (refer to [docs/roadmap-1.0.md](docs/roadmap-1.0.md)). Until your laboratory
validates the program, use your accredited system for accredited tests.

## What the program does

- **It calibrates the field** in a closed loop on a field probe. The calibration can be at one point (the
  reference point of ISO 11452-2). It can also be a uniform field area that the program calculates with
  the IEC 61000-4-3 rule (16 points, a minimum of five points, or your own grid). The program does the
  amplifier saturation check of the standard. Calibration methods are data. Presets for IEC 61000-4-3,
  ISO 11452-2, ISO 11451-2 and RTCA DO-160 are supplied.
- **It does the test** by the substitution method. It applies the calibrated forward power, and it either
  levels the power on the power meter or replays it. The steps are logarithmic, linear, or the spot
  frequencies of a product standard. The signal is CW, AM, pulse or FM. Each band has its own settings.
  Templates for IEC 60601-1-2, CISPR 35, IEC 60945 and IEC 61000-6-1 are supplied.
- **It monitors the EUT** with ping, TCP, a serial port or a camera (LED state, display change, motion).
  It keeps evidence clips. You can mark events manually. The program can find the susceptibility threshold.
- **It keeps the record** that an ISO/IEC 17025 laboratory must have. Each session folder contains the
  data that the run used, a report, and a SHA-256 manifest. An audit log records each change to the data
  of the laboratory. An anchor folder that is not on the PC holds the hash of each record.
  `caffeinated-selftest --verify` examines them. Refer to
  [docs/records-and-auditability.md](docs/records-and-auditability.md).
- **It imports from EMC32**: devices, setups, calibration tables, correction tables and templates.

## Emissions (preliminary)

The two emissions areas have their own windows. They use the same tables, limit lines, equipment register,
report templates and records functions. The laboratory of origin rehearsed them on a simulated receiver and
in chamber with a comb generator.
Do not use them for an accredited test.

- **Radiated emissions.** The Emissions window and the `caffeinated-emissions` tool operate a Keysight
  N9038A MXE receiver and a Sunol mast and turntable.
  - A template gives the bands, the detectors, the antenna factor, the cable loss, the preamplifier gain
    and the limit lines.
  - The program examines the plan before the run. It refuses a plan that the receiver cannot do.
  - The prescan uses the EMI receiver application or the spectrum analyzer with maximum hold, at each
    mast height, turntable angle and polarisation that the template gives.
  - The program finds the peaks and compares them with the limit lines. You can also mark the points on
    the chart.
  - The finals measure each point with the detectors of the template. The program can turn the turntable
    and move the mast to find the maximum.
  - The program imports the factors, the limits and the setups of TDK Emissions Lab.
  - Refer to [docs/emissions-scan.md](docs/emissions-scan.md) and
    [docs/emissions-tdk-import.md](docs/emissions-tdk-import.md).
- **Conducted emissions.** The Conducted window operates the same receiver with a LISN.
  - A template gives the lines (L1, L2, L3, N), the frequency ranges, the correction factors and the
    two limit lines (quasi-peak and average).
  - The program stops at each line. You connect the LISN to that line, and then you continue.
  - The prescan reads two traces in one scan. The program compares the peaks with the two limit lines.
  - The finals measure at the markers. The record gives a result for each line and one for the test.
  - The program refuses 0 dB of input attenuation unless the template permits it.
  - Refer to [docs/conducted-emissions.md](docs/conducted-emissions.md).

Each run writes a record with the scan data, the finals, a report and a SHA-256 manifest, as the immunity
sessions do.

## How the program is different

- **Few drivers, many profiles.** Four driver classes (generator, power meter, field probe, switch unit)
  are sufficient for the bench. Each instrument is data, not code: a profile, and a device pack that
  contains its quirks.
- **Transports.** VISA (GPIB, USB and LAN through the VISA that is installed), SCPI on TCP, and a
  simulated bench. The simulated bench behaves the same as the rack where this is important. A
  Prologix/AR488 serial transport is planned. It is not built.
- **Safety is part of the architecture.**
  - An independent watchdog monitors the reflected power and the forward power. It trips if the forward
    power is more than the rating of the amplifier, or if it is far from the calibration.
  - Each amplifier in the path has its limits.
  - Before RF comes on, the program compares the modulated peak with each rating.
  - On each exit path of a run, the program sets RF off and reads the state back.
  - The program moves relays only after it proves that RF is off.
  - RF KILL is always available.
- **No installation.** The program is one folder. Copy the folder and start `caffeinated.exe`. The
  program operates on the same PC as your other software. It does not share the bus with EMC32.

## Requirements

- Windows 10 or 11, x64.
- For real instruments: a VISA runtime (NI-VISA, Keysight IO Libraries or R&S VISA). Caffeinated EMC loads
  the VISA that is installed. It does not supply one.
- The Microsoft Edge WebView2 Runtime, for the preview of the report layout. Current versions of
  Windows 10 and 11 have it. Caffeinated EMC does not supply it.
- For a LUMILOOP LSProbe: the LUMILOOP LSProbe TCP Server on the bench PC.
- To build from source: the .NET 8 SDK.

## Install and update

1. Download `CaffeinatedEMC-x.y.z.zip` from [Releases](https://github.com/WryterNCEE/Caffeinated-EMC-/releases).
2. Compare the file with `CaffeinatedEMC-x.y.z.zip.sha256`.
3. Unzip the file into its own folder (for example, `C:\CaffeinatedEMC\CaffeinatedEMC-x.y.z\`). An
   installer, administrator rights and a .NET installation are not necessary. The folder contains the
   runtime.
4. Start `caffeinated.exe`. The program starts with no data.
   - **Help → Load the simulated bench** gives you a virtual rack. You can try all functions with no
     hardware.
   - **Devices → Scan for instruments** finds the real instruments.
5. To use one data folder for all versions, set the environment variable `CAFFEINATED_DATA`. Give it a
   folder that is not in the program folders. If you do not set it, the data is in `CaffeinatedData`
   adjacent to `caffeinated.exe`. If the program cannot write to that folder (for example, below Program
   Files), it uses `%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData` and tells you.
6. Before a session, start `caffeinated-selftest.exe`. It examines the data and the instruments. It
   changes nothing.

**Update.** Help → *Check for updates* looks at the releases of this repository. When you click, the
program does these steps:

1. It downloads the new zip file.
2. It makes sure that the SHA-256 is correct.
3. It unpacks the file into a **new** `CaffeinatedEMC-x.y.z` folder adjacent to the current folder.

The program does not replace the current version. It does not update automatically, and it does not
update during a run. The old version stays installed. You can go back to it, and it is the software that
made its sessions. The check at start is off by default. Thus a bench that is not connected to the
internet makes no outgoing calls.

## Build from source

```
dotnet build Caffeinated.sln
dotnet test tests\Caffeinated.Tests\Caffeinated.Tests.csproj
dotnet test tests\Caffeinated.App.Tests\Caffeinated.App.Tests.csproj
powershell -File build\publish.ps1 -Zip
```

The build and the tests use no hardware. The tests use the simulated bench. Do the two test commands one
after the other, not at the same time, because they use the same build output. The bench diagnostic tools
in `tools\` have their own `build.cmd` ([docs/bench-tools.md](docs/bench-tools.md)).

## Documentation

- The user guide is in the program: **Help → User Guide**, or **F1** for the current tab.
- [docs/architecture.md](docs/architecture.md): where the parts are, and what must not break.
- [docs/field-calibration-standards.md](docs/field-calibration-standards.md): what each standard
  specifies for a field calibration.
- [docs/emissions-scan.md](docs/emissions-scan.md): the radiated emissions scan, and what the program
  sends to the receiver.
- [docs/conducted-emissions.md](docs/conducted-emissions.md): the conducted emissions area.
- [docs/records-and-auditability.md](docs/records-and-auditability.md): the records as ISO/IEC 17025
  sees them.
- [docs/release-process.md](docs/release-process.md): how a release is made and identified.
- [docs/design-plan.md](docs/design-plan.md): the first plan (historical).

## Scope

- **Radiated immunity.** IEC 61000-4-3 and ISO 11452-1/-2, and the product standards that refer to them.
- **Conducted immunity (IEC 61000-4-6).** The design permits it, because the levelling engine controls
  an abstract quantity. There is no schedule for it.
- **Radiated emissions.** This area is **preliminary**. The laboratory rehearsed it on a simulated
  receiver and positioner. When this text was written, no real scan had given data. Do not use this area
  for an accredited test.
- **Conducted emissions.** This area is also **preliminary**. It operated only on the simulated receiver.
  A comparison on a bench is necessary before it is more than preliminary.
- **Support.** There is no support agreement. This is the tool of a laboratory that uses it, and the
  laboratory shares it. Issues, device profiles and drivers are welcome.

## License

Apache-2.0 (refer to LICENSE and NOTICE). The project accepts contributions under the Developer
Certificate of Origin (refer to CONTRIBUTING.md). For security reports, refer to SECURITY.md.
