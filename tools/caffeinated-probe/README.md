# caffeinated-probe — ETS-Lindgren field-probe bridge (HI-6005)

Makes the **HI-6005** field probe usable from Caffeinated EMC by turning the ETS-Lindgren vendor
SDK into a SCPI-over-TCP endpoint.

## Why a bridge

The HI-6005 is driven through `ETSProbe.dll`, a **32-bit** vendor SDK. Caffeinated EMC (`caffeinated.exe`)
is **64-bit** and cannot load a 32-bit DLL in-process. So this small 32-bit bridge loads
the SDK, opens the probe, and serves it over TCP. Caffeinated EMC then reaches the probe with an
ordinary device profile — the exact same SCPI-over-TCP path the LUMILOOP uses — with no
special app code.

    caffeinated.exe (64-bit)  --tcp://localhost:10001-->  caffeinated-probe.exe (32-bit)  -->  ETSProbe.dll  -->  HI-6005

## Run it (bench PC, probe plugged in)

```
build.cmd                       :: produces caffeinated-probe.exe (x86 — required)
caffeinated-probe COM2 10001             :: open the probe on COM2, serve on tcp://localhost:10001
caffeinated-probe COM2 10001 --dll=<..>  :: if ETSProbe.dll isn't in a standard EMC32 folder
```

Leave it running during your session. It searches the usual EMC32 install paths for
`ETSProbe.dll`; if it can't find it, copy `ETSProbe.dll` next to `caffeinated-probe.exe` or pass
`--dll=`.

## Try it with no hardware (`--sim`)

```
caffeinated-probe --sim 10001            :: serve a steady demo field, no DLL and no COM port
```

`--sim` skips the SDK entirely and answers `READ?` with a steady ~9.8 V/m demo value. Use
it to exercise the Caffeinated EMC side end-to-end — bind a Field Probe profile at `tcp://localhost:10001`,
watch a level read back — before the real probe is on the bench. `*IDN?` reports
`ETS-Lindgren,HI-6005 SIMULATED,…`: the profile still matches the `ets-hi6005` pack, and Caffeinated EMC
refuses to calibrate or run against a simulated probe once the generator is a real one — the
demo field is not a measurement.

## Point Caffeinated EMC at it

Create (or apply the `ets-hi6005` pack to) a **Field Probe** device profile:

- Transport: `tcp://localhost:10001`
- Quirk `fieldReadCommand` = `READ?`

Bind that probe in your hardware setup and calibrate as normal.

## Protocol (for reference)

Line in / line out: `*IDN?`, `SYST:ERR?` (→ `0,"No error"`), `READ?` (→ field in V/m, or `NAN`
when there is no reading: no probe on the port, or the SDK failed — Caffeinated EMC records that as "no
reading", never as 0 V/m; the probe is looked for again each time a client connects), `ZERO`, `QUIT`. Confirmed against ETSProbe.dll v1.3.5.0.

## Safety

A field probe is a passive receiver — this reads only and never enables RF. The SDK calls
are guarded so a surprise can't take the bridge down silently.
