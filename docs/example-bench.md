# Example bench

This is a bench for radiated immunity that is not real but is realistic. The docs, the sample
data and the tests of Caffeinated EMC use it. Its design is intentionally the same as the benches
that Caffeinated EMC is made for: a GPIB rack with instruments of different ages, which one
controller PC controls. The bench is calibrated per IEC 61000-4-3 and runs in
cal-playback (substitution) mode.

This repository does not contain the inventory of a real lab. If you set up your own bench,
put your real instruments in the Device List editor in the app. They are kept in your
`CaffeinatedData/` directory, which is never part of this repo.

## Instruments

| Role | Example instrument | Transport | Notes |
|------|-------------------|-----------|-------|
| Signal generator | SIM-GEN-1 (9 kHz–3.3 GHz synth) | `virtual://gen` (real: `visa://GPIB0::28::INSTR`) | 80 % AM 1 kHz for 61000-4-3 |
| Power meter | SIM-METER-1 (dual-channel, fwd/refl) | `virtual://meter` | Channel A forward, channel B reflected via dual-directional coupler |
| RF amplifier | SIM-AMP-150 (80 MHz–1 GHz, 150 W) | manual gain (no remote) | The profile contains max drive dBm + compression data |
| RF amplifier | SIM-AMP-30 (1–3 GHz, 30 W) | manual gain | Second band segment |
| E-field probe | SIM-PROBE-1 (isotropic, laser/serial link) | `virtual://probe` | Used for uniformity cal; for playback runs it is not necessary to have it live |
| Antenna | SIM-BILOG-1 (bilog, 80 MHz–1 GHz) + SIM-HORN-1 (1–3 GHz) | — | You change it at the boundary between the band segments |

## Quirks worth modelling (all real-world patterns)

- The generator logs *output unleveled* errors in some load conditions → the watchdog
  polls `SYST:ERR?` during runs.
- The power meter keeps a **stale readable value** after it rejects a malformed query →
  drivers must validate each reply against the error queue before they use it
  (`GuardedQuery` in `Caffeinated.Drivers`). The virtual bench intentionally has this trap.
- The switch/relay unit is older than IEEE-488.2 → it has no `*IDN?`. Identification is by
  position (address + role), and the device profile records it.

## A full 80 MHz–3 GHz run on this bench

There are two band segments, and each is bound to its own hardware setup:

1. **80 MHz–1 GHz** — SIM-GEN-1 → SIM-AMP-150 → SIM-BILOG-1, cal table `CAL-80M-1G`
2. **1–3 GHz** — SIM-GEN-1 → SIM-AMP-30 → SIM-HORN-1, cal table `CAL-1G-3G`

The sequencer pauses at the boundary and tells the operator to change the amp and the antenna.
Then it validates the new path again and continues in the same session. The antenna mast and
the turntable are manual: the position list of the template becomes prompts to the operator.

## Safety envelope the validator enforces

- 61000-4-3 calibrates with CW but tests with 80 % AM → the peak envelope is ≈ **+5.1 dB** above
  the CW carrier. The sweep-plan validator compares the *peak* power with the compression of
  the amp and with the rating of each path element. A 150 W amp that levels correctly during cal
  can clip during the modulated test.
- Cal tables refuse extrapolation: a template that sweeps out of the frequency range of its
  cal table fails validation before the program sets RF to on.
- Cal tables are bound by content hash to the hardware setup that they were captured with. The
  program shows a mismatch before the run.
