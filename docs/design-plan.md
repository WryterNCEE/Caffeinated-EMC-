> **Note (public copy):** references to `rack-inventory.md` point to the originating lab's private bench-inventory document, which is not part of this repository. See `docs/example-bench.md` for a representative bench.

# Caffeinated EMC — Software Design Plan (scaffold + UI)

> **Historical document.** This is the plan from which Caffeinated EMC was built (July 2026). It is kept because the
> comments in the code cite its sections (`§8.1`, `§10.6` …) and because it records the reasons for the
> design. Where this plan and the code disagree, the code, `docs/architecture.md` and the in-app user guide
> are current. `docs/roadmap-1.0.md` tells what 1.0 is. References to `rack-inventory.md` and to a
> "Toolbox" refer to the private documents and tools of the lab of origin. These are not published.

**Status (2026-07-08):** **P0 COMPLETE (v0.1.0, tagged).** **P1 CODE-COMPLETE** — playback + prompts + session recording (crash-safe journal §8.1), watchdog v1 (SYST:ERR? poll + reflected trip), manual EUT-event marking, HTML session summary, GPIB scan wizard (legacy-ID ladder, deep probe, CaffeinatedData cross-reference — **validated on the real bus 2026-07-07**), run-path EMC32 lockout, P1.5 EUT monitor channels (ping/TCP/serial). *The P1 exit proof waits for the bench:* supervised dummy-load playback, dialect verification (SML03 AM:DEPT/AM:INT:FREQ, NRVD ch-B). **Video EUT monitoring (§10.6) DELIVERED EARLY** (it was P3): Caffeinated.Video detection engine (prototype constants per §10.6.6), Rehearse tab (live ROI drawing, demo source), evidence clips, Review playback. Video is an IMonitorChannel like all the other channels. Dependencies: OpenCvSharp (contained in Caffeinated.Video) + System.IO.Ports. All other code is first-party. 67 tests green.
**Companion doc:** [rack-inventory.md](rack-inventory.md) — bench facts, requirements (§7), Toolbox plan (§7b, deferred).
**Design stance:** *EMC32-shaped, so that operators need no new training. Functionally newer in all places where this does not decrease familiarity.*

---

## 1. Design principles

1. **Keep EMC32's vocabulary and mental model.** "Device List", "Hardware Setup", "Test Template", "Transducer correction", Physical/Virtual device states: operators already think in these terms. We keep the *concepts and names*, not the 2005 dialog layouts.
2. **Few driver classes × many device profiles** (rack-inventory §7). All flexibility is data.
3. **Local-first, files-not-database.** Each config and each result is a human-readable file on disk (JSON). You can version it and diff it, and it is ready for the Toolbox outbox. No install, no services, no dongles.
4. **The safety layer is not the sequencer.** Watchdog + interlocks operate independently of test logic, and a test template cannot disable them.
5. **Virtual mode is a first-class feature, not a demo hack.** Every driver has a simulation twin (EMC32 proved the value). The full app must operate with zero hardware for training, template development, and software validation evidence.
6. **Everything observed gets recorded.** Error-queue events, leveling excursions, operator actions: each one goes into the session log with a timestamp. (The best example is the recurrent SML03 "Output unleveled" discovery: EMC32 hides these events, and we show them.)

## 2. Technology decision (one gate to close)

| Option | Pros | Cons |
|--------|------|------|
| **A. WinForms on .NET Framework 4.x** | Compiles with in-box csc (proven by rackmap); runs on anything ≥ Win7; xcopy deploy | Dated visuals; hand-rolled docking/graphing |
| **B. WPF on .NET Framework 4.8** (recommended default) | Modern-enough UI, styling/theming, good graphing options; still xcopy to lab PC; 4.8 preinstalled on Win10+ | Needs dev-machine build (dotnet/msbuild — present); 4.8 absent on Win8 |
| **C. .NET 8 self-contained WPF** | Newest stack, long runway, single-folder deploy | Requires Win10 1607+ on controller PC; ~100 MB deploy |

**DECIDED (2026-07-06): Option C — .NET 8 (LTS), WPF, self-contained single-folder deploy.**
- The controller PC is confirmed as **Windows 10**. (The NT-version telemetry of rackmap contradicted the initial "Windows 7" belief, and the belief was then corrected.) .NET 8 needs Win10 1607+. Any Win10 that got an update since 2016 qualifies. Confirm the build with `winver` at P0 deploy. WPF-on-.NET-FW-4.x is the documented fallback if the build is too old.
- Self-contained deploy = no runtime install on the lab PC and xcopy from a USB stick. The diagnostics proved the same pattern.
- Modern C#/tooling on the dev side, and a long support period (LTS to Nov 2026+ with a clear upgrade path to .NET 10 LTS).

## 3. Solution scaffold

```
caffeinated-emc/
├── src/
│   ├── Caffeinated.Core/            # domain model - zero dependencies
│   │   ├── Devices/         #   DeviceProfile, DeviceClass enum, Physical/Virtual state
│   │   ├── Setup/           #   HardwareSetup (signal path graph), SetupValidator
│   │   ├── Tables/          #   CorrectionTable, FrequencyList, CalTable (uniformity), LimitProfile
│   │   ├── Tests/           #   TestTemplate, TestSession, FrequencyPointResult, OperatorEvent
│   │   └── Safety/          #   SafetyLimits (per amp profile), InterlockState
│   ├── Caffeinated.Drivers/         # instrument I/O
│   │   ├── Transports/      #   IInstrumentTransport: VISA (dynamic DLL), Prologix/AR488 serial, Virtual (§11.5)
│   │   ├── Visa/            #   interop (from rackmap), VisaSession w/ error-queue validation
│   │   ├── IGenerator.cs    #   + SmlGenerator (SML03 - SCPI, proven queries)
│   │   ├── IPowerMeter.cs   #   + NrvdPowerMeter (MEAS1? proven; ch B TBD; err-queue guard REQUIRED)
│   │   ├── IFieldProbe.cs   #   + Hi6005Probe (serial, TBD) + LsProbeTcp (later)
│   │   ├── ISwitchUnit.cs   #   + TsRspSwitch (phase 3)
│   │   ├── IAmpControl.cs   #   + ArAmpRemote (phase 3)
│   │   └── Virtual/         #   simulation twin per interface (noise, ramp physics, fault injection)
│   ├── Caffeinated.Engine/          # orchestration
│   │   ├── Sequencer/       #   test state machine: step → set → dwell → record → prompt
│   │   ├── Playback/        #   cal-table playback runner (P1 core)
│   │   ├── Calibration/     #   uniformity-cal runner (P2, needs probe)
│   │   ├── Leveling/        #   closed-loop (P3)
│   │   └── Watchdog/        #   independent thread: SYST:ERR? poll, refl-power trip,
│   │                        #   amp-profile ceiling, GPIB health; trips → RF off + event
│   ├── Caffeinated.Data/            # persistence
│   │   ├── Store/           #   JSON file layout, atomic writes, session logs
│   │   ├── Emc32Import/     #   Device List / hardware setups / transducer & cal table converters
│   │   └── Outbox/          #   Toolbox-ready result envelopes (deferred integration)
│   └── Caffeinated.App/             # UI shell (stack per §2)
├── tools/                   # existing: hardware-mapper/, chaincheck/ (stay standalone)
└── docs/                    # this plan, validation package (grows in P4)
```

**Data directory** (adjacent to the exe, an EMC32-style tree so that operators recognize it):

```
CaffeinatedData/
├── Devices/           *.device.json          (profiles incl. GPIB addr, safety ceilings)
├── HardwareSetups/    *.setup.json           (signal path: source→switch→amp→antenna+probe)
├── Tables/            *.freq.json, *.corr.json, *.cal.json
├── Templates/         *.template.json        (test definitions)
└── Results/           <session-id>/          (session.json, points.csv, events.log, report-envelope.json)
```

## 4. Domain model (the spine)

- **DeviceProfile** — class (Generator/PowerMeter/FieldProbe/SwitchUnit/Amplifier/Monitor), model, serial, interface (VISA resource / COM settings), state (Physical/Virtual), class-specific params, **SafetyLimits** (max drive dBm, max reflected W, freq band) for amp profiles.
- **HardwareSetup** — a named signal path that refers to profiles by id + switch route + which meter channel is forward/reflected + antenna/transducer tables. It is validated before each run (band coverage, limits present, cal table freshness).
- **CalTable** — uniformity calibration result: per frequency → forward power for target field, with metadata (date, probe used, operator, setup id). *The* input to playback mode.
- **TestTemplate** — frequency list ref, level/field target, dwell, modulation, positions list (polarization × height × EUT face → operator prompts), EUT monitoring hooks (later).
- **TestSession** — immutable event-sourced record: every instrument command/response option-ally logged, every operator ack, every watchdog event; results per frequency point per position. Serial manifest of every Physical device (Toolbox cal-gate ready).

## 5. UI plan (EMC32-familiar shell, modern behavior)

### 5.1 Main window layout

