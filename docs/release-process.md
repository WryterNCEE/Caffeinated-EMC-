# Release process — change control for an accredited tool

A release is a tagged build from a clean tree. Its tests, its validation record and its checksum
are filed together with it. No other build is permitted to make an accredited record: Caffeinated EMC
marks all other builds "unreleased" on the readiness card and in the report (refer to
`SoftwareIdentity`).

## Cutting a release

```
pwsh build\release.ps1 -Version 0.3.0 -Push
```

The script does these steps:

- It refuses a working tree that has uncommitted changes.
- It runs the test suite.
- It sets `Version` / `InformationalVersion` in `Directory.Build.props` to `0.3.0` (it removes
  `-dev`).
- It commits "Release v0.3.0" and tags `v0.3.0`.
- With `-Push`, it pushes the tag.

Without `-Push`, all the changes stay local until you do `git push --follow-tags`.

**CI builds the release from the tag. This gives one set of artifacts, and the lab files only this
set** (roadmap T-1). The release job does these steps:

- It makes sure that the tag is equal to the version in `Directory.Build.props`.
- It runs the suite two times (with the settings of the machine and with de-DE) and keeps the
  results.
- It publishes the self-contained folder, the zip and the SHA-256.
- It runs `caffeinated-selftest --validate` **from the published exe** against a scratch data folder.

Then the release job attaches these files to the GitHub Release:

- `CaffeinatedEMC-0.3.0.zip` and `CaffeinatedEMC-0.3.0.zip.sha256` — the updater installs this zip, and the
  equipment record cites it;
- `CaffeinatedEMC-0.3.0-validation.txt` — you can derive each check manually, and "release build: yes" is
  one of the checks; a failure of one check stops the release;
- `CaffeinatedEMC-0.3.0-test-results.zip` — the two test runs.

A zip that is built on a desk has a hash that is different from the hash of the installed zip.
Thus such a zip is never a release artifact. `-Rehearse` runs the tests, a local publish and the
validation record, and it does not touch git. Use it for a check before you tag. Its
release-build check fails by design: a `-dev` build is not a release.

After the release, set `InformationalVersion` back to `0.4.0-dev` and commit. Then the next bench
build is marked unreleased again.

## What goes in the validation file

For each approved release:

- the tag and the commit (`git describe` prints it; each session records it);
- the SHA-256 of the zip (`CaffeinatedEMC-0.3.0.zip.sha256`, which CI attaches to the GitHub Release) —
  the equipment record cites this hash, and an installed copy is compared with it;
- the validation record (`CaffeinatedEMC-0.3.0-validation.txt`) and the test results
  (`CaffeinatedEMC-0.3.0-test-results.zip`), both from the same CI run;
- the bench comparison for the release when the rack, the method or the measuring code of the
  software changed (Caffeinated EMC against EMC32, or against the previous release, on the same EUT
  and setup);
- the person who approved the release for accredited work, and the date of the approval.

## What counts as a change needing revalidation

All changes in `src/Caffeinated.Core`, `src/Caffeinated.Engine`, `src/Caffeinated.Drivers` or `src/Caffeinated.Data` — the
measurement, safety, driver and record code. `caffeinated-selftest --validate` and the test suite are
the minimum. A change to how a level is set, replayed or judged also makes the bench comparison
necessary. Changes to the UI only (`src/Caffeinated.App`) make the tests and the validation record
necessary.

A package update is also a change. Each project records its exact package graph in
`packages.lock.json`, and CI restores in locked mode. Thus a package cannot change below a
build. A package or action update is a change like any other: it is made on purpose and goes through CI.
Before a release uses an update, the update also goes through the same review as a code change. The
lock files include the win-x64 runtime that the release publishes. Thus a publish never writes a
lock file again and never makes a release tree dirty.

## Installing a release on the bench PC

1. Unzip the release **beside** the previous version. Never copy a new folder over an old folder.
   A `CaffeinatedData` beside `caffeinated.exe` would be merged with the `CaffeinatedData` in the copy.
   A publish folder that the program ran from contains a `CaffeinatedData`.
2. Run `caffeinated-selftest` in the new folder. It loads the shared `CaffeinatedData` read-only and
   reports what would not plan.
3. Point the desktop shortcut at the new folder.

`CAFFEINATED_DATA` keeps the data folder shared across versions. Keep the previous folder until the
review of the first accredited session on the new folder is complete.
