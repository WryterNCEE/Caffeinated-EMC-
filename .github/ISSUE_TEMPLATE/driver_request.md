---
name: Instrument / driver request
about: Ask for support for an instrument Caffeinated EMC doesn't know yet
labels: driver-request
---

**Instrument** (make, model, role — generator / power meter / probe / switch / amp):

**Interface** (GPIB / serial / LAN / USB) **and transport you'd use**
(e.g. `visa://GPIB0::12::INSTR`, `prologix://COM7?addr=12`):

**Is it IEEE-488.2?** (does `*IDN?` answer? does `SYST:ERR?` exist?)

**The commands that matter** — if you have the programming manual, the handful of
commands for set-frequency / set-level / RF on-off / read-power (whichever apply):

**Can you test on real hardware?** Most "drivers" in Caffeinated EMC are just a device profile
with quirk entries — with bench access you may not need code at all; see
`docs/architecture.md` ("How to add an instrument model").
