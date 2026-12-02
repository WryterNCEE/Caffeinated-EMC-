# chaincheck — read-only leveling-chain rehearsal

Companion to `rackmap.exe` (same zero-install pattern: copy `chaincheck.exe` +
`chaincheck.exe.config` to the EMC32 controller PC and run from `cmd`). Where
rackmap asks *"who is on the bus?"*, chaincheck asks *"can the leveling loop's
instruments actually be worked with?"* — exercising the exact code paths the
future leveling engine will use, without changing anything.

## What it does

| Section | Instrument | What happens |
|---------|-----------|--------------|
| 1 | Generator (SML03 @ GPIB0::30) | `*IDN?` + read-only state snapshot: `FREQ?`, `POW?`, `OUTP?`, `AM:STAT?` |
| 2 | Power meter (NRVD @ GPIB0::20) | `*IDN?`, then **dialect discovery** (tries `MEAS1?`, `SENS1:DATA?`, `FETC1?`, `READ1?` — and `FETC? (@2)`, `READ? (@2)`, `SENS2:DATA?` for channel B — until one returns a number), then 5 live samples of both channels |
| 3 | Field probe (HI-6005 @ COM2) | Opens the port (19200 7O1 default), listens 2 s for streaming data, then tries conservative Holaday-era data requests (`D`, `S`, `B`, `T`) |
| 4 | Summary | Chain-readiness verdict + report file `chaincheck_*.txt` |

## Read-only policy

Every command sent is a query. No settings are written, **RF output is never
enabled**, no `*RST`, no relay switching. `READ`-class queries and the bare
`MEAS1?` (the read Caffeinated EMC itself uses) trigger a measurement acquisition (that's
the point) but change no configuration. A `MEAS` query that names a function —
`MEAS:VOLT?`, `MEAS:POW?` — is CONFigure + READ and sets the channel's function
and unit: on the bench NRVD those flipped channel B from dBm to W, so chaincheck
no longer sends them.
`SYST:ERR?` is read at the end to drain any "unknown command" errors our own
dialect probing queued — that touches only the error queue.

**Do not run while EMC32 has a test in progress** (shared GPIB bus + COM port,
and EMC32 holding COM2 open will make section 3 fail with "access denied" —
that's EMC32's lock, not a fault).

## Usage

```
chaincheck.exe                          full run, defaults from the bus map
chaincheck.exe --samples 20 --interval 250    longer meter watch
chaincheck.exe --probe-listen-only      open COM2 but send nothing
chaincheck.exe --probe-baud 9600 --probe-format 7O1   older probe settings
chaincheck.exe --probe-cmd D            send a single specific probe query
chaincheck.exe --no-probe               GPIB sections only
chaincheck.exe --gen GPIB0::15::INSTR --no-meter --no-probe   poke a single address
```

That last form is also handy for the GPIB0::15 mystery once the SMR20's
front-panel address is known.

## Notes for interpreting results

- **Meter dialect discovery**: whichever query wins gets recorded in the
  report — that string goes straight into the NRVD driver spec.
- **Probe silent?** Check the probe/laser is powered, then try
  `--probe-baud 9600`. The definitive HI-6005 command set is in ETS manual
  H-600089; failing that, a serial port monitor watching EMC32 talk to COM2
  reveals the exact protocol in one test run.
- Deliberately untested: TS-RSP (no safe query protocol known yet),
  amplifier interface @ GPIB0::29 (need the AR remote manuals first).

## Rebuilding

`build.cmd` — same in-box .NET 4.0 compiler as rackmap, no SDK needed.