```
┌────────────────────────────────────────────────────────────────────────┐
│ File  Edit  View  Test  Devices  Tools  Help                           │
├──────────────┬─────────────────────────────────────────────────────────┤
│ EXPLORER     │  [Tab: Test Run]  [Tab: Hardware Setup]  [Tab: Table]   │
│ ├ Hardware   │ ┌──────────────────────────────────────────────────────┐│
│ │  Setups    │ │              GRAPH (level / power vs freq)           ││
│ ├ Device     │ │   zoom/pan, cursor readout, cal-table overlay        ││
│ │  List      │ └──────────────────────────────────────────────────────┘│
│ ├ Tables     │ ┌───────────────┬──────────────────────────────────────┐│
│ │ ├ Freq     │ │ POINT TABLE   │  LIVE PANEL (virtual instruments)    ││
│ │ ├ Corr     │ │ f, target,    │  Gen: 80.000 MHz  -6.0 dBm  RF ●OFF  ││
│ │ └ Cal      │ │ fwd, refl,    │  Fwd: 12.3 W   Refl: 0.4 W           ││
│ ├ Templates  │ │ status        │  Probe: 10.2 V/m   Watchdog: ✓ clean ││
│ └ Results    │ └───────────────┴──────────────────────────────────────┘│
│              │ ┌──────────────────────────────────────────────────────┐│
│              │ │ OPERATOR PROMPT: "Set antenna VERTICAL, h=1.5m,      ││
│              │ │  EUT face 2 → [Continue] [Abort]"     ▶ ❚❚ ■         ││
├──────────────┴─┴──────────────────────────────────────────────────────┤│
│ STATUS: GPIB ✓ │ Setup: RS-80M-1G-150W │ ERRORS: SML03 unleveled (1) ⚠ │
└────────────────────────────────────────────────────────────────────────┘
```

- **Explorer tree** = EMC32 Explorer, same categories. A double-click opens the item in a tab, not in a sequence of modal dialogs (the first "functionally newer" gain).
- **Device List view** has exactly the columns of EMC32 (Name/Device/Type/Interface/Addr/State) + new: a live-check button (it does a rackmap-style IDN ping) and a cal-due badge (Toolbox later; manual field now).
- **Hardware Setup editor**: block-diagram view (source→switch→amp→antenna) like the signal path pictures of EMC32, but validated live with red/green edges.
- **Test Run tab**: graph + point table + live panel + prompt bar as in the sketch. Pause/resume in the middle of a run, with the state kept. (EMC32 cannot resume cleanly. Our sessions are resumable by design, event-sourced.)
- **Watchdog feed** in the status bar: every SYST:ERR? hit and every limit excursion. Click to expand the timeline. *EMC32 does not have this at all.*

### 5.2 The "functionally newer" list (explicit deltas vs EMC32)

| EMC32 pain | Caffeinated EMC answer |
|------------|--------------|
| Modal dialog maze | Tabbed documents, dockable panels |
| Errors swallowed silently (proven: unleveled events) | Watchdog feed + session event log, exportable |
| No resume after crash/abort | Event-sourced sessions, resume from last completed point |
| Cal tables opaque | Cal-table viewer w/ diff against previous cal (drift visible), freshness warnings |
| Test data locked in proprietary format | JSON/CSV native, one-click export, Toolbox envelope ready |
| Virtual mode buried per-device | Global "Simulation" banner mode + per-device toggle, fault injection for training |
| Dongle licensing | None |
| Manual positions tracked on paper | Prompt sequence with per-position result tagging built into template |
| No audit trail | Every session: who, what config (content-hashed), which serials, full event log (17025 evidence) |

### 5.3 What we deliberately do NOT copy from EMC32

- EMI/receiver side (out of scope), report layout engine (Toolbox owns rendering, later), device drivers for hardware that the lab does not own, scan-table complexity that immunity does not need.

## 6. Build phases

| Phase | Deliverable | Hardware needed | Exit proof |
|-------|------------|-----------------|-----------|
| **P0** | Scaffold + domain model + JSON store + **EMC32 import** + virtual drivers + UI shell (explorer, device list, setup editor) | None | Full offline demo: import real EMC32 config, edit a setup, run a *simulated* playback |
| **P1** | Playback engine + operator prompts + session recording + **watchdog v1** (SYST:ERR? + NRVD fwd monitor) + SML03/NRVD-A drivers (proven syntax) + **manual EUT-event marking** + HTML session summary. *P1.5: ping/TCP monitor channel* | Bench, supervised, RF into dummy load first | A real 80 MHz–1 GHz playback run recorded end-to-end |
| **P2** | Uniformity-cal engine + HI-6005 driver + NRVD channel B | Probe plugged in; chaincheck v3 answers first | A recorded uniformity cal that agrees with EMC32's numbers within uncertainty |
| **P3** | Live leveling mode + TS-RSP/amp remote drivers + LSProbe TCP driver (when back) + **EUT monitoring channels (SCPI/serial/webcam) + threshold search** (§10) | Bench | Closed-loop hold at target V/m; a recorded threshold-search run |
| **P4** | Validation package (17025) + Toolbox outbox + polish | — | A doc set that an assessor can read |

