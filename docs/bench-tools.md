# The bench tools

Caffeinated EMC includes a set of small programs for the bench PC. Two programs come with each release, beside
`caffeinated.exe`. The other five are single-file diagnostics that you build one time and keep on a USB stick.
An installer or administrator rights are not necessary for these tools.

Each tool that talks to an instrument is **query-only unless its row says otherwise**: it never
enables RF, never sends `*RST`, never moves a relay and never switches a probe laser.

## Shipped with Caffeinated EMC

| Tool | What it is for | Talks to instruments? |
|---|---|---|
| `caffeinated-selftest.exe` | A read-only confidence check before a session: the data folder loads, the setups are bound, the templates plan, the instruments answer `*IDN?`. `--offline` touches no instrument. `--verify [folder]` calculates the hashes of session records again and compares them with their manifests and the audit log. `--validate [folder]` writes the software validation record. | Queries only, and none with `--offline`, `--verify` or `--validate` |
| `caffeinated-import.exe` | It imports an EMC32 data folder into a Caffeinated EMC data folder: devices, setups, calibration and correction tables, frequency lists, templates. It never overwrites a file that exists. `--report <data-folder>` prints a drive and power summary of the calibration tables. | No |

The two tools use the same data folder as the app. This is `CAFFEINATED_DATA` if it is set. If not, it is `CaffeinatedData` beside the program.
If that is not found, it is `%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData` (refer to the user guide, *Sessions & records*). `caffeinated-import` gets
the folder from its command line and holds the data-folder lock while it writes.

## Bench diagnostics (build with `build.cmd`)

Each tool has its own folder (in `tools\` in the public repository) with a `build.cmd`. The `build.cmd`
compiles the tool with the C# compiler that comes with Windows (.NET Framework 4.x). Thus you can
build the tool again on a bench PC that has no SDK. CI builds all five tools on each push.

| Folder | Tool | What it is for | Talks to instruments? |
|---|---|---|---|
| `hardware-mapper` | `rackmap.exe` | It maps what is on the bus: VISA resources, a brute GPIB scan of addresses 1–30, a LUMILOOP TCP server. It names the instruments that it knows and writes `rackmap_*.txt`. | `*IDN?`, and the legacy `ID?` to a listener that does not answer. Serial ports are listed, and the tool never writes to them. |
| `chaincheck` | `chaincheck.exe` | It rehearses the levelling chain without RF: it reads the state of the generator, reads the power meter, reads the field probe. `--gen`, `--meter` and `--probe` give your addresses. | Queries only, and none that names a measurement function (`MEAS:VOLT?`, `MEAS:POW?` reconfigure a meter); RF is never enabled. |
| `probecheck` | `probecheck.exe` | It finds how to call the ETS-Lindgren field-probe SDK for an HI-6005. A plain run only examines the DLL. | None in a plain run. `--call` reads the probe (passive). |
| `caffeinated-probe` | `caffeinated-probe.exe` | It connects the HI-6005 to Caffeinated EMC: the vendor SDK is behind a SCPI-over-TCP endpoint that a device profile can address. `--sim` runs with no probe, and identifies as `SIMULATED` (Caffeinated EMC refuses it beside a real generator). | It reads the probe (passive); `ZERO` zeroes it on request. If there is no probe, it answers `NAN`, never 0. |
| `lsprobe` | `lsprobe.exe` | A SCPI terminal for the LUMILOOP LSProbe TCP server (and all LAN/LXI instruments). | What it sends without your input is a query. **The prompt sends all that you type**, and this includes commands that change state — also the state of the laser of the LSProbe. |

The tools write their reports (`rackmap_*.txt`, `chaincheck_*.txt`, `probecheck_*.txt`, `lsprobe_*.txt`) adjacent
to the tool. Git ignores these reports, because they describe a real bench.

The `README.md` of each folder gives the full usage of the tool.
