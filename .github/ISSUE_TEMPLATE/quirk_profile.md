---
name: Quirk profile submission
about: Share bench-discovered instrument behavior so everyone's driver survives it
labels: quirk
---

**Instrument** (make, model, firmware if known):

**The quirk** — what does it do that a naive driver wouldn't expect?
(Examples from this project's bench: NRVD leaves a stale readable value after
rejecting a query; SML03 accumulates "Output unleveled" errors that must be drained
at connect; TS-RSP predates 488.2 and has no `*IDN?`.)

**How you proved it** (command sequence + what came back):

**Suggested quirk entry** (`Quirks` dictionary key/value, if you have one —
e.g. `"noIdn": "true"`, `"settleMs": "150"`, `"meterCh2Read": "SENS2:DATA?"`):

**Should the virtual bench reproduce it?** (Traps that bit once get reproduced in
`VirtualBench` so CI guards against regressions — say yes if this one bites.)