P0 does not depend on the bench. It can start immediately. Its EMC32-import milestone is also the exercise that gives the config ground truth (the result of §4 open q #1).

Transient immunity (surge/EFT/dips through the lab's EMC Partner IMU3000) is an independent **T-track** (refer to §15). It interleaves with the P-track and does not touch radiated code.

## 7. Decisions log (was: open decisions)

1. ~~Stack gate~~ — **DECIDED: .NET 8 WPF** (§2; controller PC = Windows 10).
2. ~~Graphing~~ — **DECIDED (P0 m6): hand-rolled** (`SweepChartControl`, WPF OnRender). This reverses the "favor OxyPlot" preference, for a concrete gain: v0.1.0 ships with **zero third-party packages**. That is materially better for the offline bench, 17025 inspectability, and the license inventory. Examine this decision again only if P1+ needs more zoom/pan/cursor than hand-rolled code can reasonably give.
3. ~~App name~~ — **DECIDED: "Caffeinated EMC" is the official name.**
4. ~~EMC32 template import~~ — **DECIDED: best-effort import.** Parse the fields that map cleanly (freq range, level, dwell, modulation, positions). Write an import log that lists every unmapped field. Imported templates get the flag **"review required"** and cannot run an accredited session until a person clears the flag. If a template cannot be parsed, the fallback is to build it again manually. The user accepts this.
5. ~~Results CSV column contract~~ — **FROZEN (P0, v1):** `frequency_hz, position, segment, set_level_dbm, expected_forward_w, measured_forward_w, reflected_w, verdict` (invariant culture, RFC-4180 quoting; `SessionExport.PointsCsvHeader` is the single source of truth and a unit test pins it). Additive changes only: never rename, reorder, or repurpose a column. The Toolbox envelope builds on this.

## 8. Edge cases, flexibility, and robustness decisions

Grouped by theme. Items with a ★ are new in this pass. The other items make formal what earlier sections implied.

### 8.1 Run integrity
- **Crash-safe sessions:** per-point write-ahead journal with atomic file writes. A power cut in the middle of a sweep loses at most the point in progress. Before it continues, resume verifies the real instrument state against the expected state again. Never trust that the bench is in the state in which we left it. ★ (resume was planned; the state verification is the addition)
- **Band-segment hardware swaps ★ — the most important item for this bench:** a full 80 MHz–3 GHz run crosses amp/antenna boundaries (150 W amp to 1 GHz, 30 W above). Templates define *band segments*, and each segment is bound to a hardware setup. At a boundary the sequencer pauses, gives a prompt for the swap, and validates the new path again (IDN ping + setup check + limits reload). Then it continues in the same session. Without this, "one test" is artificially three.
- **Config snapshots:** at every run start, the active config (profiles + setup + tables + template, content-hashed) is zipped into the session folder. This gives an audit trail + exact reproducibility. ★

### 8.2 Bus & instrument robustness
- **Single bus-owner thread:** all GPIB/serial I/O goes through one dedicated thread with a command queue. The UI and the watchdog marshal their requests. No concurrent VISA calls, ever: this rule prevents the full class of corruption by interleaved commands. ★
- **Bus recovery ladder:** command timeout → device clear (`viClear`) → retry one time → operator-visible bus fault. An instrument that does not respond must degrade to a clear error, not to a frozen app. ★ **SHIPPED 2026-09-15** (`ScpiInstrument`), with one intended amendment to the order as first written (retry → clear): **clear comes before the retry**. A retry first can read the late reply to the attempt that timed out. After that, every answer is one behind (the error-queue guard would read a measurement as an error, or a value as the answer to a different question). The clear of TCP is a reconnect (Winsock leaves a socket undefined after a receive timeout). Only bus-class failures go up the ladder. A rejection by the instrument itself is a dialect error. The run outcome `bus-fault` keeps the recorded points and fabricates nothing for the point in progress. It escalates to "switch RF off at the front panel" if the generator cannot confirm RF OFF. Same batch: playback moved off the UI thread (before, it did every GPIB read on that thread, and it was possible for a slow meter to freeze RF KILL), run/cal/scan mutual exclusion, and a close during a run stops the run first. Quirk `timeoutMs` sets the per-instrument timeout.
- **EMC32 coexistence lockout ★:** refuse to start a hardware session while an `EMC32` process is running (and document the reverse rule for operators). Two GPIB controllers that compete for the bus is the known catastrophic failure of this shared-PC arrangement.
- **Instrument quirk profiles ★:** per-model flags and timings as *data* on the device profile: "drain error queue on connect" (SML03), "stale readable buffer after rejected query — always validate via error queue" (NRVD, proven on the bench), post-frequency-change settle ms before meter reads, etc. Quirks are in config, not spread through driver code.

### 8.3 Measurement correctness
- **Units are metadata, never assumptions ★:** the bench showed that the NRVD returns different magnitudes for different sensors/functions (V vs W). Every reading carries an explicit unit + source. The engine converts at one point only. A bare float with an assumed unit is a forbidden type in Caffeinated.Core.
- **Interpolation discipline ★:** correction/cal tables interpolate log-frequency / linear-dB (industry standard). **Extrapolation is refused with a clear error**, never silently. Range mismatches between the freq list and the tables fail validation before the run starts.
- **Cal-table validity guards:** playback refuses (or gives a warning and permits an override with a logged, attributed justification) when the setup hash of the cal table ≠ active setup, the cal age is more than the policy permits, or requested points are outside the cal coverage.
- **Pre-computed sweep plan ★:** the full sweep (every setpoint, dwell, prompt, segment change) is resolved and validated *before* RF comes on. The run loop only executes it. This puts every failure mode into a plan that can be examined before the run. It is also exactly what a validation assessor wants to see.
- **Settle-then-measure ★:** measurement timing (settle after a frequency/level change, meter averaging window) comes from quirk profiles. Thus timing correctness is config that can be reviewed, not hidden constants.

### 8.4 Safety & watchdog
- **Trip ladder ★:** watchdog escalation is explicit (warn → clamp level → RF off → session halt), with the trip reason on screen and in the event log. There is no automatic resume after a trip. A person acknowledges with a logged reason.
- **Reflected-power threshold from the amp profile** (per-profile VSWR/reverse limits). Thus the selection of the incorrect amp profile still cannot authorize levels that cause damage: the ceiling stays with the profile.

### 8.5 Operational
- **CaffeinatedData backup hook ★:** on every app start, a rolling zip snapshot of CaffeinatedData goes to a configurable second location (USB/network share). This is cheap protection on a machine whose disk image is already on the risk register.
- **Probe abstraction covers polled + streaming:** HI-6005 (polled serial) and LSProbe (streaming TCP) are behind one IFieldProbe contract. Thus the return of the LUMILOOP is a config change, not a code change.
- **Timestamps:** sessions record wall-clock + monotonic time. The session header notes the PC clock sanity (drift vs. last session). ★

**Intentionally not done:** performance optimization of data handling (a sweep is hundreds of points, and that is trivial), multi-bench orchestration, network/remote control of the app, localization. Each one is out until a real need occurs.

## 9. Known gaps vs. EMC32 / commercial suites (honest list, 2026-07-06)

### 9.1 Real gaps that matter for this lab — with a plan

| Gap | Why it matters | Plan |
|-----|----------------|------|
| **EUT monitoring & susceptibility evaluation** | **Net-new capability: the EMC32 version of the lab is older than EUT monitoring** (its "Generic Monitoring" device entry is Virtual/never-real). Today only the eyes of the operator detect susceptibility, with no time and no log. This is one of the strongest gains that Caffeinated EMC gives | Full subsystem design in **§10**; phased P1 → P3+ |
| **Chamber/door interlock input** | EMC32 setups include an Interlock device. RF on with the door open is a human-safety issue. The EMC32 Device List here has an "Interlock" entry (Interface: None — possibly hard-wired into the amp inhibit chain) | **Investigate the physical interlock wiring** (ask operators / trace it). If it is hardware-only in the amp chain, document that in the setup model. If software can read it, the watchdog gets an interlock input in P1. In the two cases the answer is recorded, not assumed |
| **Interim report output** | Toolbox rendering is deferred. But P1 accredited-adjacent runs still need an output that can be archived/printed | **P1:** session-summary export (self-contained HTML: config hash, serial manifest, point table, events, operator IDs). Not pretty, but complete. Toolbox replaces it later |
| **Power-meter zeroing workflow** | NRVD sensors must be zeroed (RF off) before cal-grade readings. EMC32 includes this in its workflows | **P2:** guided zero step at cal start (it is a write command: it belongs to the cal workflow and stays out of the read-only diagnostics) |
| **Signal-path / cable-loss calibration** | EMC32 has guided routines that measure path loss (gen + meter) and build correction tables. Without them, a person types the tables in manually | **P2/P3:** guided two-point path-loss wizard. Until then: manual table entry (acceptable, because tables change rarely) |
| **Amplifier compression detection during cal** | The EMC32 cal can flag gain compression (amp saturation). This is a quality guard against cal points in a nonlinear region | **P2:** during uniformity cal, record the linearity of generator setting vs. forward power per point. Give a warning at >1 dB deviation. Cheap and valuable |
| **Level-vs-frequency target profiles** | Standards/customers sometimes need non-flat immunity levels | Already structurally present (LimitProfile in Tables). **Confirmed in scope for P1 templates**, not only flat targets |
| **Tri-Plate / stripline workflow** | The EMC32 config has a Tri-Plate antenna entry: the lab does (or did) stripline immunity. Its calibration is different from the chamber uniformity cal | **Ask the operators if stripline is active work.** The setup/cal-table model covers it structurally. It is possible that the cal *procedure* needs its own wizard variant (P3 decision) |

### 9.2 Gaps we accept deliberately (with the reasoning)

- **Emissions (EMI) measurement** — this is the area of EMC32-EB: receivers, scan tables, detectors, CISPR bandwidths. Caffeinated EMC is EMS-only by charter. EMC32 (or a future tool) keeps emissions. Examine this again only if the emissions side of the lab loses its tools.
- **Multi-probe uniformity grids** — EMC32+LUMILOOP can read 8 probes at the same time to make uniformity cals faster. A single probe in sequence is slower but correct. Examine this again if and when the lab has multiple probes again.
- **Other chamber types** (GTEM workflows, reverberation mode-stirring) — no such chamber on site.
- **Exotic modulations** (radar pulse trains, automotive-specific waveforms) — the template model reserves a modulation field for more than AM. Drivers add variants when a standard really makes one necessary.
- **Instrument autodiscovery / LAN provisioning, touch UI, cloud features** (features of the ELEKTRA era) — zero value on a fixed GPIB bench.
- **Test wizards** — intentional: templates + review replace wizard flows. There are fewer hidden defaults and more config that can be reviewed.

### 9.3 The gap that can't be listed in a table

EMC32 contains ~20 years of unwritten edge-case handling. No plan closes that gap on paper. Option 2 closes it in practice: **EMC32 stays installed and authoritative per test type until Caffeinated EMC wins against it in side-by-side comparison runs** (same setup, same EUT-substitute, results within measurement uncertainty). Migration occurs per test type after such a comparison, never by decree. Comparison runs also become validation-package evidence (P4).

## 10. EUT monitoring subsystem (in scope, phased — net-new for this lab)

The EMC32 of the lab is older than EUT monitoring. Thus today only the operator knows if the EUT reacted, and nothing records it. This subsystem changes susceptibility detection into recorded data that can be evaluated. Design goal: **every susceptibility observation — human or automated — is a timestamped event bound to the exact frequency, level, modulation, and position that caused it.**

### 10.1 Concepts

- **MonitorChannel** — a named source of observations, configured per test template (it refers to devices from the Device List where applicable). Each channel declares: source type, poll behavior, evaluation criteria, failure policy, and its **bus cost** (refer to 10.4).
- **Baseline capture** — before RF on, every channel records its quiescent value/state. Delta-based criteria evaluate against this baseline, and the baseline snapshot itself is session evidence.
- **Evaluation per dwell** — at each frequency point: settle → dwell starts → channels sample during the dwell → evaluation at dwell end → point verdict: **PASS / DEGRADED / FAIL** (+ which channel, which criterion).
- **Performance-criteria mapping** — through template config, each channel failure maps to a performance criterion class of a standard (A/B/C style). Thus the session report uses the terms that assessors and customers expect.

### 10.2 Channel types (cheapest first)

| Type | What it does | Hardware needed | Phase |
|------|--------------|-----------------|-------|
| **Manual observation** | The operator marks an event with a hotkey (severity + quick note). The event gets the live f/level/position | None | **P1** (already planned) |
| **Video ROI channels ★ PRIMARY** (decision 2026-07-06: the lab's focus) | A camera watches the EUT. Regions of interest that the operator draws become individual monitor channels: LED state/blink rate, motion/activity, display change. Full design: **§10.6** | Camera with sightline to EUT (see §10.6.4) | **Prototype alongside P0/P1 (offline-developable), production at P2/P3** |
| **Network ping/TCP probe** | Per-dwell reachability check against a networked EUT | None (EUT with comms — *sometimes* the case here) | P1.5 — nearly free; secondary to video |
| **Serial ASCII watch** | Reads a COM port on which the EUT (or its jig) sends data; value parse or heartbeat timeout | Spare COM/USB-serial | P3+ |
| **Generic SCPI instrument poll** | Any VISA instrument as a sensor (DMM on an output rail, counter on a clock); configured query + parse rule | A spare GPIB/USB instrument | P3+ |
| **DAQ digital/analog lines** | Contact closures, analog levels from a product-specific rig | Small USB DAQ (~$150–300) | Only if a real need names it |

### 10.3 Failure policies (template-configurable per channel)

1. **Log & continue** — survey mode: the sweep completes with a susceptibility map.
2. **Debounce** — a failure counts only if it continues for N consecutive dwells (transient rejection).
3. **Pause & prompt** — the sequencer holds (RF state per policy). The operator investigates and acknowledges with a note.
4. **Threshold search** — on FAIL: step the level down (configurable step, e.g. 1 dB), dwell again, and repeat until PASS. Record the threshold. Then restore the target level and continue (or skip forward, per template). This is the best-known feature of EMC32-EMS, and the lab never had it. Now it is planned natively.

### 10.4 Architecture rules

- Monitor polls use the **single bus-owner queue** in this priority: safety watchdog > test control > monitoring. Each channel declares its per-dwell bus cost. The template validator enforces that *total monitoring round-trips fit inside the dwell window*. Thus monitoring can never silently make dwell times longer (the standards make dwell times mandatory).
- Async channels (ping, serial stream, webcam) operate off-bus on their own threads and publish into the same event stream.
- Monitoring data is in the session event log (already event-sourced). There is no new storage concept.
- The Live Panel (§5.1) gets a monitor strip: one status lamp per channel, click for the last reading/trend.

### 10.5 Open questions for the lab

1. ~~Are typical EUTs network-capable?~~ **Answered 2026-07-06: sometimes, not usually.** The ping channel stays (cheap), but is secondary.
2. ~~Which channel types earn priority?~~ **Answered 2026-07-06: video processing is the lab's chosen focus** — motion changes, activity/status lights, display behavior. Refer to §10.6.
3. ~~Does the chamber already have a camera?~~ **Answered 2026-07-06: yes — a shielded webcam is already connected to the bench PC.** The hardware question is closed (§10.6.4).
4. Is there a spare GPIB/USB instrument (DMM, counter) that is worth a connection later as a P3+ channel? (Lower priority than video.)

### 10.6 Video monitoring design (the primary channel — lab decision 2026-07-06)

**Concept: an ROI is a channel.** During test setup the operator sees the live camera view and draws named rectangles over the important items: the power LED, the status display, the fan, the mechanism that moves. Each region of interest becomes a MonitorChannel with its own type, criteria, and failure policy. It connects to everything that §10.1–10.4 already define (baseline, per-dwell verdicts, debounce, threshold search, event log).

**ROI channel types (classical CV, deliberately not ML):**

| ROI type | Algorithm | Catches |
|----------|-----------|---------|
| **Lamp/LED state** | Mean brightness + hue in ROI vs. thresholds | Error LED comes on; power LED goes off; color change |
| **Blink monitor** | Brightness time-series over frames → period detection | "Heartbeat LED stopped blinking" / blink-rate change |
| **Motion/activity** | Frame-difference energy vs. running-average background | Fan/mechanism stops; unexpected movement; display freeze (absence of expected change) |
| **Display watch** | Histogram delta / SSIM against baseline image of ROI | Display goes blank, shows corrupted content, or changes state |

All four are deterministic and threshold-based, and each one can be explained in one sentence. That is exactly what a 17025 software-validation reviewer wants to see. ML/OCR variants (to read text from a display) stay on the list of possible future work. They add validation burden faster than they add value.

**Rehearsal mode (the answer to the tuning problem):** before RF on, with the EUT in normal operation, Caffeinated EMC records the statistics of each ROI for ~30 s and proposes thresholds (baseline mean ± N·σ). The operator confirms them or adjusts them slightly. The thresholds are stored in the template with the ROI geometry. Thus a repeated test uses the full monitoring setup again without change.

**Evidence capture:** a rolling frame buffer (configurable, e.g. 10 s) operates continuously. On each FAIL or operator mark, the buffer ± the seconds that follow is saved as a clip attached to the event, together with the still. Susceptibility reports get real footage of the failure at the frequency/level that caused it.

**Camera health guard (the protection against false positives):** the camera itself is in or near the field and *will* glitch at some field strengths. A global camera-health channel monitors for the signatures of frame freeze, dropout, and corruption (duplicate-frame detection, sync loss). If camera health fails during a dwell, the affected ROI verdicts become **INCONCLUSIVE** and not FAIL. A fault of the monitoring system must never look like EUT susceptibility. Inconclusive points are listed for re-test.

**Implementation notes:** OpenCvSharp (Apache-2.0, vendorable offline) on .NET 8 for capture + CV. The camera thread(s) are fully off the instrument bus per §10.4. VGA–1080p at 10–30 fps is sufficient and computationally trivial for these algorithms. UI: live view with ROI overlay editor in the Test Run tab, per-ROI status lamps in the monitor strip.

**§10.6.4 Camera hardware: RESOLVED (2026-07-06)** — a **shielded webcam is already connected to the bench PC**. Caffeinated EMC only needs the option to select it as a video source (standard capture-device enumeration, no special case). One practical note stays: the chamber lighting must be steady for CV stability (flicker looks like motion, and field-susceptible lighting looks like EUT failure). Observe this during the first trial.

**§10.6.5 Prior art: the Toolbox prototype (and why native fixes it).** The user made a prototype of video EUT-monitoring in Toolbox (browser/SvelteKit) and found performance/latency/other issues. Those failure modes are intrinsic to the web stack, not to the concept:

| Browser-prototype pain | Cause in the web stack | Why Caffeinated EMC (native .NET + OpenCV) doesn't inherit it |
|------------------------|------------------------|------------------------------------------------------|
| Frame-processing lag | JS main-thread contention; canvas `getImageData` readback is slow and GC-heavy | Frames arrive in native memory through Media Foundation. Frame-diff/brightness on a VGA ROI is sub-millisecond native code on a dedicated thread |
| Latency / missed events | A streaming hop (getUserMedia→canvas→server or websocket) adds buffering; timestamps are assigned late | In-process capture: the analysis occurs on the frame when it arrives, with a timestamp at capture; no encode/decode, no network |
| Random stalls | The browser throttles background tabs/timers; GC pauses | The system does not throttle a desktop app. .NET GC pauses do not affect the native capture/CV path |
| Fragile long runs | Tab lifetime, connection drops, memory creep across hours | One process, real threads, rolling buffers with fixed memory — designed for multi-hour sweeps |

If the prototype code/notes still exist, we recommend that you read them quickly for *product* lessons (ROI-drawing UX, threshold defaults that felt correct). The lessons about the infrastructure transfer as "don't do it in a browser," and the architecture already obeys that.

**Why this can start early:** the development of video monitoring needs no bench, no RF, and no chamber. A desk webcam pointed at a blinking-LED jig (or a phone screen that simulates one) exercises the full pipeline: ROI editor, baselines, rehearsal mode, verdicts, clip capture. A prototype can be made in parallel with P0 and can be demo-ready before the playback engine first keys RF.

### 10.6.6 Prototype code review (2026-07-06) — harvested design & tuning

Reviewed: `eut-webcam-monitor.html/.js` + the Toolbox `server.js` webcam-monitor APIs. The prototype implements all four planned ROI types **plus a false-positive defense stack and auto-learning machinery that are the result of significant empirical tuning**. Caffeinated EMC adopts these as config defaults, not guesses.

**Validated detection algorithms (port to native with these starting constants):**

| Channel | Key mechanics proven in prototype | Load-bearing constants |
|---------|-----------------------------------|------------------------|
| Motion | EMA-smoothed diff ratio; adaptive threshold = max(base, noiseFloor×1.9); noise floor = p90 of luma deltas (sampled only in quiet frames, 0.85/0.15 blend); minimum-area gate; dwell-above-threshold before trigger; two-step pending-confirm | EMA τ=800 ms; noise attack τ=150 ms / decay τ=3000 ms; dwell 1500 ms; min-area 0.13–0.3 % by sensitivity |
| **Motion pattern** (the "fan stopped" detector) | Learns baseline blink/oscillation **Hz + amplitude** over a 15 s window; then classifies normal / drift / stopped / **pattern_broken** via weighted deviation (0.55·freqDev + 0.45·ampDev); halt latching; resume qualification before recovery | learn 15 s; drift at deviation >0.55; halt latch 900 ms; recovery needs ≥2 transitions at ≥42 % of baseline |
| Screen on/off | Ambient-brightness compensation; **auto-learned hysteresis thresholds** from 12 s sample window (p20/p80 percentiles, ON/OFF split at ~62 %/37 % of range); saturation guard (skip learning >78 % saturated); **reflection rejection** (ON requires structural content evidence or a real brightness jump); post-transition hold | learn 12 s (+6 s ×2 extensions if range <13); ON dwell 300–650 ms, OFF dwell 450–1000 ms by sensitivity; hold 2 s |
| Screen content | Illumination-normalized diff (mean-ratio scaling!) + variance-normalized 4×4 block diff; content noise floor EMA; slow baseline adaptation only when quiet | threshold = max(base, noise×2.3); baseline τ=22 s; freeze 2 s after trigger |
| Blink | Clustered bright/motion "spots" sampled for luma (pinned 4 s); 6 s window; hysteresis phase detection with 15 % dead-band; cycle counting | min amplitude 10–22 by sensitivity; min cycles 2–4; post-trigger suppress 2 s |
| General change | **5-frame averaged baseline ring** (noise-robust); illumination-normalized + block diff blend; baseline freeze 5 s post-trigger; adapt only when diff <30 % of threshold (τ=20 s) | confirm: 400 ms persistence at ≥70 % threshold |

**The false-positive defense stack (the real IP of the prototype — adopt all of it):**
1. **Exposure-spike suppression** — full-frame diff >1.5 % ⇒ suppress all ROI triggers in that cycle (camera auto-exposure/auto-gain events look like a change of everything at the same time). This is the concrete form of the camera-health guard of §10.6.
2. Warm-up (3 s) + per-ROI calibration phase + cooldown state machine (idle/calibrating/cooldown).
3. Two-step pending-confirm on every channel (no single-frame triggers).
4. Per-ROI+type alert cooldown (default 10 s).
5. **Event merging** — similar events within 30 s merge into a `repeatCount` and do not make new rows (the log stays readable during sustained susceptibility).
6. **Cross-channel confidence grading** — ≥2 distinct detection types within 2 s ⇒ high confidence; weak single-channel trigger ⇒ low.

**Adopted into Caffeinated EMC design (new decisions):**
- **Rehearsal mode ⊃ prototype learning windows + "Learn normal motion" + SNR gate.** After calibration, compute SNR = signal range / noise p90 and give the ROI a badge: good (>5) / marginal (2–5) / poor (<2). Poor-SNR ROIs give a warning before the run. Thus the operator learns that the ROI is unusable *before* RF, not after.
- **Calibration seeds persist with the profile** (noise floors, learned screen thresholds, content noise) with a freshness window (prototype: 24 h). A fresh profile skips warm-up fully. This maps directly onto Caffeinated EMC templates.
- **Per-orientation monitoring profiles** — the prototype binds profiles to MTO + orientation (Front/Back/Left…) with quick-switch tabs. Caffeinated EMC goes one step further: **the template's position prompts (§8.1 band segments / §4 positions) automatically activate the applicable ROI profile**. The operator turns the EUT, and the monitoring geometry follows.
- **Event schema:** detection metrics are a first-class typed field, plus `sessionOffsetMs` and `repeatCount`. (The prototype had to put metrics JSON into the description column. This is a schema lesson.)
- **Serial channel validated** — the serial watcher of the prototype (port + baud + regex patterns per line, unified into the same event stream) worked. The native port is trivial. This increases confidence in the §10.2 serial channel.
- **UI patterns that are worth a transfer:** per-ROI sparklines with threshold line, pattern-health bar, status chips + step-flow hint, keyboard shortcuts (monitor/record/draw/note), event filters + CSV export, click-event-to-seek playback with synced serial log.
- **VLM verification (noted, deferred):** the prototype adds an optional local vision-language model (Ollama/moondream) as an *advisory verifier*. It can dim "likely noise" events but never blocks/creates verdicts, and it has rate limiting and offline auto-pause. The architecture is good: ML advises, classical CV decides. This keeps the validation case clean. It is on hold as an optional post-P4 layer, off by default for accredited runs.

**Performance post-mortem confirmed:** the prototype does full-canvas `getImageData` + multiple per-pixel JS passes per ROI at up to 30 Hz on the UI thread, and at the same time it composites a recording canvas. This is exactly the §10.6.5 failure mode. Every algorithm above ports to native OpenCV at a fraction of the cost. The *logic* was never the problem.

### 10.6.7 Monitor UX direction (2026-07-06, revised same day) — "EMC32 basics, modern hands" — **APPROVED**

> User sign-off on v2: *"feels the same but cleaner"* — exactly the target (EMC32-familiar structure, modern execution). This is now the visual language for **all** Caffeinated EMC screens, not only the monitor: the §5.1 main-window sketch inherits this chrome (menu bar, toolbar, Explorer tree, captioned panes, table-first data, light-first tokens, instrument-blue accent).

Interactive design concept **v2**: **https://claude.ai/code/artifact/1ae3bd71-01fb-4803-944c-3d96ded57329** (simulated live sweep + scripted anomaly ~22 s in; watch the Status LED ROI).

**Revision decision:** v1 explored a dark mission-control look. User feedback moved the design back toward EMC32 familiarity. v2 keeps the structural chrome of EMC32 — menu bar, toolbar, **Caffeinated EMC Explorer tree always visible**, captioned panes, an **event log as a real table**, sunken-segment status bar, committed light theme — executed with modern discipline (consistent spacing, tabular-mono numerals, restrained instrument-blue accent, semantic color only for state). The dark video stage is inside the light chrome like an instrument window. The mode flow became classic tabs (Setup ✓ / Rehearse ✓ / Monitor / Review) and not a stepper.

Carried over from v1 unchanged: sweep telemetry embedded in the monitor screen (frequency readout, dwell progress, fwd/refl, position), events plotted on the **log-frequency sweep axis**, ROI bracket overlays with live tags, ROI cards with sparklines + SNR badges, ambient next-prompt notice, keyboard-first marking.

Design principles (in intended contrast to the everything-visible widget grid of the prototype):

1. **Video is the hero.** The chamber view dominates. Everything else is a rail or strip. ROIs render as thin bracket outlines with compact live tags, not as control panels that float over the picture.
2. **Calm until it isn't.** The screen at rest is quiet: one accent color (signal blue) means *live/active*. Semantic colors (green/amber/red) are used only for state. An alert changes the ROI border and its rail card, and puts an event into the timeline: three coordinated signals, zero modal interruptions.
3. **Stage-based flow, not panel soup.** Setup → Rehearse → Monitor → Review as an explicit stepper. Each stage shows only its own controls (the many collapse buttons of the prototype become structure). Rehearse contains ROI drawing, threshold learning, and SNR badges. Monitor is read-only + "mark observation."
4. **Test context is part of monitoring.** Because Caffeinated EMC owns the sweep, the monitor screen shows frequency (large, tabular mono), dwell progress ring, target field, fwd/refl power, and position. The operator never changes windows to know *what caused* an event. Every event gets the frequency/level that caused it and is plotted as a dot **on the sweep timeline itself** (log-frequency axis, not wall-clock). Susceptibility becomes a map, not a list.
5. **Upcoming prompts are ambient.** The next operator action ("at 1.00 GHz: rotate to Face 2") is in the context strip as a quiet edge-lit card. It is visible long before it blocks.
6. **Typography & ground (v2):** system UI face for chrome; tabular monospace for every number that changes (frequency, power, timestamps, metrics). Uppercase micro-labels with wide tracking. **Light-first** (EMC32-habituated operators): chrome greys #E8EBEF family, white content panes, instrument blue #1F6FB2 accent; the dark stage is the video itself. A dark token set stays available for later use in a dim room. With tokens this is a swap, not a redesign.
7. **Events are cards with evidence:** severity edge, confidence badge, provoking-condition metadata line, clip thumbnail. Repeats merge (`×n`) and do not flood the list. Keyboard-first marking (`N` note, `Space` mark) is kept from the prototype.

WPF translation notes: the concept maps cleanly — top chips = status bar items, stage = `MediaElement`/D3D image with adorner-layer ROIs, rail = `ItemsControl` of ROI cards with WriteableBitmap sparklines, timeline = custom control. No component library is necessary, only styled primitives. The token set above becomes a ResourceDictionary.

## 11. Growth & equipment future-proofing (2026-07-06)

### 11.1 Architecture amendments (found by this review — cheap now, expensive later)

1. **The leveling loop levels an abstract quantity, not V/m.** The scope of today closes the loop on field strength. But every probable growth path changes the leveled quantity: BCI (ISO 11452-4) levels **current (mA)** from a current probe; conducted 61000-4-6 levels **EMF (V)** through power-meter math; substitution methods level **forward power (W)**. Thus the leveling/playback core of Caffeinated.Engine has a `LeveledQuantity` as its target (value + unit + sensor source + cal table), with 61000-4-3 field leveling as the first implementation. This is the most important future-proofing decision in the plan.
2. **Schema-version every persisted file.** Device profiles, hardware setups, tables, templates, sessions, results: each JSON carries `schemaVersion` from day one, with a documented migrate-on-load pattern. (The user's own Toolbox EMC-quote code shows the full machinery that is necessary when versions are added later: telemetry, normalizers, migration sources. With versions from day one, it is not necessary to build that again under pressure.)
3. **Signal-path element ratings, not just amp ceilings.** Couplers, attenuators, cables, and antennas also have power ratings, and the lab has a history of 2 kW-class amps. Each hardware-setup element carries an optional max-power rating. The pre-run validator computes the worst-case path power and refuses/warns when the power would be more than the rating of an element. Amp profiles are then not the only guard.
4. **Station identity.** Config and results stamp a `stationId`. It costs nothing now. It makes a second bench/chamber (or a shared network CaffeinatedData) an organizational exercise and not a schema break.

### 11.2 Instrument replacement map (what dies → what replaces it → what it costs Caffeinated EMC)

| Today (legacy) | Realistic replacement | Impact on Caffeinated EMC if designed as planned |
|----------------|----------------------|------------------------------------------|
| SML03 / SMR20 (GPIB) | R&S SMB100B/SMA100B class — **LAN/LXI-first**, USB, GPIB optional | None: drivers use VISA resource strings (`TCPIP::`/`USB::`/`GPIB::` interchangeable); new model = new quirk profile + minor SCPI deltas |
| NRVD + NRV-Z sensors | **R&S NRP USB power sensors — no meter chassis at all** | The contract design handles this paradigm change: `IPowerMeter` must model *sensors/channels as first-class* and must not assume a box with channel suffixes. Confirmed as a design rule now |
| TS-RSP/TS-USM switch | R&S OSP open switch platform (LAN) or relay unit | None if ISwitchUnit stays route-abstract ("connect source→amp2") with per-device path maps |
| AR M3-era amps | Modern AR "A/S" series, R&S BBA — Ethernet control, richer status | Amp profiles get optional remote-status polling; safety ceilings unchanged |
| HI-6005 probe | LSProbe (back from repair), ETS FP5000/6000 | Already covered: IFieldProbe spans polled-serial and streaming-TCP |
| Manual mast/turntable | EMCO/ETS or Inn-co positioner (the Virtual EMCO entry at GPIB0::16 shows that the intent existed) | The operator-prompt points of the sequencer are exactly where positioner commands go in (§7.5): prompts become commands, session model unchanged |

**Design rule that makes the whole table cheap:** transport is configuration, never code. Every driver addresses a VISA resource string or socket endpoint from the device profile, and model-specific behavior is in quirk profiles.

### 11.3 The controller PC is the most urgent equipment risk

Windows 10 reached end-of-support in **October 2025**: the bench PC uses an unpatched OS *today*. Plan a PC refresh intentionally, not after a failure:
- **Caffeinated EMC is unaffected** (.NET 8 xcopy → Win11 trivially).
- **EMC32 on Win11 is unverified** (the product is EOL; no vendor support). Test it on the new machine *before* you retire the old one, and keep the disk image (standing action) as the fallback. This risk indirectly makes the Caffeinated EMC timeline argument stronger.
- **It is possible that the GPIB interface does not survive the refresh:** if it is an old PCI/ISA card, Win11 drivers probably do not exist. Put a supported USB-GPIB adapter in the budget (NI GPIB-USB-HS+ or Keysight 82357B, ~$500–1000). VISA makes it transparent to EMC32 and to Caffeinated EMC.
- The shielded webcam, LSProbe TCP server, and serial probes all move with standard drivers.

### 11.4 Cheap growth paths the bench is already most of the way to

- **1–6 GHz radiated** (5G bands, customer requests): SMR20 (source to 20 GHz) and LSProbe 1.2 (to 8.2 GHz) already cover source + probe. The gap is only a 2–6 GHz amp + horn. In Caffeinated EMC that is one new band segment + amp profile + cal table. No code.
- **High-field automotive/MIL work** (the AR2kW/30 V/m profiles in the history of EMC32): template levels + per-profile ceilings + §11.1(3) path ratings are sufficient for it. RS103 modulation variants use the reserved modulation field.
- **Conducted 61000-4-6 un-parking**: the hardware exists (25 W amp, CDNs, clamps, current probes). The software cost is one leveling-quantity implementation (§11.1(1)) + a cal wizard variant.
- **Multi-probe uniformity** (when the LUMILOOP ecosystem grows): the cal engine takes the probe count as a parameter and does not assume one probe. Noted for the P2 implementation.

### 11.5 GPIB / transport universality (decision 2026-07-07)

**The stack, and where universality breaks:** application → VISA library (`visa32/64.dll`, IVI-standard C API) → vendor's IEEE-488.2 driver → GPIB card. VISA is the vendor-neutral layer. But the VISA of each vendor natively drives *its own* cards (NI-VISA ↔ NI cards, Keysight IO Libraries ↔ Keysight/Agilent, etc.). Two rules give universality: never bind below VISA, and make *which* VISA a runtime choice.

**Caffeinated EMC transport design — three providers behind one interface (`IInstrumentTransport`):**

1. **VISA provider with dynamic, configurable DLL loading.** Do not hard-link `visa32.dll` at compile time. `LoadLibrary` a configurable path (default: system `visa32/64.dll`; the IVI conflict manager routes it to the primary VISA). The Settings UI enumerates installed implementations (NI `nivisa64.dll`, Keysight `ktvisa*.dll`, R&S `RsVisa32.dll`) with a test button. This covers: **NI, Keysight/Agilent, ADLINK, MCC/Keithley-class GPIB cards** (each card whose vendor ships a VISA or an NI-488.2-compatible driver), plus — free with VISA — **LAN/LXI, USB-TMC, HiSLIP instruments and Ethernet-GPIB gateways** (Keysight E5810, NI GPIB-ENET).
2. **Prologix/AR488 serial provider.** The Prologix GPIB-USB dongle (~$150) and the open-source AR488 (~$30 Arduino build) are *not* VISA devices. They use a simple ASCII protocol on a COM port (`++addr`, `++read eoi`, …). A small provider that implements that protocol makes Caffeinated EMC work with the cheapest adapters available. These are ideal as lab spares/backups and for a second bench with a small budget. (~200 lines, well-documented protocol.)
3. **Virtual provider** — the simulation twin (§1.5), already planned.

**Rules that keep it universal:**
- Never call NI-488.2 (`gpib-32.dll`) or any vendor card API directly: that causes vendor lock-in. VISA only.
- No IVI-C/IVI-COM instrument drivers: they are heavyweight per-instrument installs. Caffeinated EMC sends raw SCPI through the transport (already decided).
- Transport identity is in the device profile (`visa://GPIB0::20::INSTR`, `visa://TCPIP::…`, `prologix://COM7?addr=20`, `virtual://nrvd`). A swap of a card or adapter, or a move of an instrument to LAN, is a config edit with zero code.
- A known coexistence quirk to document: the IVI conflict manager manages multiple VISAs on one PC ("primary VISA"). The explicit-DLL option of Caffeinated EMC prevents conflicts with the VISA that EMC32 expects.

**Net effect:** any GPIB card with a maintained vendor VISA, any $30–$150 hobby-grade adapter, any LAN gateway, and all future LAN/USB instruments: one interface, no rebuilds. This also decreases the risk of the PC refresh of §11.3: a minimum of two providers can drive the adapter that replaces the old card.

**Revisit triggers (intentionally no design for these until they occur):** emissions/receiver automation, reverberation or GTEM chambers, multi-bench orchestration, remote/networked operation.

## 14. Deployment & updates (decision 2026-07-07)

**Packaging: portable versioned folders, not a traditional installer.** `dotnet publish` self-contained (bundles the .NET 8 runtime) → a `CaffeinatedEMC-<version>/` folder with `caffeinated.exe`, distributed as a zip. No MSI/MSIX, no admin, no registry, no per-machine install. This is intentional, and it is the *correct* model here for three reasons:
1. **Zero-install is a stated advantage** (§1.3, §2) on a locked-down accredited-lab PC that already runs EMC32: xcopy from a USB stick, run on the same PC as EMC32, delete to uninstall.
2. **Versioned folders ARE the 17025 story.** `CaffeinatedEMC-0.3.0/` is adjacent to `CaffeinatedEMC-0.2.0/`. Each folder is self-contained and stamps its own version+hash into every session (§12.1). You never upgrade in place, and thus you never lose the ability to show exactly which version ran a test. The old version stays on disk as an immediate rollback.
3. **GitHub Releases carry the zip** (§13.5): the public release identity and the lab software identity become the same artifact.

**Updates: deliberate, never automatic.** Software that keys RF amplifiers must not silently update itself. The update flow is: download the new versioned zip → unzip it adjacent to the current one → smoke-test in virtual mode (`caffeinated-selftest`, §12.6) → if it touches the accredited path, do the side-by-side comparison (§9.3) → then tell the operators to use the new folder. The app *is permitted to* look on GitHub for a newer release and show an advisory ("0.4.0 available"). This is opt-in, off by default, and can be skipped on an air-gapped bench. But the app never downloads or installs itself.

> **Amended 2026-09-15 (user request: an update tool):** the app now also *does the first two steps when the operator clicks*. Help → Check for updates downloads the `CaffeinatedEMC-x.y.z.zip` of the release, verifies it against the published SHA-256 (releases without a checksum are refused), and unpacks it as a **new sibling versioned folder**. Everything that the original rule protected still applies: never silent or automatic (explicit click + confirmation), never in place (it refuses to overwrite an existing version folder; the folder in use is not changed and stays the rollback), never during a run or calibration, and the change to the new version is still an act of a person (Launch button, after `caffeinated-selftest`). CaffeinatedData that is adjacent to the exe is **copied** forward (the original stays with the old version). `CAFFEINATED_DATA` stays the designed method to share one data folder. The startup check stays opt-in and off by default. Release source: `WryterNCEE/Caffeinated-EMC-` GitHub Releases (a fork can override it in `CaffeinatedData/ui.update.json`). Stable builds get only stable releases as an offer. `-dev`/pre-release builds also get pre-releases. CI creates the Release (zip + `.sha256`) from a `vX.Y.Z` tag and refuses a tag that is not equal to `InformationalVersion`.

**Data survives updates because it is outside the app folder.** CaffeinatedData (device profiles, setups, tables, templates, results) must NOT be inside the versioned `CaffeinatedEMC-x/` directory, or an update would orphan it. Resolution order: `CAFFEINATED_DATA` environment variable → a fixed shared path → (dev fallback) a `CaffeinatedData/` adjacent to the exe. Every persisted file is schema-versioned (§11.1.2) with migrate-on-load. Thus a newer app reads older CaffeinatedData transparently. Validation records note which app versions are validated against which schema.

**Build/release mechanics:** a `publish` script (`dotnet publish -c Release -r win-x64 --self-contained -p:PublishSingleFile=false`) produces the folder. CI (§12.6) builds it on tagged commits. The tag = the version stamped in sessions. Single-file publish is not used for now (it is harder to inspect/validate; a folder of DLLs is more transparent for an assessor).

## 12. Final completeness sweep (2026-07-07) — the non-architecture gaps

### 12.1 Source control & software identification — **the gap that exists right now**
The Caffeinated EMC folder is not yet a git repository: no history, no backup, no release identity. For 17025, the first software question of an assessor is *"which version ran this test?"*. Thus:
- `git init` + private remote (or as a minimum an automated off-machine backup) **before P0 starts**.
- Semantic versioning with tagged releases. The deployed exe embeds version + build hash. **Every session file records the exact software version/hash that produced it**.
- Release = tagged build + changelog entry. The validation package (P4) refers explicitly to validated versions, and the re-validation scope per release is documented (what changed → what is verified again).

### 12.2 Bus factor — one developer is an organizational risk
At this time exactly one person understands Caffeinated EMC. Mitigations to build in from the start, not to add later: code that is intentionally simple and conventional (the §3 scaffold is already conventional .NET); a `docs/architecture.md` that is maintained as code is added (this plan is its start); quirk knowledge in config files and not in the memory of persons; and a second person who, as a minimum, follows the reviews (we recommend that you tell management about this). The 17025 aspect: assessors ask accredited labs who maintains critical software.

### 12.3 AM modulation headroom — a domain gotcha the validator must own
61000-4-3 calibrates the field **CW** but tests with **80 % AM**. This increases the peak envelope to ≈ **+5.1 dB** above the CW carrier. An amp that levels correctly during cal can clip during the test. That distorts the field, and nobody sees it. Thus the sweep-plan validator compares *peak* (modulated) power, not CW average, with the amp compression data and the §11.1(3) path ratings. The cal engine records the available headroom per frequency point. (This is a classic manual-review step that EMC32-era labs do on paper. Caffeinated EMC automates it.)

### 12.4 Video evidence: retention & client confidentiality
Event clips make session folders large and legally sensitive. Chamber footage of the unreleased product of a client is **client-confidential IP**:
- Retention policy config: clips are kept N days/months locally, then archived (network share) or purged. Results JSON/CSV are kept per the records schedule of the lab (17025 typically ≥ the accreditation cycle).
- Sessions tag a confidentiality flag. Each future Toolbox sync (§7b) excludes or encrypts video by default.
- The clip storage budget is enforced (rolling cap, oldest-archived-first). Thus a busy month cannot fill the bench PC disk in the middle of a test.

### 12.5 Software E-stop
The watchdog trips automatically (§8.4), but the *operator* needs an always-visible **RF KILL**: one button, one hotkey (Esc-Esc), on every screen of the app, connected to the watchdog layer (not the sequencer). It does RF-off + level-to-minimum in one action. It is cheap to build, and in principle mandatory for software that keys amplifiers.

### 12.6 Automated testing strategy (distinct from 17025 validation)
- **Unit/CI tier:** Caffeinated.Core + Caffeinated.Engine tested headless against virtual drivers: leveling convergence, validator refusals, watchdog trips, schema migrations. It runs on every commit on the dev machine.
- **Bench smoke tier:** rackmap/chaincheck become a `caffeinated-selftest` that runs read-only against the real bench in minutes. It is the confidence check before a session and the regression check after a change.
- Validation (P4) then *cites* the two tiers as evidence and does not invent tests from zero.

### 12.7 Smaller items, recorded so they don't vanish
- **Environmental conditions** in session records (temp/RH): a manual entry field now. Toolbox already researched Vaisala/Thermotron integration for automation later.
- **Accredited-promotion acceptance protocol, defined early:** side-by-side EMC32 vs Caffeinated EMC runs (same setup, same reference EUT), agreement within the measurement uncertainty of the lab, N≥3 runs per test type. With the definition now, P1–P3 collect the correct comparison data during their work.
- **Dependency license inventory** (OxyPlot MIT, OpenCvSharp Apache-2.0, all vendorable offline): one file in `docs/`, updated when a package is added.
- **External 10 MHz reference** (if the bench distributes one) recorded in device profiles as metadata. It is an input to the uncertainty budget.

## 13. Open source (decision 2026-07-07: Caffeinated EMC goes open source)

### 13.1 The one blocker: IP ownership sign-off
Caffeinated EMC is developed for the lab, presumably in lab time: **the employer almost certainly owns the code**. To make it open source, explicit management sign-off is necessary (ideally an email that names the license). The same sign-off must also cover the detection constants taken from the Toolbox prototype (§10.6.6): they are IP of the lab that becomes public. In all cases nothing R&S-proprietary ships: the EMC32 *importer* reads their file formats (interoperability, and that is acceptable), but no R&S files, manuals, or configs ever go into the repo.

### 13.2 License: **Apache-2.0** (recommended)
- Permissive → other labs can really adopt it (GPL frightens the IT departments of commercial labs); the explicit patent grant protects everyone; contribution terms are built in.
- Compatible with the whole dependency set (OxyPlot MIT, OpenCvSharp Apache-2.0).
- Lightweight contribution governance: **DCO** (signed-off-by), not a CLA.
- Alternative if the lab wants share-back guarantees: MPL-2.0 (file-level copyleft, still adoptable). Full GPL is not recommended for this audience.

### 13.3 Repo hygiene: public code, private lab
A split into two repos, enforced by a layout that already exists in the design:
- **Public `caffeinated-emc` repo:** src/, tools/ (rackmap, chaincheck), docs (sanitized design docs: they are good marketing), sample/demo CaffeinatedData with fictional instruments, CI.
- **Private lab repo (or only the lab PC + backup):** real CaffeinatedData (device profiles with serials, cal tables, hardware setups), session results, anything related to clients, validation-package records, rack-inventory.md (contains serials/session details).
- `.gitignore` in the public repo excludes `CaffeinatedData/`, `*.session/`, clips (the first protection). The app never writes inside its own install/source tree (the second protection; already the design: the data dir is separate).
- Before the first push: this plan gets a sanitation pass (client names — none present, serials — present in rack-inventory only, session IDs — cosmetic).

### 13.4 What open source buys (and doesn't)
**Buys:** the §12.2 bus-factor mitigation for free (external eyes, forkability = the lab is never orphaned); **free CI for public repos** (GitHub Actions gives the CI tier of §12.6 with zero infra); community instrument drivers/quirk profiles from the benches of other labs (the §11.5 transport + profile design is exactly the shape that attracts them); credibility with auditors and clients ("inspectable" is better than "trust us"); and a real user base. The labs that have no supported software after EMC32, with mixed legacy GPIB benches, are exactly the labs that RadiMation/ELEKTRA do not serve well.
**Does not change:** the 17025 story. Validation attaches to *the lab's pinned, hash-identified release* (§12.1), not to who can read the source. Community contributions go into *future* releases, and these go through the documented re-validation scope like any change.
**Costs (honest):** issue/PR triage time; public roadmap pressure; the name becomes a commitment. Mitigation: the README states the scope plainly ("radiated immunity first; PRs for other standards welcome"), maintainer = the lab, no support SLA.

### 13.5 Setup checklist (once §13.1 sign-off exists)
1. `git init` → GitHub public repo (an org account for the lab is better than a personal account), default branch protected.
2. `LICENSE` (Apache-2.0), `NOTICE`, `README.md` (what/why/status: pre-P0 design phase — the design docs ARE the current deliverable), `CONTRIBUTING.md` (DCO, code style), `docs/licenses.md` (dependency inventory, §12.7).
3. `.gitignore` per §13.3; sample CaffeinatedData with fictional bench.
4. GitHub Actions: build + unit tests on push (virtual-driver tier).
5. Name check: "Caffeinated EMC" (decided 2026-11-04) — make sure that there is no trademark collision in T&M software; repo slug `caffeinated-emc`.
6. Releases: tags + GitHub Releases that carry the version/hash that sessions stamp (§12.1). Public releases and 17025 software identification become the same mechanism.

## 15. Transient immunity T-track (surge / EFT / dips) — EMC Partner IMU3000 (2026-07-09)

This scope expansion was investigated and adopted as a design track on 2026-07-09. The lab owns an **EMC Partner IMU3000** (the self-contained transient box behind the "nothing in this rack" row of §2 of rack-inventory) **with the Ethernet interface fitted, EPOS firmware, and a TEMA3000 license — all three confirmed by the lab.** Targets: IEC 61000-4-4 EFT/burst, 61000-4-5 surge, 61000-4-11 dips/interrupts (ring wave / -4-8 magnetic field are possible, and depend on the fitted modules — inventory item, §15.6). This is the first non-sweep test family of Caffeinated EMC and its first non-GPIB, non-SCPI instrument. The plan anticipated both on paper (§11.1 LeveledQuantity generalization, §11.5 transport-is-config), but neither was exercised until now. One of the two (dB-domain leveling) does **not** apply (§15.3).

### 15.1 Interface reality — the one hard gate

- Remote control is **Ethernet, with EMC Partner's proprietary EPOS protocol**. The only sanctioned client is their TEMA3000 Windows suite. **No public command reference, no SCPI dialect, no LabVIEW/IDNet driver exists** (verified by search 2026-07-09). RS485 exists but drives their automated CDN accessories. Programmable BNCs give PLC-style trigger I/O.
- **T1 (full driver) is gated on remote-protocol documentation from EMC Partner.** This is a request to a supplier, not an engineering problem. The lab is a paying TEMA3000 customer: present it as a system-integration request.
- **Decision: no sniff-and-ship.** A capture of TEMA3000↔generator traffic (Wireshark) is acceptable as private research to find the shape of the protocol. But an accredited-path driver is never built on an undocumented protocol: it is fragile against firmware updates, it cannot be defended in a validation package, and it is bad for supplier relations.
- **Fallback if docs are refused:** TEMA3000 continues to own transient *automation* exactly as EMC32 owns accredited radiated (§9.3 Option-2 pattern). T0 below still ships in full, because it needs no protocol at all.
- **Revisited 2026-09-30 — owner decision: build the driver from the capture.** A relay that logs the traffic between TEMA3000 and the lab's IMU3000 (firmware 3.9.3) showed that the premise above was incorrect. The control port (TCP 50500) uses newline-terminated, SCPI-like **text**, and the generator describes every parameter itself (value, default, limits, unit, lock). The capture covered connect, surge and EFT runs, dip setup and the FTP report fetch (`docs/imu3000-protocol.md`). The lab owner decided to build T1 on the capture and not to wait for EMC Partner. These guards replace the documentation of the supplier. The driver refuses to *control* firmware that it was not validated against (status reads still work). Parameter limits come live from the generator, never from the code of Caffeinated EMC. Every write is read back. And the §15.4 T1 exit proof stays unchanged: an automated run whose report agrees with a TEMA3000 run of the same test, before anything accredited moves off TEMA3000. A request to EMC Partner to confirm the command set is still worthwhile and is now a much smaller request. The first step shipped: a read-only status client (`Caffeinated.Drivers.EmcPartner.Imu3000`, `caffeinated-selftest --imu`) that sends only two read queries (`?`, `RUN?`).
- **UI (owner decision 2026-09-30):** transients get their own window, opened from the View menu, adjacent to the radiated main window, KiCad-style. The two windows can be open and can run at the same time. Each has its own Run / Stop / kill, and each shows the live run of the other with its kill.

### 15.2 The value asymmetry — why this track is *cheaper* than radiated

In radiated, Caffeinated EMC owns the measurement physics: leveling loops, uniformity cal, path corrections, AM headroom. In transient tests **the certified waveform is inside the box**: 1.2/50 and 8/20 surge shapes, 5/50 ns burst timing, dip depth/duration are the hardware calibration of the generator itself. Its cal cert verifies them, not software. The task of Caffeinated EMC becomes parameter setting, scheduling/counting, **EUT monitoring, evidence, and reporting**. That is exactly the subsystem (§10) that is the strongest part of Caffeinated EMC and that transient benches classically do not have. Today, only the eyes of the operator detect transient susceptibility between flashes, with no log and no time. The §10 stack (video ROIs, per-window verdicts, evidence clips, camera-health inconclusives) transfers fully and is net-new lab capability from the first T0 run.

### 15.3 Domain-model fit

**Transfers unchanged:** ITransport + device profiles/quirks/packs (§11.5), event-sourced sessions + write-ahead journal (§8.1), HTML report + CSV export discipline (§7.5), monitor channels incl. threshold-search plumbing (§10), coexistence lockout (§8.2 — it gets a TEMA3000 process check in addition to the EMC32 check), config snapshots, CaffeinatedData layout.

**New — parallel constructs, not modifications:**
- **A pulse/dip schedule is not a sweep.** A new template kind (TestKind discriminator on TestTemplate vs. a sibling type — decide at T0 build). Its payload is an ordered list of **transient events**: {test type; level (absolute V/kV or % of nominal — see below); polarity; coupling path (L-N / L-PE / N-PE / …); phase-angle sync; rep rate + count (EFT); dip depth/duration/repetitions (-4-11 severity tables)}.
- **TransientRunner** adjacent to PlaybackRunner: it executes the schedule, samples monitor channels per event window, journals per event, and gives the operator a prompt at each place where automation stops (coupling changes, EUT power cycles — and in T0, *everything*).
- **`pulses.csv`** — a sibling frozen contract (points.csv v1 stays unchanged; the additive-only rule means a new file, not columns forced into the old file): `event_index, test_type, level_v, polarity, coupling, phase_deg, count, eut_verdict` — freeze at T0 exit, with the same pinned-header-test discipline as §7.5.
- **Levels are linear, not dB.** The dB-domain math of LeveledQuantity (§11.1) does not apply: transient severities step in absolute volts / percent through the severity ladder of the standard. Threshold search (§10.4) gets a **ladder/linear step mode**: go down the -4-4/-4-5 severity levels (or configured V steps) to the recovery level. It has the same skeleton as the radiated search (abort on Inconclusive, floor-bounded results, watchdog-aware), with different step arithmetic.

### 15.4 Build phases (T-track — interleaves with the P-track, touches no radiated code)

| Phase | Deliverable | Gate | Exit proof |
|-------|------------|------|-----------|
| **T0** | Manual-instrument pattern (mast/turntable precedent): template holds the schedule, operator prompts drive the IMU3000 front panel, monitor channels judge each event window, evidence clips + pulses.csv + HTML report section | Bench time only — **no protocol needed** | A recorded EFT or dips run on a sacrificial EUT: video verdicts + clips + report |
| **T1** | `tcp://` transport (raw socket; the LSProbe precedent, §8.5) + EPOS driver (parameter set, arm/trigger, status + pulse-count readback, abort) + VirtualBench IMU twin (§1.5 sim-twin rule) + TEMA3000 lockout | **EMC Partner protocol docs** | An automated -4-4 run whose report matches a TEMA3000 run of the same test |
| **T2** | Severity-ladder threshold search, -4-11 dip matrices, phase-angle sweeps; side-by-side comparison runs vs TEMA3000 as validation evidence | T1 | A recorded threshold-search run; comparison record per §9.3 |

T0 is intentionally first. It gets value immediately from the §10 stack that is already built. It produces the schedule/report models that T1 will drive later. And it loses nothing if the protocol request stops. The front panel / TEMA3000 stays authoritative for all accredited transient work until Caffeinated EMC wins side-by-side. The migration rule of §9.3 applies to this track without change.

### 15.5 Safety deltas (surge is not RF)

- The **hardware safety circuit/interlock of the IMU3000 stays primary**. Software is never the last protection against an 8 kV output. The trip ladder (§8.4) maps to a **PULSE KILL**: stop schedule → abort command (T1) → verify idle through status readback. In T0 the kill is an operator instruction shown with the same prominence as RF KILL (§12.5).
- **EMI self-exposure is expected, not exceptional:** EFT/surge events will glitch cameras, serial links, and possibly the bench NIC. These are the same channels that do the monitoring. The camera-health rule of §10.6 (no frames → Inconclusive, never Fail) is essential here and extends to every channel type during pulse windows. Placement: the monitoring camera and the PC stay off the coupled lines of the EUT. The optical-isolation guidance of the vendor for the Ethernet segment applies.
- **A failed pulse-count readback is a stop, not something to ignore:** if the box cannot confirm how many pulses fired, the event is Inconclusive and the schedule pauses. This is the §8.3 honesty rule (never fabricate a reading) applied to counts.

**Revisited 2026-10 (what was built, against §15.3–15.5):** the schedule became `TransientTemplate`
(a sibling type; each step is one generator test in the parameter names of the IMU3000 itself), and
`TransientRunner` runs it. `pulses.csv` is `step,step_label,test,pulse,time_utc,polarity,phase_deg,upeak_v,
ipeak_a,coupling` (a per-pulse record as the generator reports it; the EUT verdict is per step, on the
IEC clause 9 scale, in the record). T0 (the manual front-panel pattern) was not built: T1 came first,
from a captured TEMA3000 trace. The TEMA3000 process lockout was not built (TEMA3000 runs on a different PC;
the generator accepts several clients). A pulse count that cannot be read is recorded as "pulse, not read"
and the run continues. A STOP that the software did not send, an ERROR, an unknown state or an unvalidated
counter stops the run, and the stop is read back.

### 15.6 Open items (record answers in rack-inventory)

1. **Request EPOS remote-protocol documentation from EMC Partner** — the T1 gate. All other items below are inventory.
2. Unit inventory: exact model/options (fitted modules — surge / EFT / ring / dips), EPOS firmware version, cal cert date → rack-inventory row.
3. Dips reality check: built-in limits (≈5 A dips+variation / 16 A interrupt) vs. the typical EUT supply currents of the lab. Is an external variac/PFS extension necessary for the product mix?
4. Coupling inventory: which CDNs / coupling accessories exist for the lines under test (single-phase, three-phase, capacitive clamp for signal lines)?
5. TEMA3000: version, and if its results/reports export in a readable format. A TEMA3000-result reader would serve the comparisons of §15.4 as the planned EMC32 .Result reader serves radiated.
6. Accreditation status of transient tests today. It decides if T0 output is accredited-adjacent evidence or R&D-only.

