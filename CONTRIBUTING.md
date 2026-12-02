# Contributing to Caffeinated EMC

Thanks for helping labs escape abandoned EMC software. A few ground rules keep this sustainable for a small maintainer team.

## The short version

- **License/DCO:** contributions are Apache-2.0; every commit needs a `Signed-off-by:` line (`git commit -s`) certifying the [Developer Certificate of Origin](https://developercertificate.org/).
- **Scope:** radiated immunity is the core. PRs extending other methods (conducted, BCI) are welcome if they ride the existing abstractions (LeveledQuantity, transports, profiles) — open an issue first for anything architectural.
- **The most valuable contribution is a device profile.** If Caffeinated EMC drives your bench's instrument after you wrote a quirk profile or driver subclass, please upstream it — that's how this project beats the commercial driver libraries.

## What we will not merge

- Vendor-proprietary files of any kind (manuals, firmware, config exports from commercial software). Code that *reads* third-party file formats for interoperability is fine; their files are not.
- Anything that weakens the safety layer (watchdog bypasses, validator opt-outs without logged operator override).
- Real lab data: serials, calibration records, session results, or chamber footage in tests/fixtures — use the fictional sample bench.

## Practical notes

- **Build:** .NET 8 SDK, `dotnet build` — no other prerequisites. Everything must run with zero hardware via virtual drivers (`virtual://` transports).
- **Tests:** `dotnet test` must pass; new engine behavior needs a virtual-driver test. Hardware-only claims go in the PR description with your bench details.
- **Style:** match surrounding code; boring is a feature (see docs/architecture notes — this software may outlive its maintainers, deliberately).
- **Safety-relevant changes** (leveling, watchdog, validators) get extra review latency. Expected; please be patient.

## Reporting instrument compatibility

Even without code, an issue titled "Works/Fails: <instrument model>" with your transport, VISA vendor, and quirk observations directly improves the profile library. This is the community on-ramp — use it freely.
