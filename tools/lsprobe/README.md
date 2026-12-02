# lsprobe — SCPI-over-TCP bench terminal (LUMILOOP LSProbe + LAN/LXI)

A zero-install bench tool (rackmap/chaincheck/probecheck family) for the **LUMILOOP
LSProbe**, which is reached over **SCPI/TCP** via the LSProbe TCP Server.

## Why this (and not probecheck)

`probecheck` reverse-engineers a compiled vendor DLL (the ETS/HI-6005 path). The LUMILOOP
needs none of that — its protocol is plain SCPI over a TCP socket. This tool just
**connects, reads the identity, tries candidate field queries, and gives you a live SCPI
prompt** so you can confirm the exact field-strength command from the LSProbe manual.

## What Caffeinated EMC needs from a session here

1. The **field-strength query** that returns a V/m number (goes into the device profile's
   `fieldReadCommand` quirk).
2. The **host:port** of the LSProbe TCP Server (goes into the profile's `tcp://host:port`
   transport).

With those two, the LUMILOOP works in Caffeinated EMC as a device profile — no new code.

## Build & run (on the bench PC, LSProbe TCP Server running)

```
build.cmd                       :: produces lsprobe.exe
lsprobe localhost 10000         :: connect; identity + candidate sweep; then a SCPI prompt
lsprobe localhost 10000 --auto  :: same but skip the prompt (just the sweep), then exit
```

At the `SCPI>` prompt, type any query (e.g. paste the field command from the manual) and
see the reply. Blank line or `quit` to exit. A transcript is written to `lsprobe_*.txt`.

## Safety

- A field probe is a **passive receiver** — SCPI queries emit nothing.
- Everything the tool sends on its own is a query; the interactive prompt sends what you
  type, so don't send state-changing commands unless you intend to.
- The port/address come from the LSProbe TCP Server's own configuration.

Send the `lsprobe_*.txt` transcript back (highlighting the query that returned V/m) to
finalize the Caffeinated EMC LUMILOOP profile.
