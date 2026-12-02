# probecheck — ETS-Lindgren field-probe SDK binding discovery

A zero-install bench diagnostic (same family as `rackmap` and `chaincheck`) that works
out how Caffeinated EMC should talk to the **HI-6005 field probe**.

## Why this exists

EMC32 doesn't speak raw serial to the HI-6005. Its `Hi6005.dll` wraps `FldProbe.dll`,
which wraps **`ETSProbe.dll` — the ETS-Lindgren "Probe DLL" vendor SDK** — and that SDK
owns the serial/fiber protocol behind a clean C API (`ETS_CreateProbe`,
`ETS_ReadFieldSynchronous`, `ETS_ZeroProbe`, …). Caffeinated EMC wants to load that same DLL and
P/Invoke it, exactly how it already dynamically loads `visa32.dll`. This tool confirms
the DLL, resolves its exports, and (optionally) reads a live field — so the Caffeinated EMC driver
is written to fact, not guesswork.

## Safety

- **A plain run makes NO calls into the SDK and never touches the probe** — it only loads
  the DLL, lists which exports are present, and reads file metadata. Completely safe.
- A field probe is a **passive receiver** — reading it emits nothing.
- The experimental live-read (`--call`) guesses call signatures and is guarded so a wrong
  guess is logged rather than fatal, but only run it when you're ready.
- Don't run `--call` while EMC32 has the probe open on the same COM port.

## Build & run (on the bench PC)

```
build.cmd                     :: produces probecheck.exe (x86 — required; the SDK is 32-bit)
probecheck                    :: safe survey; writes probecheck_<timestamp>.txt
probecheck --call COM2        :: also attempt a guarded live field read (probe plugged in)
probecheck --dll=<full path>  :: if the SDK isn't in a standard EMC32 folder
```

It searches the usual EMC32 install paths for `ETSProbe.dll`; if it can't find it, copy
`ETSProbe.dll` (and its siblings `Hi6005.dll`, `FldProbe.dll`) next to `probecheck.exe`,
or pass `--dll=`.

## What to send back

The generated `probecheck_*.txt`, **and `EtsiApps.chm` if the survey reports it present** —
that help file documents the exact call signatures, which together with the live-read
results lets the Caffeinated EMC HI-6005 driver be finalized to spec.

## Notes

- If load fails with a bitness error, the exe was built 64-bit — rebuild with `build.cmd`
  (it targets x86).
- This tool is read-only toward instruments and never enables RF.
