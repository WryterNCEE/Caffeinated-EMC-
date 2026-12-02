# Security policy

Caffeinated EMC controls RF power amplifiers and writes laboratory records. Two types of problem are
security problems here:

- **Safety:** anything that can leave RF on, increase the level to more than a limit, move a relay with
  RF on, switch a probe laser, or prevent the operation of RF KILL.
- **Records:** anything that lets a person change a session record, its manifest, the audit log or the
  anchor, and verification does not show the change.

## Reporting

Report privately, not in a public issue. Use **Report a vulnerability** on the **Security** tab of the
repository (GitHub private vulnerability reporting). Tell us the version (Help → About), what you
did, what occurred, and if hardware was involved.

You will get an answer in a maximum of ten working days. A fix is released as a new version with a line
in CHANGELOG.md. The author of the report gets credit unless the author asks for no credit.

## Supported versions

Only the latest release gets fixes. The updater (Help → Check for updates) installs a new version
adjacent to the old version. Thus the move to the new version does not change a validated version that
is still in use.

## What this is not

The limits, the watchdog and RF KILL of Caffeinated EMC are software interlocks. They do not replace the
hardware interlocks of the chamber. A report that a person at the bench PC can defeat them is expected.
The hardware interlocks are there for that.
