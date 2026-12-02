# rackmap — EMS test rack hardware mapper

Single-file Windows tool that maps the instruments reachable from the EMC32
controller PC. No installation, no Python, no admin rights: copy
**`rackmap.exe`** (plus `rackmap.exe.config`) to the PC on a USB stick and run
it from a `cmd` window.

## What it does

1. Loads the PC's existing VISA library (`visa32.dll` — already present on any
   EMC32 machine) and enumerates every VISA resource (GPIB / TCPIP / USB / serial)
2. Sends identification queries to each instrument found
3. Brute-force scans GPIB addresses 1–30 to catch devices enumeration missed
4. Checks for a LUMILOOP LSProbe TCP server (skips gracefully when none is running)
5. Names each instrument it recognises (the R&S EMS rack's generators, meters,
   switch panel and AR amplifiers — the list is `Known` in `Program.cs`) and
   writes a timestamped `rackmap_*.txt` report

## Safety

- **Query-only.** The tool sends `*IDN?` (and the older Amplifier Research
  `ID?`) — identification requests. It never changes settings, never touches
  RF output, never sends `*RST`.
- Serial (COM) ports are **listed but not queried** — blind writes at unknown
  baud rates aren't worth it.
- **Do not run while EMC32 has a test in progress.** Both programs share the
  GPIB bus; two controllers talking at once produces confusing errors on both
  sides. Idle bench = fine.

## Usage

```
rackmap.exe                          normal run, report next to the exe
rackmap.exe --board 1                scan GPIB board 1 instead of 0
rackmap.exe --no-scan                skip the address 1-30 brute scan (faster)
rackmap.exe --lsprobe 192.168.0.5:10000    LSProbe server elsewhere
rackmap.exe --no-lsprobe             skip the LSProbe check
rackmap.exe --timeout 4000           slower instruments (ms)
rackmap.exe --out C:\temp\map.txt    explicit report path
```

The brute scan takes up to ~30 s if many addresses are empty; that's normal.
Keep the `rackmap_*.txt` file with your bench records: it is the bus map the
device profiles' addresses come from.

## Requirements

- Windows with .NET Framework 4.0+ (built into Windows 8/10/11; on Windows 7
  check *Programs and Features*). If the controller PC is older than that,
  report back the exact Windows version and a .NET 2.0 build can be produced.
- A VISA installation (NI-VISA or R&S VISA) — guaranteed present on the EMC32
  PC. Without it the tool still runs and says so cleanly.

## Rebuilding

`build.cmd` — compiles `Program.cs` with the C# compiler that ships inside the
.NET Framework (`%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe`).
No SDK or IDE required.
