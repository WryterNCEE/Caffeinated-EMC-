# Caffeinated EMC

**Open-source EMS immunity test automation for EMC labs — built for the benches the big vendors left behind.**

Caffeinated EMC runs radiated RF immunity tests on real lab hardware: signal generators, power amplifiers,
power meters, field probes and RF switch panels — including GPIB instruments twenty years old that
commercial suites no longer support, and the LAN gear that will replace them.

> ⚠ **Safety.** Caffeinated EMC keys RF power amplifiers, and a laser-powered field probe may be connected.
> Its limits, watchdog and RF KILL are **software** interlocks: they are not a substitute for the
> chamber's hardware interlocks (door switches, the amplifier's own interlock, an emergency stop
> that removes RF). Validate Caffeinated EMC on your own bench, at low level first, before you rely on it.

## Status

**Pre-1.0 (0.x).** Everything runs on the built-in simulated bench, and supervised runs have been
made on the originating lab's R&S EMS rack: instrument control, signal-path routing, a field-probe
witness, a chain-gain survey. Version 1.0 waits for a side-by-side comparison with EMC32 on that
rack (see [docs/roadmap-1.0.md](docs/roadmap-1.0.md)). Until your own lab has validated it, keep
your accredited system authoritative for accredited tests.

## What it does

- **Calibrate the field** closed-loop on a field probe: a single point (ISO 11452-2's reference
  point), or a uniform field area combined by the IEC 61000-4-3 rule (16-point, five-point minimum,
  or your own grid), with the standard's amplifier saturation check. Calibration methods are data:
  presets for IEC 61000-4-3, ISO 11452-2, ISO 11451-2 and RTCA DO-160 ship with it.
- **Run the test** by substitution: the calibrated forward power, levelled on the power meter or
  replayed, at log or linear steps or a product standard's spot frequencies, CW, AM, pulse or FM,
  band by band. Templates for IEC 60601-1-2, CISPR 35, IEC 60945 and IEC 61000-6-1 are built in.
- **Watch the EUT** over ping, TCP, a serial port or a camera (LED state, display change, motion),
  with evidence clips; mark events by hand; search for the susceptibility threshold.
- **Keep the record** an ISO/IEC 17025 lab needs: every session folder carries what the run used,
  a report, and a SHA-256 manifest; every change to the lab's data is in an audit log; an anchor
  folder off the PC holds every record's hash; `caffeinated-selftest --verify` checks them. See
  [docs/records-and-auditability.md](docs/records-and-auditability.md).
- **Import from EMC32**: devices, setups, calibration and correction tables, templates.

## What makes it different

- **Few drivers, many profiles.** Four driver classes (generator, power meter, field probe, switch
  unit) cover the bench; each instrument is data — a profile and a device pack of quirks — not code.
- **Transports:** VISA (GPIB, USB and LAN through whichever VISA is installed), SCPI over TCP, and a
  simulated bench that behaves like the rack where it matters. A Prologix/AR488 serial transport is
  planned, not built.
- **Safety is architecture.** An independent watchdog (reflected power, forward power over the
  amplifier's rating or far from the calibration), limits per amplifier in the path, the modulated
  peak checked against every rating before RF, RF off read back on every exit path, relays moved
  only with RF proven off, an RF KILL that is always live.
- **Zero-install.** A self-contained folder: copy it, run `caffeinated.exe`. It runs beside your existing
  software and refuses to share the bus with EMC32.

## Requirements

- Windows 10 or 11, x64.
- For real instruments: a VISA runtime (NI-VISA, Keysight IO Libraries or R&S VISA). Caffeinated EMC loads
  the one installed; it redistributes none.
- The Microsoft Edge WebView2 Runtime, for the report layout preview. Current Windows 10 and 11 have it;
  Caffeinated EMC does not redistribute it.
- For a LUMILOOP LSProbe: the LUMILOOP LSProbe TCP Server on the bench PC.
- To build from source: the .NET 8 SDK.

## Install & update

1. Download `CaffeinatedEMC-x.y.z.zip` from [Releases](https://github.com/WryterNCEE/Caffeinated-EMC-/releases), check
   it against `CaffeinatedEMC-x.y.z.zip.sha256`, and unzip it to its own folder (e.g. `C:\CaffeinatedEMC\CaffeinatedEMC-x.y.z\`).
   No installer, no admin, no .NET install — the runtime is bundled.
2. Run `caffeinated.exe`. It starts empty. **Help → Load the simulated bench** gives you a virtual rack to
   explore everything offline; **Devices → Scan for instruments** finds the real one.
3. Set a `CAFFEINATED_DATA` environment variable to a folder outside the versioned app folders to share one
   data folder across versions. Without it, data lives in `CaffeinatedData` beside `caffeinated.exe`; if that folder
   can't be written (an install under Program Files), Caffeinated EMC uses `%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData` and
   says so.
4. Run `caffeinated-selftest.exe` before a session: a read-only check of the data and the instruments.

**Updating:** Help → *Check for updates* looks at this repository's releases. On your click it
downloads the new zip, verifies its SHA-256, and unpacks it as a **new** `CaffeinatedEMC-x.y.z` folder beside
the current one — never in place, never automatically, never during a run. The old version stays
installed as your rollback, and as the exact software that produced its sessions. The startup
check is opt-in and off by default, so an offline bench makes no outbound calls.

## Build from source

```
dotnet build Caffeinated.sln
dotnet test Caffeinated.sln
powershell -File build\publish.ps1 -Zip
```

Everything builds and tests with no hardware: the tests run against the simulated bench. The bench
diagnostics under `tools\` are built with their own `build.cmd` ([docs/bench-tools.md](docs/bench-tools.md)).

## Documentation

- The user guide is in the app: **Help → User Guide**, or **F1** for the tab you are on.
- [docs/architecture.md](docs/architecture.md) — where things are and what must never break.
- [docs/field-calibration-standards.md](docs/field-calibration-standards.md) — what each standard asks of a field calibration.
- [docs/records-and-auditability.md](docs/records-and-auditability.md) — the ISO/IEC 17025 view.
- [docs/release-process.md](docs/release-process.md) — how a release is made and identified.
- [docs/design-plan.md](docs/design-plan.md) — the original plan (historical).

## Scope (honest)

Radiated immunity: IEC 61000-4-3 and ISO 11452-1/-2, and the product standards that call on them.
Conducted immunity (IEC 61000-4-6) is designed for — the levelling engine targets an abstract
quantity — but not scheduled. Radiated emissions are **preliminary**: a scan tool and an Emissions
window for the Keysight N9038A MXE with a Sunol positioner, and TDK Emissions Lab factor and limit
import, rehearsed on a simulated twin. No real scan had produced data when this was written, and
nothing in it is for an accredited test. No support SLA: this is a working lab's tool, shared. Issues, device profiles and driver contributions are welcome.

## License

Apache-2.0 (see LICENSE and NOTICE). Contributions are accepted under the Developer Certificate of
Origin (see CONTRIBUTING.md). Security reports: see SECURITY.md.
