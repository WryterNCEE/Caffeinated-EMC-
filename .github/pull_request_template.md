<!-- Thanks for the pull request. The workflow and the rules are in CONTRIBUTING.md. -->

**What this changes and why:**

**How it was tested:**
- [ ] `dotnet test` passes (both test projects)
- [ ] Also run with `CAFFEINATED_TEST_CULTURE=de-DE` if it touches numbers, dates or files
- [ ] Hardware involved? Say which instruments, transport and VISA vendor, and what you saw:

**Safety** — tick one:
- [ ] This does not touch levelling, the watchdog, limits, RF KILL, switching or the probe laser.
- [ ] It does, and the description says how RF stays off (or is switched off) on every path it changes.

**Records** — does this change what a session record, report or audit line contains? If so, say how an
older record still verifies.

- [ ] No real lab data in tests or fixtures (serials, client names, calibration records, chamber footage).
