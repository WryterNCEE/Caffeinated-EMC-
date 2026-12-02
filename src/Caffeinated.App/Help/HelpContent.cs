namespace Caffeinated.App.Help;

public sealed record HelpTopic(string Section, string Title, string Body);

/// <summary>
/// The user guide in the app. Its reader is a radiated-immunity operator at the bench,
/// not a developer. The build compiles the guide into the app. (Thus the guide is
/// self-contained, and its version agrees with the version of the app.)
/// <see cref="HelpMarkdown"/> renders it.
/// </summary>
public static class HelpContent
{
    public static readonly IReadOnlyList<HelpTopic> Topics = new List<HelpTopic>
    {
        // ── GETTING STARTED ──────────────────────────────────────────────────
        new("Getting started", "Welcome to Caffeinated EMC",
@"# Welcome to Caffeinated EMC

Caffeinated EMC opens on its **front door**. The front door is one small window with a tile for
each tool and for the items that the tools share. **Radiated immunity** opens the radiated
window. **Radiated emissions** and **Conducted emissions** open their own windows. The windows
can be open at the same time, on different monitors. **Records & review** opens the radiated window on its Review tab.
**Settings**, the **User guide** and the **Data folder** are the same from each tool.

If you close a tool window, the program shows the front door again. If you close the front
door while a tool window is open, the program hides the front door and the tool windows stay
open. The **⌂** button in the station bar of a tool window shows the front door again.
Caffeinated EMC closes when the last tool window closes, or when you close the front door with
no tool window open. Caffeinated EMC never closes during a run: it points at the window where
the run is. A bench PC can start directly into a tool with `caffeinated.exe --radiated`,
`caffeinated.exe --emissions` or `caffeinated.exe --conducted` (the front door stays behind the
tool window).

Caffeinated EMC runs **radiated RF immunity tests** (IEC 61000-4-3, 80 MHz–3 GHz) on the bench
of this lab. It sets the signal generator from a stored calibration and monitors forward and
reflected power. It tells you when to move the antenna to each position, monitors the EUT, and
records all the data.

The design of the program is **safe first**. The program sets RF to off on every exit path. An
independent watchdog trips on reflected power and on forward power that is more than the
rating of the amplifier. The watchdog also trips on forward power that is far from the
calibration, and on a reading that is not a power. The software refuses to run a test that it
cannot validate. A test template cannot disable any of these functions.

> Are you new here? Read **The five-minute path** next. Then keep the **Caffeinated EMC Guide**
> (the panel at the bottom right) open. It always shows your next step for the data that you have.

## What it is not

Caffeinated EMC does not replace EMC32 for accredited runs at this time. You use the two
programs side by side. Today, Caffeinated EMC is for R&D and pre-compliance. It becomes
accredited only after a formal validation package. If you are not sure about an accredited
test, use EMC32.

## The golden rules

- **Never run a real test with EMC32 open.** Two controllers on one GPIB bus are a
  known cause of failure. Caffeinated EMC refuses to start a physical run or a
  bus scan while EMC32 runs.
- **Enter safety limits before real RF.** The max drive of the generator and the power ratings
  of the amplifier come from datasheets. If they are absent, Caffeinated EMC gives you a
  warning. But you must set them.
- **Watch the readiness card.** Before you press Run, it tells you each thing that is incorrect.
- **An edit counts once it is saved.** The Device List, Hardware Setups and Test Templates
  forms change nothing until you press Save. Until then, the form shows *Unsaved changes* and
  the readiness card shows the same message. A run uses the saved version. **Discard changes**
  sets the form back to the saved version. If you select a different item or close
  Caffeinated EMC with unsaved changes, the program asks if it must save them."),

        new("Getting started", "The five-minute path",
@"# From nothing to a running test

These are the five steps, in sequence. The **Caffeinated EMC Guide** (bottom right) shows you
the same sequence and shows the step that you are on.

1. **Add your instruments.** Use Devices → Scan for instruments. The scan finds the
   instruments on the bus. It gets the personality of each instrument from a device pack.
   Then type the safety limits of each instrument (from the datasheet). See **Device List**.
2. **Bind a hardware setup.** In Hardware Setups, connect the generator, power meter and field
   probe to your instrument profiles. Set the meter-path corrections (the coupler dB).
   See **Hardware Setups**.
3. **Get a calibration table.** Run a uniformity calibration (Calibrate tab). As an
   alternative, import a table from EMC32 (File → Import EMC32 folder). See **Calibration**.
4. **Make a runnable template.** In Test Templates, bind each band segment to a setup and a
   cal table. Then clear the review flag. See **Test Templates**.
5. **Run.** Select the template on the Test Run tab. Press Run. See **Test Run**.

A new installation starts **empty**: it has no instruments and no setups. The Guide starts at
step 1. If you do not have a rack, use **Help → Load the simulated bench…**. It adds four
virtual SIM instruments, a bound setup, a calibration table and a runnable template. Then you
can look at every screen and run a sweep without a real instrument. You can delete the SIM-*
objects at any time.

> It is not necessary to do all of these steps each time. After you set up your bench, the daily
> work is: select a template, read the readiness card, press Run."),

        new("Getting started", "The Guide and the readiness card",
@"# Two things that keep you on track

## The Caffeinated EMC Guide

The panel at the bottom right is a **deterministic assistant**. It reads your real data and
shows the next real step (add instruments → bind a setup → get a cal → make a runnable
template → run). Each step has a **Go →** button that takes you to the correct place. It is not
a chatbot and it never makes a guess. Close it with the ✕. Open it again from Help → Getting
Started.

## The readiness card (Test Run)

When you select a template, Caffeinated EMC immediately makes its sweep plan. It shows the
verdict **before you press Run**:

- **Green — Ready**: the point count and an estimated duration.
- **Amber — Not ready**: a list of every problem (✕ errors, ⚠ warnings).

Correct the problems in the list. Then you never press Run and get an error. Warnings do not
prevent a run. But make sure that you understand each warning (an old cal, a hash mismatch, a
safety limit that is absent)."),

        new("Getting started", "Settings, the theme and the simulated bench",
@"# Settings

**File → Settings…** contains the preferences of the operator
(`CaffeinatedData\ui.settings.json`). Every PC that uses the same data folder shares them:

- **Appearance** — dark (the default) or light. The program applies it when you click, thus you
  can compare. Cancel, Esc or the X of the window set it back.
- **Uniform field grid** — the rows × columns and the spacing that a new calibration area
  starts with. The default is 4 × 4 at **0.5 m**: IEC 61000-4-3 6.3.1 makes a uniform field
  area from 0.5 m squares. The **numbering** is also here: the corner where P01 is and the
  direction of the numbers. The program combines a grid with a different spacing by the same
  rule. But the table and the report call it a **lab rule**, never an IEC 61000-4-3 area. Use
  the numbering of the lab. Then the positions of a new calibration agree with the old files.
  A new custom grid on the Calibrate tab starts with these values. The boxes on that tab change
  the values for one area. A shipped method keeps its own numbering.
- **Operators** — the names that records contain (the Operator box of the station bar offers them).
- **Station** — the name that a record contains when no radiated hardware setup gives a name
  (a PC that runs only the emissions windows).
- **Records — anchor folder** — see **Records, audit trail and verification**.

## Reports

On the **Reports** tab of Settings, you set the form of the reports of the lab, for all three windows at the
same time. At the top are the name of the lab, a line below it (an address, the accreditation certificate), a
footer and the logo file. Every report that the program writes from a report template contains them. Below
them are the **report templates** of the lab, for each kind of test: radiated immunity, radiated emissions
and conducted emissions. Each report template has a name, the person or group that it is for, and its
**layout**. The layout is the blocks of the report in the sequence in which you read them. The buttons are
＋ Add, Duplicate, Remove. Every lab starts with *Full report* and *Results*.

**Edit layout…** opens the layout editor. The outline on the left is the report, from top to bottom. Drag a
block to move it (or use Alt+↑ / Alt+↓). The eye hides a block but keeps it. ✕ (or Delete) removes a block.
**＋ Add** offers the blocks of that kind of report, in groups: who, when, how · test setup and equipment ·
charts · results · trail and extras · text and layout. You can add a section one time only, and it is grey
after you add it. You can add a heading, a paragraph, the lab logo, a page break and signature lines as many
times as necessary.

The settings of the selected block are on the right. They are: the text of a heading or paragraph, if a chart
goes in as the PNG of the window, the roles on the signature lines, and the width of the logo. The text can
contain placeholders that the program fills from the record: {EUT} {Serial} {Job} {Date} {Operator} {Station}
{Template} {Standard} {Outcome} {Record} {Criterion} {Mode} {Supply}. *Everything* and *Results* are presets
that you can start from.

The right half of the editor is the **preview**. It is the page that the program draws from a real record.
This is the newest record of that kind. If you come from Report… on a record, it is that record. The program
draws the page again a moment after each change. The selected block has an outline. A click on a section in
the page selects its block. **Open in browser** opens the same page in the browser, to see the final result
and to print it. The Print button of the page (top right) prints the page and does not show on the paper. The
preview pane must have the WebView2 runtime from Microsoft (Windows 11 has it). Without the runtime, the pane
tells you, and Open in browser gives you the preview. A template that is older than the layouts has ticks.
The program reads it as its ticked sections in the issued sequence. It becomes a layout the next time that
you save Settings.

The program issues a report when a run closes (report.html in the record). This report always contains all
the blocks: it is the page of the record. A report template is a variation that goes with it. A test template
ticks the report templates that the program must write at close. The tick boxes are **Reports at close** in
the radiated template form and the emissions template editors. The run writes
each report to `CaffeinatedData\Reports\<record>\<report template>\`. The run never writes them into the
record, and the manifest of the record stays as it was at close. The events or the log of the run tell you
which reports the run wrote and which reports it did not write. A name that Settings does not have now writes
nothing, and the editor shows it as *not in Settings*.

**Report…** is available on each record: on the Review tab, and in the
run strip and Records of the Emissions window. It lets you select a report template and shows its layout. You
can change the layout for that one report (**Change the layout for this report…** opens the same editor). You
can also keep the changed layout as the layout of the template. The page tells you the record that it came
from and the time. Charts can go in as PNG images that the window draws. *Charts as PNG only* writes only
those images, for the test report of the lab.

## The simulated bench

**Help → Load the simulated bench…** adds SIM-GEN-1, SIM-METER-1, SIM-AMP-500W and
SIM-PROBE-1 (all virtual). It also adds the SIM-80M-230M setup, bound and ready, and an 18 V/m
calibration table (1.8 × the test level, as IEC 61000-4-3 sets it for 80 % AM). It also adds a
runnable 10 V/m 80–230 MHz template. No item of the simulated bench sends commands to a real
instrument. A run on the simulated bench shows the function of every screen. If you load it
again, the program writes the same files again. When you do not use the SIM-* objects
any more, delete them from their tabs.

## Where things live

**Ctrl+S** saves the Device List, Hardware Setups or Test Templates editor that is on the
screen. Green text below the form tells you what the program saved. The next edit clears this
text. You can set the field probe, amplifier and switch unit of a setup back to **(none)**.
Caffeinated EMC opens at the position where you last closed it. If that monitor is not there,
the program moves the window onto a screen.

The list pane of every tab has a **＋ New** and a **Delete**. The Explorer on the left shows
every object, with a count for each group and a filter box. File → Open data folder shows the
files. There is one JSON file for each object. It is safe to make a backup of these files or to
copy them to a different PC.

The tables are calibration tables, correction tables and measured gain references. They are in
the list below **Tables** in the Explorer. To read a table, double-click it, or right-click →
**View…**. The view shows when and how the table was made, the objects that use it, and every
point, with **Copy as CSV**. The view is read-only. A table changes only when you calibrate or
import it again. Right-click → **Delete…** first tells you the templates or setups that use the
table. The program destroys nothing: the file moves to `CaffeinatedData\Tables\Deleted`. The
audit log records the deletion with the hash of the file. If you move the file back into
Tables, the table is available again. If a calibration has the name of a table that exists,
the program asks before it replaces that table."),

        new("Getting started", "Updating Caffeinated EMC",
@"# Updating Caffeinated EMC

**Help → Check for updates** looks for a newer release on GitHub. The program downloads
nothing until you press **Download & install side-by-side** and confirm.

## What the install does

1. The program downloads the `CaffeinatedEMC-x.y.z.zip` of the release. It compares the
   **SHA-256** of the file with the checksum that was published with the release. The program
   refuses and deletes a release without a checksum, or a download that does not agree.
2. The program unpacks the file as a **new folder beside this one**: `CaffeinatedEMC-0.3.0`
   comes into view adjacent to `CaffeinatedEMC-0.2.0`. The program does not change the version
   that you use now. That version stays as your rollback. It is still the same software that
   made its sessions.
3. Your data: if you use a shared `CAFFEINATED_DATA` folder, the new version uses that folder.
   If your CaffeinatedData is beside the exe, the program **copies** it into the new version.
   The original stays where it is. Sessions that you record in the new version will not show
   in the old version.

The install refuses to run during a test or calibration. It never overwrites a version folder
that already exists.

## Before you switch

Run `caffeinated-selftest.exe` in the new folder (a read-only check). Then use **Launch new
version**. If you use this build for accredited work, the release procedure of your lab
(side-by-side comparison runs) applies before operators move to the build.

## Startup check

The *Check for updates when Caffeinated EMC starts* box is **off by default**. Thus an offline
or locked-down bench PC makes no outbound calls. When the box is on, the check is quiet. A
link shows in the status bar only when a newer version exists. **Skip this version** hides
the link. The program offers only stable releases to a stable build. The program also
offers pre-releases to a `-dev` build."),

        // ── THE TABS ─────────────────────────────────────────────────────────
        new("The tabs", "Device List",
@"# Device List — your instruments

A **device profile** is one instrument as data. It contains the class, model, serial number,
transport (how Caffeinated EMC connects to the instrument), safety limits and quirks. The
classes are generator, power meter, field probe, switch and amplifier.

## Adding instruments

The fast procedure is **Devices → Scan for instruments**. The scan looks at each address on
the bus and identifies each instrument. Then you can make a profile with the correct transport
and with a **device pack** applied. The device pack supplies the dialects, init commands and
units (the personality of the instrument). The scan also finds a unit that answers without
EOI (the TS-RSP relay panel). The scan tries `?termchar=lf` on a listener that stays silent,
and records the address that answered. A pre-488.2 unit that answers only a legacy `ID?` gets
the `noIdn` quirk.

You can also add profiles manually: New, fill in the fields, Save.

## Applying a device pack by hand

The scanner sees only the GPIB/VISA bus. Other instruments are a **field probe on `tcp://`**
(the HI-6005 through caffeinated-probe, the LUMILOOP), a profile that you made manually, or an
EMC32 import. For these, select the pack at the bottom of Device Properties and press **Apply
pack**. Caffeinated EMC shows each change that it made: the quirks that it added, and each of
your values that it **kept**. A fact that you found at the bench always has priority over a
pack default. The program also shows the *verify at the bench* notes of the pack. The program
saves nothing until you press **Save device**.

## Safety limits — you must set these

Adjacent to the serial number, **Calibration due** (yyyy-MM-dd) and **Certificate** record the
calibration of the instrument for the report. A run that uses the instrument after that date
gets a warning.

Packs and the scanner never fill in safety limits. This is intentional: the limits come from
datasheets:

- **Max drive** (generator): the maximum level. Caffeinated EMC never commands a higher level.
- **Max forward** and **Max reflected** power (amplifier): the sweep validator and the
  watchdog use them.

Each limit has three boxes: **dBm | dBW | W**. Type in the unit that the datasheet uses or that
you usually use. The other two boxes follow. The program never changes the box that you type
in. Some values cannot be a limit: a letter typed in error, zero or less in the W box, or more
than 1 MW in the dBm or dBW box (this is watts typed in the incorrect box). Such a value
changes nothing, and the program gives the reason beside the row. A blank box means that no
limit was entered. It never means zero. Trip messages and the setup screens give powers in
two units, for example 51.76 dBm (150 W).

> The program permits a physical run with these boxes blank. But Caffeinated EMC gives a clear
> warning in the readiness card. Set them before real RF.

## Probe server (LUMILOOP LSProbe)

Caffeinated EMC connects to a field probe on `tcp://` through the LUMILOOP TCP Server. The
screen of the probe has a **Probe server** block. **Check** asks the server (query-only) if
the server operates, if the laser is enabled and ready, and if the probe is ready to measure.
It also asks for the serial and the calibrated range of the probe. **Start server** starts
the server on this PC when the server does not run. **Laser on** / **Laser off** switch the
supply laser.

Laser on first asks you to confirm that the fibres are fully connected. Then it waits for
the laser to report that it is ready (about 6 s). It stops immediately if the safety turn-off
operates. **The laser is never switched by a run, a survey or a calibration**: only you switch
it, here. Switch the laser off before a person touches the probe. The program writes every
laser change to the diagnostic trace. The Test Run tab has a **Check probe** button that asks
the same question before you press Run.

## Transports

- `visa://GPIB0::20::INSTR` — GPIB (or LAN/USB) through any VISA installation.
- `tcp://host:port` — SCPI over TCP (LAN instruments, the LUMILOOP LSProbe server).
- `virtual://…` — the simulated bench (the SIM devices). There is one bench for each start of
  the program: a run, a survey or RF KILL leaves the bench in a state, and the next operation
  finds that state. Where it is important, the bench behaves as the rack does. The generator
  refuses a signal that an SML03 cannot make. The meter answers in the unit that was set.
  `virtual://tsrsp?termchar=lf` is the TS-RSP relay panel. The panel answers without EOI. Thus,
  without `?termchar=lf`, its reads time out as they do on the bus. `virtual://lsprobe` is the
  LUMILOOP probe. It answers NAN until it has a frequency and a ready laser.
- A VISA address can end in `?termchar=lf` for an instrument that answers without EOI. A bus
  scan tries it on a listener that stays silent, and records the address that answered.

## Quirks

The behaviour of a specific model is here as data, not code. The quirks are: settle time, read
dialects and units for each channel, init commands at connect time, `noIdn` for pre-488.2
units, and `timeoutMs`. `timeoutMs` is the maximum time for a query (default 2000). Increase
it for a meter that averages slowly at low level. Then the program does not read a slow answer
as a bus problem. Device packs set these values for you. It is rarely necessary to change them
manually."),

        new("The tabs", "Hardware Setups",
@"# Hardware Setups — the signal path

A **hardware setup** is a signal path with a name. It tells the program which generator, power
meter and field probe have each role. It also tells the program which meter channel is forward
and which is reflected. And it contains the corrections that change a meter reading into real
power.

## The picture

The top of the pane draws the setup as the Hardware Setup dialog of EMC32 does. It shows the
generator, switch, amplifier, switch and antenna. It shows the forward and reflected taps down
to the power meter, and the field probe across the chamber. It also shows the switch unit with
the exact bytes that the program will send to it. The program draws the picture again as you
edit, for saved and unsaved changes.

- A box is **physical**, **virtual**, **passive** (the antenna: a name, not a device),
  **not bound**, **not used** (for example, no reflected sensor) or a **problem**. The state is
  also a word on the box. The program writes every problem in full below the picture.
- Each box shows the data that is important for safety: the drive ceiling of the generator, the
  forward limit of the amplifier, the unit that the forward channel reads, the correction.
- The switch-unit strip shows the bytes that the program sends at run start, with RF off. **No
  bytes are shown beside a refusal**. The program refuses if a path is not defined, or if two
  paths set one relay to different positions. It also refuses if a physical panel would have
  to move a relay that no person verified. Then the strip becomes red and gives the reason.
- If you imported one rack as a setup for each band, there is a button for each band above
  the picture.

## Click the picture to change it

You can click every box and every switch symbol. The pointer becomes a hand and the part gets
an outline. A click opens the selections for that part:

- **Generator, amplifier, field probe, power meter, switch unit** — the profiles of that class,
  with a tick on the bound profile. Where it is a valid answer, the list has ""no amplifier"" /
  ""no probe"" / ""not routed"". **Add a … in Device List…** makes a new profile of that class
  and takes you to it.
- **Forward / reflected meter box** — the meter, and the **channel** (1–4, or ""not measured""
  on the reflected side).
- **Antenna** — a name for the report. Caffeinated EMC controls nothing there.
- **A switch symbol on a link** (or a link without a symbol on a routed rack) — the named paths
  of the unit, with a tick on the path of that link. The list also has **No switch on this
  link** and **Define a new path…**.

When you select an item, the program edits the same fields that the form below edits. The
picture and the form change immediately. **Save setup** keeps the change, as it did before. A
path that you put on a link manually stays on that link, whatever its name is. If no person
put a path on a link, the program uses the SOURCE-DESTINATION name convention of EMC32 to show
it. If the rules cannot find a link for a path, the path is in the list below the switch unit.
The program never removes it. The route that a run sends never depends on the position of a
path in the picture.

## The path editor — how the channels of the switch box are assigned

**Edit its paths and relays…** (on the switch-unit box, or from any link) opens the profile of
the unit. A **path** is a set of relay positions with a name. EMC32 calls it a PathCmd. Select
a path. Each relay of the map then has a position: **NC** or **1** (rest, bit clear), **NO** or
**2** (set), or **—** (this path does not change the relay). The line below the table shows
the EMC32 form (`K1_NC K2_NO`). It also shows the bytes that the program would send to the
panel from its init state. If Caffeinated EMC would refuse, the line gives the reason: the
program cannot find the relay in the map, or no person verified the relay on a physical unit.
The **Relay map** tab shows which register bit each relay is. The device pack fills in the map
from a capture of the vendor software. **Verified** means that a capture showed that the relay
moved. If you remove the tick, a physical unit refuses each path that moves the relay. **Save
to profile** writes the map to the device. The link that you came from gets the path that you
selected.

## Signal path — the switch unit routes the rack, not the last software

A rack with a switch unit stays on the path that the last software set. A full EMC32
80 MHz - 3 GHz run ends on the 1 - 3 GHz path. Thus the next low-band run sets RF on into an
amplifier that has no input, and the band measures no signal. (This lab lost a morning
because of that.)

Bind the **switch unit**. Make a list of the **paths** that this band uses, one on each line,
in the sequence in which the program sets them. Use the names of EMC32, for example
SMLnew-150W1000M3. An EMC32 import fills in the paths from the Device List. Then Caffeinated
EMC sets the route before the first point and at every band change. It always does this with
RF **proven** off first: it asks the generator, it does not assume. It logs every byte. The
relay map comes from the device pack of the switch unit. If the picture tells you that there
is no relay map, apply the device pack in Device List.

Keep the switch unit empty only for a rack that you connect manually with cables.

## Binding roles

Select the generator, the power meter and (for calibration) the field probe from your device
profiles. Set the forward and reflected channel numbers. The status line tells you when the
setup is fully bound and ready.

## Uncertainty budget — the figures behind ± dB on the record

Beside the field probe, bind the **uncertainty budget** for this signal path. A budget is a
JSON file. It is a list of the contributions to the uncertainty of the test level: probe
calibration, isotropy and linearity, power-sensor calibration and linearity, coupler,
mismatch, the forward power that the run holds, and repeatability. Each contribution has its
figure in dB, its source and its distribution. Caffeinated EMC combines them by
root-sum-square and expands the result with k = 2. Every report prints the table and the
result.

`uncertainty\radiated-field-example.uncertainty.json` beside the app is the template. Select it
in the box and press **Copy example to CaffeinatedData**. The copy keeps its id, thus this
setup continues to use it. The name of the copy ends in ""— lab copy"". Put the figures from
your certificates in the copy (**Open budgets folder**). Then press **Reload**. Until then,
the copy contains the figures of the example. If the program cannot read a budget file, or
if the file does not obey the rules, the program gives its name below the box and in the Event
Log. The plan gives a warning before a run, and the report gives no uncertainty from that
file. The program fills the ""forward power held"" line from the margin of the template at
run time. A physical setup without a budget gets a readiness warning. The report then gives
only the inputs that the software controls.

The example has the two stages of IEC 61000-4-3 Annex J. Some lines have the mark
`""Stage"": ""LevelSetting""`: the field probe, the power meter, the amplifier and the
levelling window at calibration. The program combines these lines into **U_CAL**. The test
stage then uses CAL as one line. The other lines of the test stage are the antenna and
absorber placement, the amplifier, the forward power held and the generator. A line can count
only when the test levels on forward power (`""AppliesWhen"": ""LevelledOnForwardPower""`, the
line of the power meter). Or a line can count only when the run replays the level
(`""LevelReplayed""`, the drift after the calibration). Caffeinated EMC selects the lines
that agree with how the run set its level. The report prints the two stages and gives the
names of the lines that did not count. A budget without level-setting lines is one stage, as
it was before.

## Bind the amplifier — this is where the limits come from

Select the **Amplifier** profile that is physically in this path. Its **Max forward** and
**Max reflected** limits become the limits of the watchdog for every run and calibration on
this setup. The plan compares the modulated peak with the rating of the amplifier. The line
below the box shows the limits that apply.

Limits belong to the amplifier *in the path*. A template can go from the 150 W amp to the 30 W
amp. Such a template loads the numbers of each amp when it goes into that band. With no
amplifier bound, there is no forward limit. The reflected trip then uses a 25 W default, and
the readiness card gives a warning about it. An EMC32 import brings in only the name of the
amplifier. Bind the amplifier here.

## Harmonics — the lab's check, recorded

Below the amplifier, **Harmonics verified** records the check that the lab did of the
harmonics of this path. It records the date, passed or failed, the result, the method of
measurement and the location of the evidence. ISO 11452-1 5.4 limits the harmonics to −12 dBc
up to the 5th harmonic (−6 dBc above 1 GHz), verified at calibration. IEC 61000-4-3 Annex D.3
is informative. It asks for 6 dB below the fundamental. Caffeinated EMC has no receiver to
measure harmonics. Thus it records the check and shows it. An ISO test on a path with no
recorded check gets a readiness warning. An IEC test gets a note. A failed check is a warning
for the two standards. Every report shows the verification of each setup.

## No reflected-power sensor? Set the reflected channel to 0

If this path has no sensor on a reverse coupler port, set **reflected channel to 0**. Then
Caffeinated EMC never queries the channel and records reflected power as 0. It tells you
clearly that the watchdog cannot see a mismatch on this path. Forward-power limits continue to
apply. The VSWR protection of the amplifier is then the protection against reflected power. Do
not keep a channel in the configuration if the channel has no cable: the run would stop on the
first failed read.

If the forward channel has a coupler correction and the reflected channel has none, the
readiness card gives a warning. A reflected reading from a coupler port would be ~60 dB too
low, and the reflected trip could never occur.

## Meter-path corrections — important

**A power-meter reading is not forward power.** The directional coupler is ~60 dB below the
line. Thus the meter reads the coupler *port*, not the line. The correction changes the
reading back to the power on the line:

- **Fwd correction** / **Refl correction**, dB (scalar): the nominal factor of the coupler,
  from its datasheet (for example 60).
- A **correction table** beside each (optional): the ripple that changes with frequency. It
  comes from an EMC32 import or from a JSON file that you write
  (`CaffeinatedData\Tables\*.corr.json`). Caffeinated EMC does not measure a correction table.

Set these values for each channel (forward and reflected). If they are incorrect, every power
in watts is incorrect by orders of magnitude. Thus the sweep validator refuses to run if a
named correction table is not found or does not cover the frequency range.

> An EMC32 import connects the correction of the forward channel where it finds one. The
> correction of the reflected channel stays empty, and the plan gives a warning about it.
> Compare the two corrections with the coupler datasheet and make sure that they agree."),

        new("The tabs", "Calibration",
@"# Calibrate — make your own cal table

Calibration is the most important part of 61000-4-3. Caffeinated EMC levels the field at each
frequency and records the drive and the power that were necessary. A later test can then play
the levels back.

## Running a calibration

Before RF, **Run Cal asks with a picture**. The picture shows the grid as the operator sees
it, with a ring around the position that you do now. It also shows the setup, the
frequencies, the level and the table name. OK sets RF on at the first frequency. Cancel runs
nothing. An incorrect probe position makes a calibration and every run made from it
unserviceable. Thus this is the one item that a calibration confirms with a drawing.

1. Select a hardware setup that has a **field probe bound**. Calibration is a closed loop, and
   a probe is necessary.
2. Select the **frequencies**: log steps (a range and a %), linear steps (a range and a step in
   MHz), or a **spot list**. A template band can list spot frequencies (IEC 60601-1-2 Table 9,
   the 1.8–5 GHz spots of CISPR 35). Such a band plays back only frequencies at which the
   table has a point. Thus calibrate exactly those frequencies. Select the template below the
   list. **Use its frequencies** then fills in every frequency of its bands bound to this setup.
3. Set the target field (V/m) and a name. Then press Run Cal.

At each frequency, Caffeinated EMC adjusts the generator until the probe reads the target
field. Then it records the generator level and the forward power. The IEC 61000-4-3 methods
have a saturation check. The ISO 11452-2, ISO 11451-2 and DO-160 presets do not. When the
method has one, the program then does the **saturation check** of IEC 61000-4-3 6.3.2 step 5.
It steps the drive **down** 5.1 dB and records how much the forward power decreased. Between
3.1 and 7.1 dB, the amplifier is sufficiently linear. Outside that window, the standard says
that the system is not suitable for tests at that frequency. The check never makes more power
than the level setting made. For an 80 % AM test with the carrier held, calibrate at
**1.8 × the test level** (18 V/m for a 10 V/m test). The check then proves that the amplifier
is linear from the carrier of the test up to its modulation peak.

If the check failed at one or more frequencies, the program saves the calibration only with a
**reason**. You give the reason when the calibration ends. The program records the reason in
the table with your name and the time, and quotes it in every run that uses the table.
Without a reason, the program saves nothing. The program refuses a template on such a table at
those frequencies.

## Uniform field area (IEC 61000-4-3)

Select a **method** in the METHOD box:

- A single point (one table, as before).
- Your own grid: rows × columns at a spacing, in the boxes below the METHOD box. The boxes
  start at the defaults of File → Settings. The program combines the grid by the IEC 61000-4-3
  rule. It labels the grid an IEC 61000-4-3 area only on a 0.5 m grid of at least 2 × 3 points.
  If not, the label is a **lab rule**. The label goes with the table into every report.
- One of the procedures of the standards that are shipped with Caffeinated EMC. These are the
  IEC 61000-4-3 16-point area and its five-point minimum area, the single reference point of
  ISO 11452-2, the four probes on a line of ISO 11451-2, and the probe at the EUT position of
  RTCA DO-160 §20.5.

A method is a small JSON file (`calmethods\` beside caffeinated.exe). It contains the probe
positions in centimetres and the uniformity rule. The uniformity rule gives the number of
positions that must be in a given window, and the +10 dB allowance and its share of
frequencies. It also tells if the weakest kept point, the mean of the probes or the one point
sets the power. The file also contains the level factor (1,8 for 80 % AM, 1 for
peak-conserving or unmodulated) and the amplifier check (the 5,1 dB step and the 3,1–7,1 dB
window). And it contains the time for which the result stays valid. The table records that
time. After its date, the readiness card refuses the table until you calibrate the area again.

To make a preset into a method of the lab, select it and press **Copy preset to
CaffeinatedData**. The copy replaces the preset in the box, its name ends in ""— lab copy"",
and the report gives its name. **Open folder** opens `CaffeinatedData\CalMethods`, where you
can edit the copy. **Reload** reads the files again. If the program cannot read a method file,
or if the file does not obey the rules, the program gives its name below the box and in the
Event Log. Run Cal refuses such a method until you correct its file.

With an area method, the cal table name becomes the name of the AREA. The program draws the
positions as the lab draws them. The antenna is at the upper left, with an arrowhead that
shows its direction. There are sight lines to the corners of the plane. There is one marker
for each position, with the number that the method gives it. A custom grid uses the
**numbering** setting (by default, P01 is at the top right and the numbers go to the left). A
shipped method uses its own numbering (the 16-point preset puts P01 at the bottom left). Hold
the pointer on a marker to see its row, column and distances.

**Click the position the probe is at**, then press **Run Cal**. The program calibrates that
position. The position becomes green with a tick, and the selection moves to the next position
that is not done. You can do the positions in any sequence, and you can do a position again.
Run Cal on a green cell asks first. **Discard selected** removes one position and keeps its
file in `CaffeinatedData\Tables\Deleted`.

When all N positions exist, **Combine & save** makes the table of the area. It uses the rule
of the standard as EMC32 applies it (the result was compared with the March 2026 chamber
calibration of the lab). At each frequency, the program puts the positions in sequence by the
forward power that is necessary for the target. It finds the weakest position that still
keeps at least 75 % of the positions within 0..+6 dB (in a five-point minimum area, all the
positions). The program brings that position to the target. The drive and the forward power
of that position become the values of the table. If no such set exists at a frequency, the
report **flags the frequency as non-uniform** and the table uses the weakest position. Thus
the table is complete, and the report tells you where the area is weak.

Beside the table, Caffeinated EMC writes `<area>.uniformity.csv` / `.json`. For each frequency,
these files contain the selected position, the number of positions that were inside, and the
field of every position in dB re target. The position tables stay in the store
(`<area> · P07`). Thus you can combine the area again or do a position again.

**Constant field or constant power.** The level setting of a method tells how the program
calibrates the positions (IEC 61000-4-3 6.3.2 and 6.3.3; the standard treats them as equivalent).
- **Constant field** levels the probe to the target at every position and records the power
  that was necessary.
- **Constant power** levels the first position that you calibrate to the target. Then every
  other position gets that same forward power at each frequency, levelled on the power meter.
  The program measures and records the field that this power makes there. The combination is
  the same for the two procedures: the program scales the power of each position by the field
  that it made. Every position of a constant-power area must have the same frequencies as the
  first position.

**Step size.** The largest step of a method (1 % of the preceding frequency for IEC 61000-4-3
8.4) is a limit for the log or linear sweep of the calibration. The program refuses a larger
step before RF. The program examines a linear step at its lowest frequency, where the step is
largest. A spot list is not a sweep: the program calibrates exactly the spots that a spot-list
test plays.

## What it refuses to do

- No field probe bound → it does not run (there is nothing to level against).
- The generator has no Max drive dBm → it does not set RF on without a ceiling.
- A point that it cannot get to becomes a logged **issue**, never an invented number.

## How it protects the amplifier

Calibration is the one mode where the software increases power by its own decision. Thus
there is a protection at every step:

- The program first sets modulation **off**: a calibration is CW, whatever the state of the
  generator was.
- The program sets the level **before** it sets RF on. Thus it never radiates a level that
  stayed from a different program or from the front panel.
- After every level change, the **watchdog reads forward and reflected power**. The loop
  monitors the field. The watchdog monitors the power. A probe can read low (incorrect
  position, incorrect axis, empty battery). Without the watchdog, the loop would then increase
  the drive without a limit. A trip stops the calibration, sets RF off, and keeps the points
  that were measured.
- The saturation check steps the drive down, never up. The level setting is the highest power
  that a calibration makes.

The saved table records the level at which the calibration was done. The table is hash-bound
to the setup that made it. A template can use it immediately. RF is off on every exit path.

> Do you have no field probe that operates? You can import a cal table from EMC32 (File →
> Import EMC32 folder) and run playback. But you cannot make or verify a table until a probe
> operates."),

        new("The tabs", "Test Templates",
@"# Test Templates — what to run

A **template** defines a test: target field, dwell, modulation, the operator positions, and
one or more **band segments**. Each band segment is a set of frequencies bound to a hardware
setup and a cal table. With segments, one test can go across amp/antenna boundaries (for
example a 150 W amp below 1 GHz and a 30 W amp above).

## New from a standard

**＋ New from a standard ▾** offers templates that the standards define. Each template was
compared with the copy of the text that the lab has:

- ISO 11452-2.
- IEC 60601-1-2 Table 4 (radiated, 3 or 10 V/m) and Table 9 (the fifteen proximity-field spot
  frequencies, each with its own pulse or FM and level).
- CISPR 35 Table 1 (80–1000 MHz swept, and the 1.8, 2.6, 3.5 and 5 GHz spots).
- IEC 60945 10.4 (10 V/m, AM at 400 Hz, a dwell and steps that agree with its sweep rate).
- IEC 61000-6-1 Table 1.

The **Source** box tells you the edition and clause that each number came from, and the report
prints it. Every such template starts **review-required** and unbound. Compare it with the
test plan (product standards let the test plan set the dwell and the faces). Bind each band,
and clear the flag. The bands are divided where this rack changes amplifier (1 GHz) and where
its range ends (3 GHz).

## Frequencies: log steps, linear steps or a spot list

Each band gets its frequencies in one of three ways. **Log steps** are a range and a %
(IEC 61000-4-3 permits a maximum of 1 %). **Linear steps** are a range and a step in MHz
(ISO 11452-1 Table 2 permits log or linear steps). **Spot frequencies** are a list in MHz, as
a product standard gives them. The line below the band tells you what the band will run and
the number of frequencies. A spot frequency must have a calibrated point at that frequency:
calibrate the list on the Calibrate tab.

## Standard and the rules it brings

If you give the name of a basic standard in **Standard**, the rules of that standard apply to
the template. The readiness card refuses a run that does not obey a rule. For **IEC
61000-4-3**: a dwell of at least 0.5 s (8.3) and steps of at most 1 % of the previous
frequency (8.4). There is also a warning when every position has the same polarisation (8.3
tests each side in the two polarisations). For **ISO 11452**: a dwell of at least 1 s (4.5)
and steps within ISO 11452-1 Table 2 (4.6). A product standard (IEC 60601-1-2, CISPR 35,
IEC 60945) sets its own frequencies, steps and dwell. Caffeinated EMC only makes sure that
they can run. For a documented deviation, give the name of the lab procedure in Standard. The
report prints it.

## Binding an imported template

Imported EMC32 templates are **review-required** when they come in. They cannot run until
you do these steps:

1. Bind each segment to a Caffeinated EMC hardware setup and a cal table.
2. Clear the review flag.

The readiness card (on Test Run) tells you each item that is not bound.

## Polarization

Each segment can have a separate **H cal table**. Positions that end in `/ H` use it. Other
positions use the main (V) table. The program **refuses** an H position on a band with no H
table. The level setting is done in each polarisation (IEC 61000-4-3 6.3.1, ISO 11452-2
8.3.2), and the drive of the V table does not make the H field. A band can also run **one
polarisation only** (the box beside its frequencies). The ISO 11452-2 template runs vertical
from 80 MHz and adds horizontal from 400 MHz, as 8.1 sets it.

## Modulation — the same 80 % AM, two readings

The **Modulation** row sets the test signal: **CW**, **AM** (depth and rate), **PM** (pulse:
on-time and period, or a rate and a duty cycle) or **FM** (deviation and rate). AM has a
selection that the standards give only in a definition:

- **Carrier held** (IEC 61000-4-3): the carrier stays at the calibrated level, and the
  modulation peak goes 5,1 dB above it. This is why a 61000-4-3 calibration is done at 1,8 ×
  the test level. Caffeinated EMC **refuses** a carrier-held AM test above E_L / 1,8 (6.3.1).
  The table must record the level at which it was set (E_L), and the maximum test level is
  E_L / 1,8. A uniform area can have positions set at 18 V/m and combined to a 10 V/m table.
  Such an area keeps E_L = 18, thus a 10 V/m AM test on it runs. Before a run, Caffeinated EMC
  also compares the +5,1 dB peak with the amplifier rating.
- **Peak-conserving** (ISO 11452-1 Annex C, ""constant peak test level""): the calibrated level
  *is* the peak. At every point, Caffeinated EMC verifies forward power CW at the calibrated
  level. Then it decreases the carrier 5,1 dB and switches AM on for the dwell. Calibrate at
  the test level (the factor of the ISO 11452-2 method is 1). No AM headroom is necessary.

**PM** gates the carrier at the calibrated level. ISO 11452-1:2015 defines it as 577 µs on in a
4 600 µs period (217 Hz, 12,5 %). This is the pattern that the OEM test plans use. The 2025
edition replaces it with a type 2 that is almost the same as radar (3 µs / 3 333 µs). It also
has a type 3 that is almost the same as digital mobile (500 µs / 1 000 µs). All three are
presets in the Modulation box of the segment. The on-time and period are numbers that you can
type.

PM must have a generator with a pulse modulator. The readiness card refuses a pulsed band
until the profile of the generator has the quirk `pulseModulator=true`. An R&S SML03 must
have option SML-B3. An SMR has the modulator, but it must have option SMR-B14 for the internal
pulse source. Make sure that `PULM:STAT?` answers before you set the quirk. Caffeinated EMC
controls the modulator as the R&S manuals document it (source and state under `PULM`, timing
under `PULSe`). A different make can override the commands with the `pulse…Command` quirks.

**Slow pulse and FM** are the signals of the product standards. IEC 60601-1-2 Table 9 pulses
at 18 Hz or 217 Hz with a 50 % square wave, and uses FM (±5 kHz, 1 kHz sine) at 450 MHz. Enter
a pulse as a rate and duty, or select the preset. The dwell must cover at least one full
period of the signal (56 ms at 18 Hz, a second for a 1 Hz on/off pulse). If not, the plan
refuses it. FM keeps the envelope constant, thus headroom is not necessary. FM must have a
generator with an FM modulator. This is standard on an R&S SML and is option SMR-B5 on an SMR.
Declare it with the quirk `fmModulator=true` after `FM:STAT?` answers. Then, when Caffeinated
EMC sets up the signal of a band, it switches FM off and reads it back. It does this at the
start and at every band change, whatever state a different program set.

Each **band segment** can have its own signal (the Modulation box on the segment card):
Template's, CW, one of the two AM types, PM or FM. Thus one ISO 11452-2 template runs AM to
800 MHz and pulse above it. And thus IEC 60601-1-2 Table 9 gives every row its own signal. The
Test Run header shows ""per band"" when a template does this. The session records the signal
that each point ran with, and the report shows it for each band.

## Level setting — substitution on forward power

**Level setting** selects how the program makes the level at each frequency. The default is
**Forward power — substitution**. IEC 61000-4-3 8.3 recommends it and ISO 11452-2 8.3.1
makes it mandatory. After the CW check at the calibrated drive, the program levels the
generator on the power meter. The target is the forward power that the calibration recorded
(scaled to the level of the band), inside a
0.2 dB window. The drive can move from the calibrated drive by the trip margin (+3 dB) at
most. It never goes above the ceiling of the generator. If a chain must have more, the chain
changed after the calibration. The loop does not follow it, and the point tells you. You see
`level.unreached` in the Event Log. You see **Degraded** when the final forward power is
farther from the target than the tolerance. Each point records the drive that was used.

**Generator level — replay** keeps the old behaviour (play the calibrated drive, then examine
the forward power). It is an intentional selection, and the report records it. Some cal tables
have a forward-power column that was calculated and not measured (EMC32 writes such a column
when its meter is not in the loop). Such a table gives no power to level to. Thus its bands
replay with a warning.

## Safety margins — tight by default, adjustable on purpose

Three dB margins keep a run near the values that the cal table gives for each point:

- **Trip at +3 dB** above the expected value: the field is too high by the same quantity. RF off.
- **Halt at -6 dB** below the expected value: the EUT does not get the field (a rack that is not
  routed, an amplifier in standby or with a fault, a disconnected cable). The program sets RF
  off and the run stops. If not, the run would sweep a band with no field and record EUT ok
  with no field. 6 dB is the uniformity window of the standard.
- **Degraded beyond +/-1 dB**: the point gets a flag, and the run continues.

**Caffeinated EMC never widens a margin by itself**, also when it can see a reason to do so.
You can change the margins for each template, inside fixed bounds (trip 1 - 10 dB, halt 3 -
20 dB, tolerance 0.2 - 10 dB). The program refuses a value outside the bounds. It never
changes such a value to the nearest bound. A template with wider margins tells you so on the
readiness card before RF, and in the log of every session that runs with it. **Reset to tight
defaults** sets the margins back to the defaults.

If a serviceable rack trips with an imported EMC32 cal, do not change the margin first: see
*Survey chain gain* under Test Run.

## EUT monitor channels

Add channels to monitor the EUT at every dwell: **ping**, **TCP**, **serial**, or **video**
(webcam ROIs, see Rehearse). Each channel has a policy: **LogOnly** (an observation) or
**FailPoint** (an EUT failure fails the point). See **EUT monitoring**.

## Threshold search

Enable it to let Caffeinated EMC find the susceptibility level. When a monitor reports an EUT
failure, the program decreases the level in steps until the EUT recovers. Then it records the
threshold. See **Threshold search**."),

        new("The tabs", "Test Run",
@"# Test Run — running and watching

This is the main screen. Select a template in the toolbar. Read the readiness card. Press **Run**.

## Where in the sweep

During a run, the **Now panel** replaces the readiness card. It shows the position and the
number of positions (""Face 1 / V (1 of 2)""), the band, and the point at this position with
its frequency. It also shows the operation that the runner does on the point: *RF off ·
setting*, *RF on · verifying forward power against the calibration (CW)*, *levelling*,
*dwelling · AM 80 % 1 kHz* with the dwell as a bar, *end reading and the EUT monitors*,
*recorded*. Below it, the panel shows the next item: the next frequency, or the position or
band that the program will ask the operator to set, with RF off. It also shows the time that
remains (calculated from the speed of the run until now) and the percentage of the run.

The picture beside the panel draws the bands on a log frequency line. The points done at this
position have a tick, and the point in progress has a mark. The picture also shows the
positions in run sequence, RF on or off with the stage and the dwell, and the status word of
the EUT monitors.

## While it runs

- **Live charts** plot forward power (and the other metrics that you select) vs frequency
  during the sweep. The points are green/amber/red by verdict.
- **Sweep Points** shows each measured point in a list.
- **Event Log** shows the events as they occur. Right-click to copy a line. Ctrl+C there also
  copies: it stops a run only outside the lists and text boxes.
- **Operator prompts** show at each position/segment boundary, with a picture. The picture
  shows the antenna with its polarisation (from the `/ V` or `/ H` of the position) and the
  band that it will radiate. It also shows the EUT with the name of the position on the face
  toward the antenna. The procedure of the lab tells you which side of the EUT that is.
  Caffeinated EMC draws the name and does not make a guess. RF is off while the prompt shows.
  OK continues. Stop run (or Esc, or the X) first asks ""Stop the run?"". Yes stops the run and
  keeps the completed points in the record.

## FIELD readout — the probe as a witness

When the hardware setup has a field probe bound, playback reads it at every point (CW, before
modulation). There is one witness for each run: the probe of the setup of the first band. The
program shows the reading beside forward power, with the difference from the target in dB. The
probe is a **witness**: it never controls the level and never changes a verdict. Playback
stays the substitution method. The program stores the reading with the point (CSV column
field_vm, a column in the report). You can show it on a chart as V/m or as dB relative to
the target.

- The unit selector (V/m, dBuV/m, dBV/m, W/m2, mW/cm2) changes only the values on the screen.
  Records are always V/m. The program keeps your selection.
- When there is no reading, the program shows **no reading**, never 0. A probe that is off or
  out of its calibrated range must not look the same as no field.
- A uniform-field calibration guarantees 0 to +6 dB over 75 % of its grid. Thus ONE probe
  position that reads 3 to 6 V/m for a 3 V/m target is correct, not an error.
- A witness that is not ready stops the run before RF. A run, a survey or a calibration never
  switches the laser of a laser-powered probe. You switch it, on its Device List screen (Probe
  server → Laser on). Switch the laser off before a person touches the probe.

## Survey chain gain — a measured expectation

An imported EMC32 cal usually contains **nominal** forward power: it was calculated from one
gain figure, not measured. A real chain changes by several dB around the nominal value (for
this lab: 51.5 to 59.9 dB, with a nominal 56). Thus a serviceable rack can trip the tight
+3 dB margin. The solution is a better expected value, not a wider margin.

**Survey gain** (toolbar, or Test menu) sweeps the frequencies of the selected template one
time, CW, at -30 dBm at the generator (less than half a watt). It records the real gain of
each setup. After that, the readiness card tells you that the program compares forward power
with the MEASURED reference. The expected value is the planned drive plus the measured gain.

- **It never changes a drive level.** Levels come from the calibration and only from it.
- The antenna radiates during a survey. Make sure that the chamber is closed and that no
  person is in it. Make sure that the amplifier is in Operate with its gain at the test
  position. The limits of the amplifier apply during the full survey.
- The forward reading must increase by at least 10 dB when RF comes on. A path with no signal
  does not read zero: the coupler correction adds 60 dB to its noise floor, and the result
  looks the same as gain. Thus a path that does not respond to RF stops the survey, and the
  survey writes **no** reference.
- A reference belongs to the setup exactly as it was during the survey. If you edit the
  setup, the program does not use the reference (the card tells you). Do the survey again.
  The reference also gets a flag after 30 days, because the gain control and the warm-up of
  an amplifier change the gain.
- For frequencies that were not in the survey, the program uses the figure of the cal, and
  the card gives their count. Do the survey with the template that you will run.

## Linearity check (Annex D) — testing below the level setting

IEC 61000-4-3 6.3.1 permits a test at a level that is not the level setting on one condition
only. The amplifier must be shown to be linear over the range that the test uses. The
saturation check of the calibration covers the 5.1 dB below E_L. Below that, the readiness
card refuses a test with a **replayed** generator level until one of these two conditions is
true:

- the test **levels on forward power** (the default for a table with measured forward power,
  the solution of Annex D.4.2.4), or
- a **linearity record** that passed for this setup covers the output range of the band.

**Test → Linearity check (Annex D)…** makes that record for the selected template. It operates
at the lowest, middle and highest frequency of each setup. It steps the generator in 1 dB
steps, CW. The steps start at the lowest carrier of the template minus the modulation trough
and go up to its modulation peak. It records the forward power. The maximum deviation of the
gain is ±1 dB (D.4.2.3). The antenna radiates up to test power during the check. The check
never goes above the peak of the test by more than one step. The limits of the amplifier apply
during the full check. The record is bound to the setup as it was measured, and it is in the
list below Tables. The program also keeps a failed record as evidence. A table with no
saturation check (every EMC32 import) covers nothing below its level. Thus a replayed test at
any level below it must have this record. And the program can only replay an EMC32 table with
calculated forward power.

## Pre-test check — is the system working before you test?

IEC 61000-4-3 8.3 tells you to verify before the test that the test system operates correctly.
One example is to measure the field at a point of the uniform field area. **Test → Pre-test
check…** does that for the selected template. Put the field probe at a point of the area,
with no EUT in position. At the first frequency of each band, CW at the test level, the
program sets the generator exactly as the test will set it. The probe then reads the field.

A reading from 3 dB below to 6 dB above the target passes (the area has a range of 0 to
+6 dB). A forward power that the test would accept also passes. The check is a short run with
its own record in Results, with a mark that it is a pre-test check. The program saves its
verdict beside the cal tables.

- **No check today** on a setup: an IEC 61000-4-3 test gets a readiness warning. Other tests
  get a note.
- **Today's latest check failed:** the program refuses tests on that setup until a check passes.
- **A passing check:** the readiness card and the record of the test give its name, with the
  time, the person who ran it and its readings.

The field probe must be bound to the setup for this check.

## Marking EUT events

Did you see something on the EUT? Type a note and press **Mark EUT event** (or **F8**). The
program writes the note into the record with the frequency and position at that time. Marks
are observations. They never change a verdict.

Did you see the EUT **fail**? **EUT failed** (or **Shift+F8**) gives the point in progress the verdict Fail at
test level, as a FailPoint monitor would. No threshold search follows. The search uses the monitors to find
recovery, and the monitors saw no failure. If you press it after the point got its verdict (during a search, or
while a position prompt shows), the program records a note with the frequency. The record of that point does
not change.

## Environmental conditions

Enter ambient °C and RH % in the toolbar. The program writes them into the session record.

## Stopping

- **Stop** (or **Ctrl+C**, anywhere but a text box) stops the run correctly (RF off, session saved).
- **RF KILL** is the software emergency stop. It is always in view and it always responds. The
  exit path of the run sends RF OFF (see *RF KILL and the watchdog* for timing and the hard stops).

## After a run

The program writes the session to `Results/<id>/` with the report, CSV, event log and (if a
monitor found a failure) evidence clips. Double-click the session in the Explorer to open the
report."),

        new("The tabs", "Rehearse (video monitoring)",
@"# Rehearse — set up webcam EUT monitoring

On the Rehearse tab, you point the camera and draw the regions that Caffeinated EMC monitors
during a test.

1. Select a camera by its name. As an alternative, select **demo**: a built-in synthetic
   scene for practice without hardware. The program reads the list when the tab first opens.
   **↻** reads the list again after you connect a camera. A name stays with the camera when
   you move the camera to a different USB port. A layout that was saved with a number still
   operates, and the tab tells you which camera has that number now.
2. Press **Start**. The live preview comes into view.
3. **Drag on the preview** to draw a region of interest (ROI). Each ROI becomes a card.

## ROI types

- **LED state** — monitors the on/off state of an indicator (learned brightness thresholds).
- **Motion** — monitors movement. **Still** mode fails on new motion. **Active** mode fails
  when expected motion (a fan, an animation) stops.
- **Display change** — compares a screen with a learned reference.

Each ROI learns ""normal"" for a few seconds, then gives verdicts. The cards show a live
verdict. The demo source has a **Simulate failure** button. Use it to see the verdicts change.

The program saves your ROI layout. A Video monitor channel uses this layout during a run. The
program writes evidence clips (video around each event) into the session folder for **Review**.

> The program never reads a camera fault as an EUT failure. It reports a dwell with no frames
> as Inconclusive, not Fail. It does the same for a camera that does not open when a run starts.

A run takes the camera from the preview. The preview stops. After the preview releases the
camera, the run opens the camera on its own thread."),

        new("The tabs", "Review (evidence clips)",
@"# Review — play back evidence clips

The Review tab shows every record (radiated and emissions) in a list, newest first.
Each record is one line: a glyph for the kind, the EUT or the template, the date, and a dot for
the verdict. Green is completed or PASS. Red is a failed EUT, a failed emission or a fault.
Amber is a run that ended early or that could not give a verdict. Faint is no verdict. The
verdict word, the operator and the folder name of the record are in the tooltip of the row and
in the detail pane. **Open report** (or a double-click) opens the report. **⋯** (or a
right-click on the row) gives Report…, Open folder, Verify, Add note… and Archive….

When a monitored run records video evidence, the program puts the clips in the session folder.
A record with clips shows them in a list below. The Playback pane plays them with a timeline
in which you can move to any frame (play/pause, frame slider). For a record without clips, the
pane tells you that there are none.

Use it to see exactly what the EUT did at the moment when a monitor found a failure. Clips are
usual MJPG .avi files in `Results/<session>/clips/`. They also open in any player."),

        // ── CONCEPTS ─────────────────────────────────────────────────────────
        new("Standards", "IEC 61000-4-3 in Caffeinated EMC",
@"# IEC 61000-4-3 — the uniform field area, replayed with the carrier held

1. **Calibrate** with the *IEC 61000-4-3 uniform field area, 16 points* method (or the
   five-point minimum area). Calibrate at **1,8 × the test level** (18 V/m for a 10 V/m test).
   The combiner applies the 75 % / 6 dB rule (every point, for the five-point area) with the
   +10 dB allowance up to 1 GHz. The program records the linearity check (−5,1 dB step,
   3,1–7,1 dB window) at every frequency.
2. **Template**: use standard *IEC 61000-4-3*, modulation **AM 80 % 1 kHz, carrier held** and
   1 % steps. Use the dwell that your product standard gives. Use one position for each face
   and polarisation (`Front / V`, `Front / H`, …). Bind each segment to the setup and the area
   table of the band.
3. **Run**: the plan compares the +5,1 dB modulation peak with the amplifier rating and with
   the measured headroom of the cal. Every point verifies forward power CW, then modulates for
   the dwell.

Some product standards use 61000-4-3 as their base (IEC 60601-1-2 Tables 4 and 9, CISPR 35,
IEC 60945, IEC 61000-6-1). They change the levels, spot frequencies and signals. **＋ New from
a standard** on the Test Templates tab makes each one with its own bands, levels and
modulation, and with the clause that they came from.

If the Standard of a template gives IEC 61000-4-3, the rules of that standard for dwell (at
least 0.5 s, 8.3) and step (at most 1 %, 8.4) apply to the template. The template gets a
warning when it tests one polarisation only (8.3)."),

        new("Standards", "ISO 11452-2 (automotive components) in Caffeinated EMC",
@"# ISO 11452-2 — one reference point, and the calibrated level is the peak

ISO 11452-2 (absorber-lined shielded enclosure) uses the same substitution method as
61000-4-3, with three differences. Caffeinated EMC has a setting for each difference.

## 1. Calibrate at one reference point, at the test level

Select the **ISO 11452-2 reference point** method in the Calibrate tab. It is a single probe
position. The phase centre is 150 ± 10 mm above the ground plane and 100 ± 10 mm in from its
front edge. Up to 1 GHz, it is in line with the centre of the 1 500 mm harness run. Above
1 GHz, it is in line with the DUT. The antenna is 1 000 ± 10 mm away, and the phase centre of
the antenna is 100 ± 10 mm high. Calibrate **CW without the DUT or harness**, at the test
level (the factor of the method is 1). Calibrate in each polarisation that the test plan
gives. Caffeinated EMC records the forward power for each frequency. The picture on the tab
shows the one point. There is no uniformity rule and no linearity step.

## 2. The test level is the modulated peak

ISO 11452-1 defines the severity level as the **peak** of the modulated signal (Annex C,
""constant peak test level""). Thus the AM of the template is **peak-conserving**. At every
point, Caffeinated EMC verifies forward power CW at the calibrated level. Then it decreases
the carrier 5,1 dB and switches 80 % 1 kHz AM on for the dwell. There is no 1,8 factor and no
AM headroom.

## 3. Pulse modulation, when the test plan asks for it

ISO 11452-1 lets the test plan set the modulation (§5.4: CW, 80 % AM, and pulse). The pulse is
577 µs / 4 600 µs in the 2015 edition. In the 2025 edition, it is a pattern almost the same
as radar (3 µs / 3 333 µs) and a 500 µs / 1 000 µs pattern. Plans that use ISO 11452-2 as
their base frequently run pulse above 800 MHz. If your plan does, give that band segment its
own signal with the Modulation box on its card. The generator must have a pulse modulator (an
SML03: option SML-B3; an SMR: option SMR-B14 for the internal source). Set the quirk
`pulseModulator=true` on the profile of the generator after `PULM:STAT?` answers on the unit.
If you do not, the readiness card refuses the band. It does not run the band CW.

## Doing it

**Test Templates → ＋ New from a standard ▾ → ISO 11452-2** makes a template with four bands:
80–400 MHz vertical only, 400–800 MHz, 800–1 000 MHz and 1–2 GHz. The bands are divided where
the horizontal polarisation starts and where pulse plans change the signal. All the bands are
AM 80 % 1 kHz peak-conserving, with 1 % steps and a 2 s dwell. The positions `DUT / V` and
`DUT / H` are already in the list. Enter the level of the test plan (for each band if it
changes) and the dwell. Bind each segment to the hardware setup of the band and to a cal
table made with the reference-point method. Put an H cal table on every segment that runs
horizontal. The readiness card gives the name of each item that is not there. The session and
the report record the signal that each band ran with."),

        new("Concepts", "Calibration & playback (substitution)",
@"# How a radiated test actually works

61000-4-3 uses the **substitution method**:

1. **Calibrate** (empty chamber): at each frequency, level the field to the target with a
   field probe. Record the forward power that was necessary. This is the **cal table**.
2. **Test** (EUT in position): play back that forward power for each frequency. A probe is not
   necessary, because the calibration found the power that gives the target field.

Caffeinated EMC does the two steps. Playback compares forward power with the expected value of
the cal and flags drift. The program does not measure the field during the test. For this
reason, the calibration must be reliable and current.

## Test level vs the level the cal was performed at

A cal table records the level at which it was done (for example 10 V/m). A template asks for a
test level. When they are different, Caffeinated EMC **scales**. A 3 V/m test with a 10 V/m cal
runs every generator level 10.46 dB lower, and the expected forward power is 9 % of the
recorded forward power. The readiness card tells you.

- **Down is allowed** over the range in which the amplifier is shown to be linear. That is the
  substitution method. For this reason, the standard tells you to calibrate at or above the
  test level. The saturation check covers its own step below the cal level. Below that, with
  the level replayed, the plan asks for a linearity record (see *Test Run*).
- **Up is refused.** A cal done at 10 V/m does not tell you if the amplifier is still linear
  at 18.
- **Unknown cal level** (a table that does not record a level): levels play back exactly as
  recorded. The card gives a warning, because the target of the template then has no effect on
  the drive. The program refuses AM with the carrier held (the default signal) on such a
  table: for IEC 61000-4-3 6.3.1, the level at which the table was set is necessary.

## At each point: verify CW, then modulate

The field is calibrated **CW**, but the test runs modulated: 80 % AM, or pulsed in the upper
bands of an ISO 11452-2 test. A power meter reads an AM carrier high (+1.2 dB on an averaging
sensor, more on a peak-responding diode). It reads a pulsed carrier low (12,5 % duty is
−9 dB). Thus you cannot compare a reading with modulation on with the cal. For this reason, at
every point Caffeinated EMC does these steps:

1. It switches modulation **off**, sets the frequency and level, and sets RF on.
2. It reads forward power and compares it with the expected value of the cal. **This** is the
   recorded measurement and the base of the verdict of the point.
3. With a **peak-conserving** signal (ISO 11452-1), it decreases the carrier by 20·log(1+m)
   (5,1 dB at 80 %). Thus the modulated peak is equal to the calibrated level.
4. It switches modulation **on** and dwells. Readings during the dwell go only to the limits.

> With the carrier held (IEC 61000-4-3), the modulation peak is ~+5.1 dB above the carrier.
> Before the run, Caffeinated EMC compares that peak with the rating of the amplifier. Thus
> clipping does not distort the field. Peak-conserving AM and pulse do not use such headroom:
> their peak is the carrier."),

        new("Concepts", "Meter-path corrections (the coupler)",
@"# Why a meter reading isn't power

The forward power meter reads a **directional coupler port**, ~60 dB below the main line. To
get real forward power, add the coupling factor of the coupler back:

`power at the line = meter reading × 10^((scalar dB + table dB at f) / 10)`

- The **scalar** is the nominal factor of the coupler (its datasheet number, for example 60 dB).
- The **table** is the small ripple that changes with frequency (a correction table).

Set the two values on the hardware setup, for each channel. This is mandatory for a real
bench. Without a coupler correction, every power in watts is incorrect by ~60 dB (a million
times). Thus the sweep validator refuses to run unless the named tables are there and cover
the range."),

        new("Concepts", "EUT monitoring channels",
@"# Watching the EUT

A monitor channel samples the EUT one time for each dwell and gives a verdict. The types are:

- **Ping** — the EUT answers ICMP until it stops: no reply in time is Fail. If a ping cannot
  be sent (a network or adapter problem), the channel reports Inconclusive, not Fail. A fault
  of the monitor is not proof of an EUT failure.
- **TCP** — a service port accepts connections until it stops.
- **Serial** — passive monitor (error-pattern regex, heartbeat pattern, silence timeout) or
  active poll (send a command, expect a reply).
- **Video** — webcam ROIs from the Rehearse tab. A camera fault is Inconclusive, never Fail.

## Policy

- **LogOnly** — the program records the verdict, but the verdict never changes the pass/fail
  of the point.
- **FailPoint** — an EUT failure fails that point.

The program logs a change of verdict one time (not for each point). Thus ""EUT dropped off at
213 MHz, back at 220"" is two lines, not a hundred. With **FailPoint**, each point that the
EUT fails also has its own line (`point.fail`), because that line changed the verdict of the
point."),

        new("Concepts", "Threshold search",
@"# Finding the susceptibility level

Enable threshold search on a template. Then, when a monitor reports an EUT failure at a point,
Caffeinated EMC automatically finds the level at which the EUT stops the failure:

1. It steps the generator level down (your step, default 1 dB) until the EUT recovers. Each
   step has a full dwell and a monitor sample.
2. It records the **threshold**: the recovery level, the distance below the target (dB), and
   the estimated field.
3. It sets the test level again and continues the sweep.

These rules keep the record true:

- If the monitors become **Inconclusive** during the search, the search stops without a number.
- If the EUT continues to fail at the **search floor**, the program records the floor as a
  bound, never an invented threshold.
- A **watchdog trip** during the search stops the search. The EUT ""recovered"" only because RF
  was removed, not because the level is below the threshold.

Thresholds show in the session report."),

        new("Concepts", "Sessions & records",
@"# What every run leaves behind

Each radiated run writes `Results/<session-id>/`. The folder contains:

- **report.html** — a summary that a person can read: metadata, verdicts, a chart, points,
  events, thresholds. Double-click a session in the Explorer to open it.
- **points.csv** — the measured data, with a fixed column contract (the Toolbox envelope uses
  it as its base).
- **events.log** — the timeline of the selected events.
- **session.json** — the full event-sourced record. It contains the software version and
  hash, the content hash of the hardware setup, and the manifest of instrument serials. It
  also contains the readiness warnings that the operator accepted at start (for 17025).
- **snapshot/** — the template, hardware setups, cal tables, device profiles (with limits),
  correction tables, gain references and uncertainty budgets, exactly as the run used them.
  Each is one JSON file. The snapshot also has the calibration method with which each cal
  table was made and, for a uniform-field table, its uniformity report. You can repeat the
  record without the live CaffeinatedData. When the program builds a run again after a crash,
  it also builds its snapshot.
- **manifest.sha256** — the SHA-256 of every file, written last. `caffeinated-selftest --verify
  <folder>` calculates the hashes of the folder again (with no folder: every record under
  Results). It gives the name of each file that was changed, is not found or was added later.
  This is evidence, not protection. Keep the hash of the manifest in the lab records.
- **notes.log** — notes added after the run (right-click the session in the Explorer → *Add
  note to record…*). The program appends each note with your name and the time, and never
  edits a note. Each note adds a new numbered report, **report-amendment-01.html**, 02 and so
  on, that tells what it amends. The report that was issued at close stays exactly as it was
  (17025 7.5.2: the program keeps the original file and the amended file). The Explorer opens
  the newest report. The audit log records each one.
- **clips/** — evidence video, if a video monitor found a failure.

## What was tested, and how the EUT did

- **Test details…** (on the toolbar of each window) contains the data that IEC 61000-4-3 clause 10
  and ISO 11452-1 6.1 / 6.5 ask for in the report. These are the job or test plan and the EUT (name,
  model, serial). They are also the operating mode and supply, the performance criterion and the
  level that the requestor defined, and the chamber. Then there are the associated equipment,
  how the EUT was monitored, and its position in the field area and its grounding. Last are the
  special conditions (cabling, shielding) and all deviations. The program copies **Setup photos**
  into the record when the record closes, and shows them in the report. The details go into
  every record until you change them, because one EUT usually runs several templates. If no EUT
  has a name, the readiness card tells you, and the record tells that the EUT was not recorded.
- The **Deviations** section of the report gives your statement first. Then it gives the items
  that Caffeinated EMC can see: wider margins, a replayed level, a cal table used although it has
  saturation-check failures, a cal table recorded on a different setup, the relaxed uniformity
  window.
- **When a run ends**, with RF already off, Caffeinated EMC asks how the EUT did at each position.
  It asks before the record closes. You give the class on the scale of the test, if that class
  agrees with the criterion, and the reason. IEC 61000-4-3 and product-standard tests use a to d
  of clause 9. ISO 11452 tests use the five classes A to E of ISO 11452-1 Annex A. **Later**
  closes the record without this data. Add the data later as a note.
- The report shows each **position** with its band, polarisation, antenna and distance. The
  antenna is the antenna element of the setup. The distance is the **Antenna distance** of the
  setup.
- **Review record…** on the right-click menu of a session records that a person examined the
  data. It records the name in the Operator box, the date and an optional comment. As a note
  does, it adds a numbered report amendment and an audit line. Until then, the report shows
  *not yet reviewed*.
- Each instrument in Device List can have its **calibration due** date and certificate. A run
  that uses an instrument after its due date gets a readiness warning, and the record prints
  the date.

## On the scope of accreditation, or not

Every report has an **Accreditation** line. Put the scope of the lab in
`CaffeinatedData\scope.json`. To do this, copy `scope\example.scope.json` from beside
caffeinated.exe and fill it in from the certificate: the body, the certificate number, the
expiry date, and each method with its frequency range and maximum level. Then the line tells
that the test is **within the scope** (with the method, range and level), or that it is **NOT
covered**, with the reason. The reasons are: a method that the scope does not name (ISO
11452-2 on a scope that lists ISO 11452-1), a frequency outside its range, a level above its
maximum, or a scope after its expiry. The readiness card shows the same words before the run.
Without the file, the line tells that the record makes no statement about accreditation.
Caffeinated EMC never decides if a customer report can have an accreditation mark. That is
the rule of the lab. The program records the facts that are necessary for the rule.

The operator on the record is the operator that is selected in the **station bar** (top right
of each window). The list comes from File → Settings, and the program also accepts
a name that you type. The program records the Windows account beside the operator.
**Test → Verify records…** calculates the hashes of every session folder in Results again and
compares them with the manifest and the audit log. *Verify record* on a session does one
folder. To verify archived records, use
`caffeinated-selftest --verify CaffeinatedData\Archive`.

## Changes to the lab's data

The program appends a line to `CaffeinatedData\audit.log` for every save or delete of a device
profile, hardware setup, template (also ""Mark reviewed""), cal table or
gain reference. It also appends a line for every file that these operations write: an EMC32
import (of the app or of `caffeinated-import`), Help → Load the simulated bench, and a save of
a calibration method or an uncertainty budget. It does the same for the uniformity report of
a uniform field area, the regions of the Rehearse tab and the Records settings.

The line contains the time (UTC), the person (Windows user@machine), the operation, the item,
the hash of the file before and after, and a note. The note of a template save tells if the
margins of the template are tight or wider. The note of a cal-table save gives the number of
points, the level and the probe. Caffeinated EMC only appends to this file. When you close a
session (or add a note to a session), the program also logs the hash of its manifest. Thus a
folder that was edited together with its manifest still shows when you verify it. Together
with the manifest of each session, this is the traceability of amendments that 17025 7.5.2
asks for.

## Records are archived, never deleted

Right-click a session → **Archive session…** moves its folder, complete and unchanged, to
`CaffeinatedData\Archive\<id>`. It logs the move with the hash of the record. The record goes
out of the Results list. The program deletes nothing, and you can still verify the record
(`caffeinated-selftest --verify CaffeinatedData\Archive`). If you move the folder back into
Results, the record is in the list again. If a run ends in a crash, the program builds it
again from its journal at the next start and logs it as `session.recovered`. The program never
writes again a record that was already written.

## The anchor folder — the copy that is not on this PC

File → Settings → *Records* gives a folder outside the bench PC. This is a network share that
the lab controls. The best configuration is append-only for the bench account. When a session
closes or when you add a note, Caffeinated EMC appends the manifest hash of the record to
`<session>.anchor` in that folder. Verification (in the app and with `caffeinated-selftest
--verify`) compares the record with the anchor. It also compares the chain of hashes of the
anchor with the chain of the audit log. To change a record or its audit history, a person
would then also have to change the share, from a different account, in a different place.
Verification also shows the anchored records that are not in Results and not in Archive. A
share that is not available does not stop a run. The failure goes in the event log and the
audit log, and verification reports it.

What the anchor does **not** do: it prevents nothing. It proves nothing about a run that was
falsified before it closed. And it protects nothing if the bench account can write the share
again. Make the share write-once or append-only for that account. The full statement is in
`docs/records-and-auditability.md`.

## Which build made it

The first line of the report gives the build. A version such as `0.2.0-dev+hash` (a
pre-release) or a version that ends in `.dirty` (uncommitted changes at build time) has an
**unreleased build** banner. The readiness card tells you the same before you run. Such a
build is satisfactory for bench work. But for an accredited record, a tagged release built
from a clean tree is necessary (`build\publish.ps1 -Zip` from the tag; the SHA-256 of the zip
goes in the equipment record).

## Crash safety

During a run, the program writes every event and point to a journal as it occurs. If
Caffeinated EMC or the PC stops during a sweep, the next start builds the session again from
that journal. At most, you lose the point that was in progress.

## Where the data folder is

The status bar shows it. Caffeinated EMC looks in this sequence:

1. The folder in the `CAFFEINATED_DATA` environment variable, used as it is given. If Caffeinated
   EMC cannot write there, it tells you and stops. It never selects a different folder without
   a message.
2. `CaffeinatedData` beside `caffeinated.exe`, when this Windows account can write to it.
3. `%LOCALAPPDATA%\CaffeinatedEMC\CaffeinatedData`, when the account cannot write there: an
   installation under Program Files, a read-only share. The status bar shows **(fallback)** and
   its tooltip gives the reason. Caffeinated EMC tells you one time. It is possible that the
   folder beside `caffeinated.exe` contains the data of a lab and the program cannot write to
   it. Then the program tells you at every start and `caffeinated-selftest` fails: the program
   does not show those records and adds nothing new to them.

The per-user folder belongs to one Windows account. For a lab, set `CAFFEINATED_DATA` to a
folder that every account and every version shares.

## One Caffeinated EMC per data folder

Only one Caffeinated EMC, or one `caffeinated-import`, can write to a data folder at one time.
A second window on the same folder tells you who has the folder open, and then closes. Two
programs would overwrite the saves of each other. And the second program would build the run
in progress of the first program again as a crashed run. The lock is
`CaffeinatedData\caffeinated.lock`, which the program keeps open while Caffeinated EMC runs.
Windows releases it when Caffeinated EMC stops, also in a crash. Thus a file that stays there
never prevents your access. `caffeinated-selftest` only reads and can run beside Caffeinated
EMC. But then it connects to no instrument (the bus has one owner), and it tells you so. An
update that starts the new version waits until the old window closes."),

        new("Concepts", "The diagnostic trace",
@"# The bench flight recorder

Together with the event log of selected events, every start of the program writes a **raw
trace** to `CaffeinatedData\diagnostics\session-<timestamp>.txt`. The trace contains every SCPI
command and reply with timing, and every transport open/close. It also contains all
run/cal/scan/watchdog events on one timeline.

Open it from **File → Open diagnostic trace**.

Sometimes an instrument does something that you did not expect: it refuses a command or
gives an unusual value. Then this file shows exactly what was sent and received, and how long
it took. Get this file first (and send it back) when you find the cause of a bench problem.
The program writes it to disk line by line, thus it is complete after a crash."),

        // ── SAFETY ───────────────────────────────────────────────────────────
        new("Safety", "RF KILL and the watchdog",
@"# The safety layer

## RF KILL

RF KILL is always in view in the toolbar (and the Test menu). It is also in the RF row of the
station bar while RF can be on.

One press of RF KILL does two things. First, it sends **RF OFF** directly to the generator,
before the run does. It waits only until the command that is already on the bus is complete
(at most one query timeout and a second, 3 s by default). It never waits for a dwell or a
retry. Second, it stops the run. The exit path of the run then reads the RF state back and
parks the level. After that press, the generator connection refuses to switch RF on again.
Thus a run that did not see the stop cannot set RF on for its next point. The Event Log shows
`rf.kill.sent`.

> RF KILL is the *software* stop, and software can fail: the PC can stop responding, a driver
> can lock, Windows can restart. **What protects people is a hardware interlock** that removes
> RF when the chamber door opens, whatever Caffeinated EMC does. The RF key of the generator,
> the standby of the amplifier and the chamber interlock are the hard stops. Use them each
> time that Caffeinated EMC tells you that it could not confirm RF OFF.

## The watchdog

The watchdog is an independent monitor. The runner gives it every reading. It **cannot be
disabled by a template**. Its limits come from the amplifier bound into the hardware setup
(see *Hardware Setups*). Five conditions trip it. Each condition sets RF off **at the moment of the
trip**, on the thread that read the value. This occurs before the program writes the trip to
the record and before it reads the error queue. The trip latches:

- **Reflected power** above the limit of the amplifier (with a warning band below it).
- **Forward power above the amplifier's rating.** The drive ceiling of the generator cannot
  see a manual gain control that is set higher than it was on the day of the cal. The forward
  reading can.
- **Forward power more than 3 dB above what the cal expects** at that point. The field is too
  high by the same quantity, whatever the ratings permit. The usual causes are these. The
  amplifier gain is not where it was during calibration. Or the incorrect amplifier or path is
  connected. Or the cal point was recorded with the amplifier in compression, and the program
  now plays it back lower.

- **Forward power more than 6 dB below what the cal expects.** There is no danger, and that is
  the problem. The EUT does not get the field, and a sweep that continues would record EUT ok
  with no field. First examine the signal path. Hardware Setups shows the path that the switch
  unit is set to. A rack that stayed on the other band measures exactly as this. Then examine
  the amplifier (Operate, fault lamp, gain). Then examine the cables and the forward coupler
  port.
- **A reading that is not a power** (not a number, or a watt or more below zero): the program
  cannot apply the limits, thus RF goes off. The usual cause is that the unit of the meter
  does not agree with its device profile. Before every run, with RF off, Caffeinated EMC also
  compares the unit with the noise floor.

The +3 and -6 dB figures are the **safety margins** of the template: tight by default, adjustable
per template inside fixed bounds, never moved by the software (see *Test Templates*). A power
that is a small quantity low is only a drift: the point gets the mark Degraded and the run
continues.

There is **no automatic resume** after a trip. A person finds the cause before anything
continues.

## RF off, always — and the level parked

The program sets RF off at every position/segment boundary where a person touches the
equipment. It also sets RF off on every exit path of a run, survey or calibration: normal
completion, cancellation, watchdog trip, bus fault, and any error that was not planned
(outcome **error**, with the exception and the frequency in the log). Then Caffeinated EMC
**reads the RF state back** from the generator (`OUTP?`). If the generator still reports on,
the program sends RF OFF one more time and reads again. The log tells you the result:
`rf.off.verified`, `rf.off.unverified` (a generator that cannot report its state) or
`rf.state.unknown`. `rf.state.unknown` means that the generator did not answer, or still
reports on. Then the program sends nothing more: use the front panel.

When RF off is confirmed, or sent to a generator that cannot report it, the program **parks
the level at -60 dBm** (`rf.parked` in the log). RF off only would keep the last planned level
on the front panel, and a hand on the RF key would then radiate that level.

The switch unit moves relays only with that proof: RF off, sent and read back, at that
moment. And if the operator answers Stop run on a prompt (""rotate the antenna""), the run stops
there, before RF.

## The generator's signal, checked before RF

A different program (EMC32, a front-panel user, a process that was stopped) can leave the
generator with pulse modulation on or on external AM. Before it sets RF on, Caffeinated EMC sets
the AM source to internal. It switches pulse modulation off on each generator that has a pulse
modulator. It reads the two states back (`AM:STAT?`, `PULM:STAT?`). A state that it did not
ask for stops the run before RF. A calibration always starts from CW.

**RF KILL is always live.** During a run, it cancels the run. With no run in progress, it
goes to every generator that the bands of the selected template use (every generator in the
Device List when no template is selected). It sends RF OFF, reads it back and parks the level.
For each generator, the status line shows only what was confirmed: ""RF off, level parked"",
""level NOT parked"", or ""RF state NOT confirmed"". For the last one, use the front panel. RF
KILL refuses only while EMC32 runs (never two controllers on one bus). Then use the front
panel.

If Caffeinated EMC fails on a background thread, it sends RF OFF before it closes and writes
`caffeinated-crash.log`. If you close Caffeinated EMC during a run or calibration,
the program asks first. Then it stops the run (RF OFF), and it closes only after the run is
complete.

## Bus faults

If an instrument stops its answers, Caffeinated EMC does not stop responding and does not
make a guess. It sends a **device clear** (this discards a late reply that is out of
sequence) and tries again **once**. If that is successful, the run continues and the event log
records `bus.recovered`. If it is not, the run stops with outcome **bus-fault**. The program
saves every point that was measured until then. It does not record the point in progress. It
sends RF OFF, and a dialog tells you what occurred.

If the generator is the instrument that stopped its answers, Caffeinated EMC cannot confirm RF
OFF. The dialog tells you this and tells you to switch RF off at the front panel. Do exactly
that."),

        new("Safety", "Safety limits & what Caffeinated EMC refuses",
@"# Guardrails

## Safety limits (you set these)

On each device profile:

- Generator **Max drive dBm** — the program refuses commands above it with a safety error.
- Amplifier **Max forward power W** — the sweep validator compares the modulated peak with it
  (and with the rating of every path element).
- Amplifier **Max reflected power W** — the trip level of the watchdog.

If a physical run does not have these limits, the readiness card gives a clear warning. Set
them from datasheets before real RF.

## What the validator refuses (before any RF)

- A template that is still review-required, or that has unbound segments.
- A cal table that does not cover the swept range (**no extrapolation, ever**).
- A named meter-path correction that is not loaded or does not cover the range.
- A modulated peak that is more than the amplifier rating or the rating of a path element.
- A safety margin outside its permitted range (refused, never changed to the nearest bound),
  or a tolerance wider than the trip or the halt.
- A routed setup with one of these problems: its switch unit is not found, has no relay map,
  or does not define a named path. Or it must set one relay to two positions. Or, on a
  physical panel, it would move a relay that no person verified.
- Segments of one template that are routed through different switch units.
- A level, a forward power of a cal point, a dwell or a step that is zero, negative or not a
  number. A template with no positions. A plan with no points.
- A template that gives IEC 61000-4-3 or ISO 11452 with a dwell or steps that its standard
  does not permit (IEC 8.3 / 8.4, ISO 11452-1 4.5 / Table 2).
- A pulsed or FM band on a generator that does not declare the modulator (`pulseModulator` /
  `fmModulator`), and a dwell shorter than one cycle of the signal of the band.
- Carrier-held AM above E_L / 1,8, or on a table that does not record its level (IEC 61000-4-3
  6.3.1). Also a cal table with a saturation check that failed at the frequencies of the
  band, unless the table was saved with a recorded reason (6.3.2 step 5).
- A cal table after the validity period of its method. Also a replayed test below the range
  that the saturation check covers, without a linearity record for the setup.

## EMC32 coexistence

Caffeinated EMC refuses to start a physical run or a bus scan while an EMC32 process runs.
Close EMC32 first. Two GPIB controllers on one bus are a known cause of failure
on this shared PC."),

        // ── BENCH TOOLS ──────────────────────────────────────────────────────
        new("Bench tools", "Pre-flight: caffeinated-selftest & scanning",
@"# Before you test

## caffeinated-selftest

This is a read-only confidence check that is shipped adjacent to `caffeinated.exe`. Run it
before a session. It parses your data and makes sure that every setup binds. It makes a plan
from each cleared template without a run. It queries each instrument (identity, and it
empties old errors from the error queue). Exit code 0 = all good. It never sets RF on. While
Caffeinated EMC has the data folder open, or while EMC32 runs, it connects to no instrument and
gives the reason. `--offline` does the same intentionally (for a copy of the data of a lab
that you examine in a different place).

## Scan for instruments (Devices menu)

This is a read-only bus discovery. It finds the VISA resources and identifies each one (it
tries `*IDN?`, then the legacy `ID?`/`OI` for pre-488.2 units). It compares them with your
profiles. Then you can make profiles with a **device pack** applied. It refuses to scan a live
bus while EMC32 runs. **Probe deeper** tries selected read-only dialect queries to suggest a
class.

Device packs supply the personality of an instrument (dialects, init commands, units) as
shipped data. This is the same knowledge that EMC32 keeps in its driver files. Safety limits
are never in a pack. You always set them.

## Records: verify and validate

- `caffeinated-selftest --verify <folder>` calculates the hashes of one session folder again
  and compares them with its `manifest.sha256`. With no folder, it does every record under
  `CaffeinatedData\Results`. It gives the name of each file that was changed, is not found or
  was added later. Exit code 0 = every record with a manifest verified.
- `caffeinated-selftest --validate` runs the **validation record**. This is a fixed set of
  checks with expected values that a person can calculate manually. The checks are the RF
  arithmetic, the calibration and playback of the virtual bench, the ISO 11452-1 constant-peak
  sequence, the watchdog trips and the refusals. They are also an IEC 61000-4-3 uniformity
  example, the shipped presets and the session manifest. It writes
  `CaffeinatedData\Validation\validation-<version>-<stamp>.txt`. Run it for every release and
  file the output with the SHA-256 of the release. That is the software validation evidence
  that ISO/IEC 17025 7.11.2 asks for. It also tells you if the build is a release (tagged,
  clean tree)."),

        new("Bench tools", "Field probes: probecheck & lsprobe",
@"# Getting a field probe talking

A field probe that operates makes calibration and closed-loop leveling possible on real
hardware. There are two paths and two small bench tools. The two tools are zero-install. Each
tool is in its own folder beside the source and is built with its `build.cmd` (see
`docs/bench-tools.md`).

## LUMILOOP LSProbe — lsprobe (the clean path)

The LUMILOOP is SCPI over TCP (the LSProbe TCP Server), thus there is no driver DLL. With the
server in operation, use this command:

`lsprobe <host> <port>`

It connects, reads the identity, and tries possible field queries (it flags each query that
gives a number). Then it gives you a live SCPI prompt to try commands from the LSProbe manual.
Caffeinated EMC does not use any of that. The *LUMILOOP LSProbe* device pack (`tcp://`
transport, `:MEAS:MAG?`) and the **Probe server** block of the Device List are sufficient for
the probe. Use lsprobe to look at the answers of the server.

## HI-6005 — caffeinated-probe (the bridge)

Caffeinated EMC connects to the HI-6005 through the ETS-Lindgren vendor SDK (`ETSProbe.dll`).
The SDK is 32-bit and cannot load into Caffeinated EMC. `caffeinated-probe` is a small bridge.
It loads the SDK, opens the probe on its COM port and serves it as SCPI over TCP:

`caffeinated-probe COM2 10001`

Then, in Device List, make a Field Probe profile. Use **Apply pack** → *ETS-Lindgren HI-6005*.
Set the transport to `tcp://localhost:10001`, and Save. Let caffeinated-probe run for the full
session. `caffeinated-probe --sim 10001` serves a constant demo field with no hardware. Thus
you can bind and test the profile first. If caffeinated-probe closes during a session, the
next read connects again one time (the bus recovery sequence). If the bridge does not come
back, you get a clear bus fault.

`probecheck` (also in its own folder) is the low-level tool that confirmed the SDK binding.
It is not usually necessary."),

        // ── TROUBLESHOOTING ──────────────────────────────────────────────────
        new("Troubleshooting", "The readiness card says 'Not ready'",
@"# Reading a 'Not ready' card

The card shows every problem in a list. These are the usual problems and their solutions:

- **Template is review-required** — clear the review flag in Test Templates (after you bind
  its segments).
- **Segment: hardware setup / cal table not found** — bind the segment to a setup and a cal
  that exist, in Test Templates.
- **Setup: no generator/power meter bound** — bind the roles in Hardware Setups.
- **Correction table '…' is not loaded / doesn't cover the range** — the setup gives the name
  of a meter-path correction that is not imported, or that does not cover the segment. Import
  the correction or correct the setup.
- **Cal table doesn't cover … MHz** — the swept range goes farther than the calibration. Make
  the segment narrower or calibrate again. Caffeinated EMC never extrapolates a cal.
- **Modulated peak exceeds amplifier / path rating** — the target power at the 80 % AM peak is
  more than the amp or a coupler/cable can accept. Decrease the level or examine the ratings.

Warnings (⚠) do not prevent a run, but read each one. Examples are a cal that is older than
a year and has a method that sets no validity, a setup-hash mismatch, or a safety limit that
is absent. A cal after the validity of its method is not a warning: the program refuses it."),

        new("Troubleshooting", "Instrument problems",
@"# When an instrument misbehaves

**First step: open the diagnostic trace** (File → Open diagnostic trace). It shows the exact
command that was sent, the exact reply, and the timing. Usually the answer is there.

- **An instrument won't identify / the scan shows it silent** — it is possible that it answers
  without EOI. The TS-RSP does: the scan tries again with `?termchar=lf`, and its pack
  examines the reply with `expectIdn`. It is also possible that it is pre-488.2 and answers
  only a legacy `ID?` (the scan then sets `noIdn`). If not, make its profile manually with the
  correct address.
- **A power-meter channel returns a wrong or stale value** — examine its read-dialect and unit
  quirks. Some meters keep an old value after they refuse a query. The guard layer of
  Caffeinated EMC compares every read with the error queue. Thus an incorrect dialect shows as
  a clear error in the trace.
- **The generator logs 'Output unleveled'** — the program shows it for each point from the
  error queue of the generator. Examine the path/level. It can mean that the amp does not
  supply power.
- **The run ended 'halted-generator-refused'** (`gen.rejected` in the log) — the generator
  refused a FREQ, POW or modulation setting (a negative SCPI code such as -222 Data out of
  range). The program recorded the point as Inconclusive, and RF was never on for it. The
  range or options of the generator do not cover what the template asks for. Compare the band
  and ceiling of the profile in Device List with the unit. Also examine the levels of the
  template.
- **The plan says the calibration FAILED between two points** — the cal table records the
  frequencies at which it could not get the level. Interpolation never goes across a span that
  contains such a frequency. A level calculated from the adjacent points would tell that the
  chain could make a field that it could not make. Calibrate those frequencies again, or keep
  the test away from them.
- **A run refuses to start: 'EMC32 is running'** — close EMC32. The bus lockout protects you.
- **`bus.retry` / `bus.recovered` in the event log** — an instrument did not send a reply, and
  a device clear made it answer again. One such event is not important. A pattern of events
  means an unreliable cable, a GPIB address that is almost unserviceable, or a query for which
  a longer `timeoutMs` quirk is necessary.
- **The run stopped with outcome 'bus-fault'** — the instrument that the dialog names did not
  answer, also after a device clear and a retry. Examine its power, cable and address. The
  trace shows the last exchange. The points before the fault are saved. To set the power off
  and on again usually corrects an instrument that fully stopped.
- **A caffeinated-probe/LUMILOOP probe faults** — make sure that the bridge/server still runs
  on that port."),

        new("Troubleshooting", "FAQ",
@"# Frequently asked

**Can I cause damage if I press Run?**
The validator refuses unsafe plans before any RF. The watchdog trips on faults. RF KILL is
always available. Set the safety limits. Then these protections do their function.

**Where is my session?**
It is in `Results/<session-id>/` in your data folder (File → Open data folder). Double-click
the session in the Explorer to open its report.

**I imported EMC32 and there are hundreds of templates.**
Use the Explorer filter box to find a template by name. Imported templates are
review-required until you bind and clear them.

**I imported the same EMC32 folder again. Did it undo my edits?**
No. An import never overwrites a file that is already in Caffeinated EMC. A template that you
bound, a cal table that you corrected or a setup that you edited stays exactly as it is. The
import log gives the name of each file that it kept. The one exception is the named paths of a
switch unit: the import gets them again from the Device List of EMC32. It does not change the
other parts of that device profile. To get a new copy of an item, rename or remove the item
that exists and import again. The import also refuses a cal table with no measured row and
tells you in the log. It counts the rows that it did not import.

**Is the field probe necessary for a playback test?**
No. Playback uses a stored cal table. A probe is necessary to *create* or *verify* a
calibration, and for closed-loop leveling.

**What is the difference between the event log and the diagnostic trace?**
The event log (one for each session) contains selected events: prompts, verdicts, watchdog
events. The diagnostic trace (one for each start of the program) is the full raw data: every
command and reply on the bus, with timing.

**Can the changes of two persons conflict?**
The data is one file for each object, with atomic writes. For an experiment, duplicate a
template/setup/device (Explorer right-click). Do not edit a shared one."),

        new("Troubleshooting", "Glossary",
@"# Glossary

- **Band segment** — a frequency range in a template, bound to one hardware setup and cal
  table. One test can have several (across amp/antenna boundaries).
- **Cal table** — the generator level and the forward power, for each frequency, that make
  the target field. It is the input to playback.
- **Content hash** — a fingerprint of a hardware setup. A cal table is bound to the hash of
  the setup that made it. Thus a changed setup gets a flag.
- **Device pack** — the personality of an instrument (dialects, init commands, units) as
  shipped data. It is applied when you make a profile.
- **Dwell** — the time for which RF stays on at each frequency point.
- **EUT** — equipment under test.
- **Hardware setup** — a signal path with a name (the instruments, the channels, the
  corrections).
- **Meter-path correction** — the coupler dB (scalar + table) that changes a meter reading
  into real power.
- **Quirk** — a behaviour of a specific model, stored as data on a device profile.
- **Substitution method** — calibrate the field with a probe, then make the recorded power
  again during the test without a probe.
- **Transport** — how Caffeinated EMC connects to an instrument (`visa://`, `tcp://`, `virtual://`).
- **Watchdog** — the independent safety monitor. It trips on reflected power and on forward
  power that is more than the rating of the amplifier or far from the calibration. It also
  trips on a reading that is not a power. A template cannot disable it."),

        // ── SHORTCUTS ────────────────────────────────────────────────────────
        new("Shortcuts", "Desktop shortcuts",
@"# Desktop shortcuts

The first time that Caffeinated EMC starts on a PC, the front door offers shortcuts. Each shortcut opens the
program directly into a tool window and has its own icon:

| Shortcut | Opens | Icon |
|---|---|---|
| **Caffeinated EMC Radiated immunity** | `caffeinated.exe --radiated`, the radiated immunity window | blue, antenna waves |
| **Caffeinated EMC Radiated emissions** | `caffeinated.exe --emissions`, the radiated emissions window (preliminary) | violet, signal bars |

Tick the shortcuts that are necessary for the bench. Select the desktop, the Start menu (a Caffeinated EMC
folder), or the two. The program makes the offer one time. **Settings → Desktop shortcuts…** makes the shortcuts
at any time, and replaces a shortcut that has the same name. The front door stays open behind the tool window,
as it does for every start. The program keeps the icons for each user in `%LOCALAPPDATA%\CaffeinatedEMC\icons`.

A shortcut has no environment of its own. If you select the data folder of the lab with **CAFFEINATED_DATA**,
set the variable for the Windows account (not only in a console). If you do not, the shortcut opens the data
folder beside `caffeinated.exe`."),

        // ── EMISSIONS ────────────────────────────────────────────────────────
        new("Emissions", "Emissions window",
@"# Emissions window (preliminary)

The **Radiated emissions** tile on the front door, or `caffeinated.exe --emissions`, opens the radiated-emissions
window. It does scans on the **Keysight N9038A MXE** of the lab. It uses the antenna factors, cable losses,
preamp gains and limit lines that are imported from TDK Emissions Lab. **Preliminary**: not validated and not on
the scope of accreditation. TDK stays the tool for test reports. The scan is the same as the scan of the
`caffeinated-emissions` command line (docs/emissions-scan.md).

## Before the first run

1. **Import TDK…** reads the TDK factors and limits folder (usually
   `[share]\TDK Factors and Limits`). The import overwrites nothing in
   CaffeinatedData. The import log gives the name of every file that it refused, with the reason.
   If you point the import at the `TDK Software\Emissions Templates` folder of TDK, it also changes the tests
   of TDK into **templates**. A prescan `.set` and its `… final.set` become one template. Each range becomes a
   band in the analyzer with the RBW, VBW, sweeps, sweep time and step of TDK. The template gets the limit of
   the prescan. It gets the detectors of the finals, each with the limit that names it, at the final time of
   TDK. It gets the antenna, cable and preamp tables by their names.
   TDK keeps the attenuation and the internal preamp outside its set-ups. Thus those are the defaults of
   Caffeinated EMC. A range that TDK measures on **RF Input 2** (the 30 MHz–1 GHz of the 10 m chamber) gets a
   band on RF Input 2. This is the *RF Input 2* box of the band on the Analyzer tab of the editor. Every other
   band is on RF Input 1. The import writes each item that Caffeinated EMC could not get from TDK into the
   description of the template. Open each template in the editor. Examine it before you run it.
2. Select a **template**. The examples come with Caffeinated EMC. **Edit** on an example saves your changes as a
   copy in `CaffeinatedData\Templates` (the example never changes). **New** starts a template from a single
   30 MHz–1 GHz band. The **Plan** pane shows each band (points, dwell, finals) and every table that the
   template names, with ✔ found or ✖ missing. **Run** stays off until there are no problems.

## The template editor

- The **name**, **standard** and **distance** of the template go into every record. Tick the **polarisations**
  that you will measure.
- The **Template** selector of the run strip shows the templates of the lab first, then the shipped examples
  (with a badge). Each has a line that tells what it is. Chips below it tell if a run would start and what the
  template does. **Edit**, **Duplicate** (a copy with a new name) and **New** open the editor. The editor has
  cards: the template, the bands, the motion of the antenna, and the selected band. The motion card has the
  presets *On the move, 1–4 m × full turn*, *Table 4 heights* and *By hand*, and a sentence that tells what the
  run will do. The band card has its scan with the presets *Analyzer · max hold* / *Stepped* / *Swept*, and a
  sentence that tells what the scan does.
- The run scans the **Bands** in the sequence of the list, in every polarisation, before any final. **＋ Add**
  starts from the CISPR band that is selected beside it (30 MHz–1 GHz at 120 kHz, 1–6 GHz at 1 MHz, …) with a
  step of half the bandwidth. It keeps the antenna, cables and limit of the selected band.
- Each band is on two tabs. The **Band** tab has the start and stop in MHz, the RBW and step in kHz, the dwell
  per step in ms, and the **scan**. There are three scan types:
  *stepped*: the receiver dwells at every step and makes a measurement at each frequency.
  *swept*: one sweep across the band. It takes about a second (stepped takes a minute and a half for
  30 MHz–1 GHz). Thus a moving prescan takes minutes. But it is possible not to see an intermittent emission
  between sweeps.
  *analyzer*: the Spectrum Analyzer application of the MXE sweeps the band with its trace in max hold. This is
  the prescan of TDK on this receiver, with five **sweeps** at a position and a **VBW** that you set or that
  the analyzer sets. Its finals stay in the analyzer, zoomed to each emission. They do not use the meters of
  the EMI receiver.
  The **Band** tab then has the items that correct the reading: the **antenna factor**, and every **cable loss
  and preamp gain**. You select them from the tables that Import TDK… imported. It also has the **scan limit**,
  how the program selects peaks, and the **final measurements** at each peak (detector, limit, dwell).
- The **Analyzer** tab has every setting that the MXE gets for the band. These are the input attenuation in dB
  and the internal preamp of the receiver. The receiver corrects the gain of this preamp internally. By default
  it is the full-band preamp. The alternative is the low-band preamp that ends at 3.6 GHz. The tab also has the
  scan detector and the reference level (100 dBµV, the value of TDK, when the box is empty). It has the **VBW**
  and the number of **sweeps** that the trace holds. And it has the **sweep time**. If you keep the sweep time
  empty (*auto*), the receiver sets it: Sweep Time Auto stays on, as the states of TDK run the analyzer. The run
  records the time that the receiver selected. The run also tells you when that time is less than the minimum
  of CISPR 16-2-3 Table 1 for the band. If you type a time, the run asks for that time without a change.
- **Antenna, mast and turntable** (below the band list) sets the limits to which a move can send the mast and
  turntable. It also sets the **prescan positions** to which a run moves them automatically. These are mast
  heights (chips for every half metre of 1–4 m) and turntable angles (every 45°, and 359 for a full turn). Click
  a chip to set it on or off. A + box takes a value that is not offered. The run uses every height at every
  angle. None = you set the position at each prompt, as before. Heights stay inside the mast range. Without a
  mast range, this is 1–4 m, the range that the standards scan. A template can ask for more, up to the travel
  of the mast of the station. For any angle, the turntable range is necessary. The **motion** box tells how the
  run moves. It can stop at each position and scan there (it keeps the maximum). Or it can move through the
  positions continuously with the trace of the receiver in max hold. For this, swept or analyzer bands are
  necessary. The run then samples where each emission was first seen at its highest, and starts its final there.
- The program examines the plan as you type, with the tables of CaffeinatedData. ✖ lines are the items that a
  run would refuse. Read the ⚠ lines. You can save a template that a run would refuse, and complete it later.
  The program asks first.
- Every save goes through the audit log. A rename writes the new file and deletes the old file, and the log
  contains the two operations.
3. **Test details…** gives the EUT and the job. A run copies them into its record.

## Rehearse, then run

- **Simulated MXE**: the full run, with no connection to a receiver. Each band gets five simulated emissions
  at known margins below the scan limit (15, 8, 4, 1.5 dB, and one 2 dB above the limit). Thus you can see a
  pass, a result near the limit and a fail. The record shows REHEARSAL.
- **MXE (VISA address)**: `visa://TCPIP0::<ip>::inst0::INSTR` (or only the IP), `visa://GPIB0::18::INSTR`, or
  `tcp://<ip>:5025`. **Check receiver** reads the mode, unit, scan table and marker of the receiver, and changes
  nothing. Do this first. **Run** asks before it changes the settings of the receiver. It gives a warning if TDK
  Emissions Lab is open on this PC, because two programs that control one receiver corrupt the settings of
  each other. Then it reads the **alignment** of the receiver. When the MXE reports that an alignment is
  overdue, the run offers to do Align Now first (a minute or two). When the MXE only aligns itself (auto align
  on), the run asks nothing. It switches auto align off for the run, because an alignment during a scan stops
  the scan. It sets auto align back at the end, and the record tells this. Check receiver shows the auto-align
  state.

**Equipment register.** A correction is a calibration of a *signal path*: the antenna, or the cables and pads
through which a loss was swept. `CaffeinatedData\Equipment\signal-paths.json` contains the paths and their
calibrations (each points at a table in CaffeinatedData). It also contains the equipment by serial, with its
calibration dates. A template names a path, and the run uses the current calibration. The run refuses an
expired calibration, and equipment that is out of calibration or not serviceable. It records the path,
calibration and equipment through which each table came. You can make the file manually
(`caffeinated-emissions paths --init` writes a file that you can start from). You can also import it one time,
or follow it from a share: Settings → Equipment register. A database is not necessary.

**Lab link.** It is possible that the build of a lab ships a link module beside `caffeinated.exe`
(`Caffeinated.Link.dll`). Settings then has a **Lab** tab with the address of the platform, the address of the
database, the secret of the station and *Test connection*. The addresses are in `CaffeinatedData\lab-link.json`
(a change is an audit line). The program keeps the secret for the Windows account on that PC, never in the data
folder. Thus the snapshot of a record never contains it. Without the module, there is no tab and no link. With
the module, no run waits for the platform.

The next time, on this PC, the window opens on the receiver and controller that you selected last (simulated or
real). After a run, **Report** and **Record folder** on the run strip open the record that the run made. On the
**Records** tab, a double-click opens a report.

The **Positioner** tab is the Sunol SC99V, simulated or on GPIB. Close TDK first: one program owns the GPIB bus.

- **Channels** shows the masts and turntables of the station. Each has the name that the lab gives it (3 m,
  10 m), its kind and its GPIB address (a number only is a GPIB address). The controller of the lab has masts at
  22 and 30 and the turntable at 9. **Find instruments…** fills them in and asks you to give each a name.
- **Mast** and **Turntable** select the units that the buttons move. A template that names a mast selects it. A
  run reads the position of each final from the mast and turntable of the template.
- **Check positioner** shows the position of every channel, the polarisation of the antenna, if the channel
  moves, its soft limits, its set-up and all events. It changes nothing.
- **Moving by hand:**
  - Hold **▲ Up / ▼ Down** (the mast) or **⟲ CCW / ⟳ CW** (the turntable) to move. Release to stop. A click
    moves one step.
  - **Go to** takes a height in metres or an angle in degrees. **H / V** turns the antenna. **turn … s** is the
    time that the boom takes after the controller reports that it turned. The run and these buttons wait for
    that time.
  - **STOP**, or Esc in the tab, stops all movement. The stop of the controller always has priority.
- The first move on the real controller asks if the chamber is clear. A run with prescan positions asks one
  time for the full run as an alternative.
- Every move stays inside the permitted range: the positioner limits of the selected template, the **travel** of
  the mast and the soft limits of the controller. The program never turns a turntable that has continuous
  rotation on.
- **Travel**: the travel of each mast is a property of the equipment. Type it beside the mast under *Channels*
  (the masts of the lab: 1 and 5.6 m). The program keeps it on this PC. It is the hard bound of every move of
  that mast, by a run or a jog. The mast range of a template can only make it narrower. The program refuses a
  template that asks for more than the travel of the mast before anything moves, and gives the two ranges.
  Empty = 1–4 m, the range that the standards scan, until the station gives a value.
  `caffeinated-emissions run` takes the same value as `--mast-travel 1-5.6`.
- **Speed**: the speed setting of the SC110V for each axis, 0 (slowest) to 3 (fastest). The program writes it and
  reads it back before each move, for a jog and for a run. The *Speed* boxes of the tab set the speed of the
  station (kept on this PC). A template can set its own speed under *Station names, limits and speeds* in the
  editor. The speed of the template has priority while the template is selected, and the time estimate uses it.
  Empty in all boxes = the controller as it is. Check positioner shows the speed that is set.
- **STOP** during a run that moves the positioner automatically stops the move and stops the run.

At each band and polarisation, Caffeinated EMC pauses. Set the antenna, mast and turntable. The amber bar above
the tabs tells you what to set. **Scan** (or Enter) continues. The pause is a bar, not a dialog. Thus the
Positioner tab operates during the pause: jog, Go to, H / V and Check positioner are all available. Then the run
scans and selects the peaks by the scan limit.

Before each final, the run pauses again with the MXE live on the emission. For a stepped or swept band, you see
the meters of the receiver. For an analyzer band, you see the analyzer, zoomed to the emission. The analyzer
does a clear write and a peak search. Then it does one sweep for each detector, with a duration of at least the
dwell of the final (the analyzer runs one CISPR detector at a time). The run switches nothing in the receiver
between finals. Maximise the emission (turntable, mast, cables). Then press **Measure**. As an alternative,
press **Measure all**: the run then measures this final and the other finals without a pause, each at the
position where the run is (the record tells this).

**Stop** in the bar (or **Ctrl+C**, or **Shift+F5**) stops the run immediately. The program asks the
chamber-clear question one time for each run, and again after a manual scan prompt. At a maximise pause,
**Measure** and **Measure all** are the answer to that question (you press them at the PC). A jog or Go to during
the pause makes the program ask the question again before the next move. The run measures each final on the
centre of the emission. It measures the final again with the long dwell of the band (15 s by default) when the
final is within the margin of the band from its limit (3 dB by default).

**INCOMPLETE** has one of these causes. The prescan was above the limit at a frequency where no final was
measured. Or the run could not measure a selected final (the warnings give the reason). Or the receiver had an
overload or did an alignment during a measurement. Or a final was above its limit and within 6 dB of the noise
of the receiver. This last cause is **NOT SENSITIVE ENOUGH**: the run cannot give a verdict. The run gives it
with the frequency ranges where the noise is as high as the limit (a preamp decreases the noise).

**A template with prescan positions** makes the run move the mast and turntable automatically. This replaces
the position pause. Before it starts, a run on the real controller asks one time if the chamber is clear. The
answer is for the full run: no person at the mast, the turntable or the cables of the EUT. Then, at each band
and polarisation, the run turns the antenna and goes to every height at every angle. It does this height by
height, and moves the turntable through its angles at each height. It scans at each position, and keeps the
highest level at each frequency as the scan (the chart grows as the positions come in). Each final starts at
the position where the prescan found the emission highest. The maximise pause comes as before. The plan
refuses a position outside the ranges. The run reads the limits of the controller before it starts. Thus a
position that the controller would refuse stops the run before anything moves. **Stop**, **STOP** in the
Positioner tab or Esc there stops the move in progress and stops the run. The record keeps every position, its
trace and the position where each final started.

**Maximise automatically** (the template editor): for each final, the run turns the turntable through the
turntable range of the template. It also moves the mast through its range. The receiver is live on the emission.
The run stops each axis at its highest reading and measures there. If *Maximise each final* is also on, you get
the prompt after that. The run asks one time if the chamber is clear, as for a moving prescan.

**Final points** (the box on the run bar) tells who selects the points that get a final measurement:

- **Automatic**: the peaks of the prescan, as the program selected them. The default is **across the band**.
  Every peak that is clear of the noise floor of the trace (6 dB) is a candidate. The peaks within 6 dB of the
  limit come first. The other peaks are spread across the band, thus each run takes a few points across the
  band. The alternative, for each band, is **nearest the limit** only (*Suggest peaks* in the editor), up to
  the MaxPeaks of the band.
- **Manual** (the default): after the run scans every band and polarisation, it pauses on the Chart tab. The
  chart shows the full run. The candidates are in a list below it, with band and polarisation. No point has a
  mark at the start. A **cursor** on the trace is your marker. ← → move it one point at a time (Shift: ten,
  Ctrl: from candidate to candidate). Tab puts it on the trace of the other polarisation. Space marks or
  unmarks the point below it. A click puts it where you click. The readout below the chart gives the frequency,
  polarisation, level and margin, and tells if the point is marked. When the run moved the positioner, it also
  gives the mast and turntable position at which the prescan saw the point highest (the chip of each candidate
  also gives it). A **loupe** is a zoomed square of the trace around the cursor, on the opposite side of the
  chart. It follows the cursor while the full band stays in view. The wheel above the loupe makes its range
  wider or narrower. A click in the loupe sets the cursor accurately. The *loupe* box hides it. **Auto-select**
  marks every point that the prescan suggests with one click. Clear unmarks all points. A typed frequency and
  Add marks that point. To remove an unmarked candidate from the list, right-click a chip (or press Delete with
  the cursor on it). A marked candidate tells you to unmark it first. *Remove every unmarked candidate* in the
  menu keeps only the marked candidates. **Measure marked** measures the marked points, polarisation by
  polarisation, band by band.

**Ask for more afterwards** (off by default) adds one more pause after the finals. Use it to measure more
points after you see the results.

The record tells who selected and what changed (""the operator: 3 of 4 suggested kept, 1 added""). If you remove
a point that is above the limit, the point does not go away: the run ends INCOMPLETE. Stop during the pause
stops the run.

The **Chart** shows every band of the template on one axis (1–3.6 and 3.6–8 GHz are one 1–8 GHz chart, with
marks at the band edges). It fills in as the scans come. **Show** limits it to one band. The chart shows the H
and V traces, the limit lines, the peaks (○) and the finals (▲ quasi-peak, ■ every other detector; green below
the limit, red above). The scan limit is a solid line and the limits of the finals are dashed lines. Each line
has its own colour, with its label at its right end and in the legend. You set the colour and label of each
line in **Settings → Emissions** of the launcher. If they are not set, a line gets a colour from the palette of
Caffeinated EMC and its file name as label. Hold the pointer on the chart to see the levels at any frequency.

To look nearer: the wheel zooms around the pointer (Ctrl+wheel zooms the level axis). Drag a box to zoom to it.
Shift+drag or the middle button pans. + and − and the arrows operate from the keyboard. Right-click or Home
resets the view (the Reset button does the same). Click a legend entry to hide that polarisation. **vs limit**
plots every level relative to the limit. Thus the limit is the 0 line and you can see clearly how near each
emission is. **Print…** prints the chart as it shows (the selected band, vs limit as set). It prints in print
colours below the title line of the run, through the standard print dialog (a PDF printer makes a file). The
report page has its own Print button, top right.

Double-click a final in the **Finals** tab to see it on the chart. **Finals** shows every measurement with its
reading, factors, level, limit, margin, its own verdict (PASS / FAIL / no limit / not judged) and notes. **Log
(live)**: Ctrl+C copies the selected lines, and right-click copies or saves the log. **Stop** stops the run
immediately. The program tells the receiver to abort the scan or sweep in progress. It stops a mast or turntable
move and reads the position back. It keeps the record (with the mark ABORTED).

## The record

**Note…** on the Records tab (or Add note in the Review tab of the radiated window) adds a note with a date and
a signature. The program keeps the report that was issued at close and writes a numbered amended report beside
it. The Review tab can also archive a record (the full record moves to `CaffeinatedData\Archive\Emissions`).

**The order of a run.** The run scans every band and polarisation first. It goes band by band and alternates
the polarisations (band 1 H then V, band 2 V then H). Thus the run sets up the receiver one time for each band
and turns the antenna one time for each band change. The run follows the path of a moving prescan from the end
at which the mast and turntable are. Thus no scan starts with a return movement. The movement to a position
moves the two axes at the same time. The finals start with the polarisation that the antenna is in. In a scan,
they go to the nearest prescan position next. You select the points in the sequence of the template, and the
report shows the finals by frequency.

**Report…** (the run strip, and each record on the Records tab) writes a report from one of the report templates
of the lab (Settings → Reports). You can change its layout for this one report. The layout is the blocks in the
sequence that you select: identity with serial and job, times, methods, equipment with serials and
calibrations, the bands as scanned, one chart across every band and one for each band, the finals, the six
highest, positions, warnings, notes and tables. The charts can be PNG images that the window draws. You can
put headings, paragraphs, the logo, page breaks and signature lines where they are necessary. The program
writes the report to `CaffeinatedData\Reports\<record>\<report template>\`. The record stays as it was at
close. The program writes the report templates that the test template ticks (**Reports at close** in the
editor) to that folder when the run closes. *Charts as PNG only* writes only the images, for the test report of
the lab.

`CaffeinatedData\Results\Emissions\<date-time> <template>\` contains run.json, a CSV for each scan, finals.csv,
report.html and manifest.sha256. **Records** shows them in a list, with buttons to open the report or the
folder."),

        // ── CONDUCTED EMISSIONS ──────────────────────────────────────────────
        new("Conducted emissions", "Conducted emissions window",
@"# Conducted emissions window (preliminary)

The **Conducted emissions** tile on the front door, or `caffeinated.exe --conducted`, opens the
conducted-emissions window. It measures the AC mains port of the EUT through a **LISN** on the **Keysight N9038A
MXE** of the lab, 150 kHz–30 MHz. It uses the LISN factor, the losses of the impulse limiter and of the cable,
and the limit lines that are imported from TDK Emissions Lab. **Preliminary**: the conducted measurement of this
program is not validated. Thus the lab issues nothing from it under its accreditation (the test is on the
scope). The conducted-emissions suite of the lab stays the tool for test reports until a run here is compared
with it on the bench. Nothing in a conducted run radiates: the plan protects the input of the receiver.

## What a run does

The sequence of the receiver is the sequence that the suite of the lab runs on the rack
(docs/conducted-emissions.md and the captured trace in docs/traces). It uses the EMI application and one scan
table of the ranges of the template. It uses the **peak** and **average** detectors in one scan. This is a
**time domain scan** where the receiver has the TDS option (about 14 s for 150 kHz–30 MHz on the receiver of
the lab). A receiver without the option steps, and the record tells this. Then the run uses **Measure at
Marker** for the finals: **quasi-peak** compared with the quasi-peak line and **CISPR average** compared with
the average line. It does this at every selected peak, for the dwell that the template gives (5 s each in the
suite). Each line (L1, L2, L3, N) is a separate scan. A bar at the top of the window asks you to **switch the
LISN** to the line. Then press **Scan**.

The run switches the corrections of the receiver off for the scan and sets them back after it. Caffeinated EMC
applies the LISN, limiter and cable tables from CaffeinatedData. These are the same tables that the suite
loaded into the receiver. Thus the record gives the name of each table and its calibration. The run reads the
RF input, coupling, external gain and auto align of the receiver before the run. It restores them at the end,
for every way in which the run can end.

## Before the first run

1. **Import TDK…** reads the TDK factors and limits folder: the LISN, limiter and cable loss files (.clf) and
   the limit lines (.lim). It is the same import as the import of the Emissions window. It overwrites nothing
   in CaffeinatedData.
2. Select a **template**. The examples come with Caffeinated EMC. They are FCC Part 15 Class A (47 CFR
   15.107(b)) and Class B (15.107(a), the same line as 15.207(a)), with the limit lines of the lab named as TDK
   names them. There is also an empty pair of CISPR ranges for which you give the lines. **Edit** on an example
   saves your changes as a copy in `CaffeinatedData\Templates` (`*.conducted.json`). The example never changes.
   The **Plan** pane shows each range. It draws the items that correct the reading (LISN + limiter + cable →
   receiver, each with ✔ when its table is in CaffeinatedData). It shows every table that the template names,
   with ✔ found or ✖ missing. **Run** stays off until there are no problems.
3. **Check receiver** reads the identity, mode, options (if it has the time domain scan), unit, scan table and
   final detector of the receiver. It is read-only: nothing on the receiver changes.
4. **Test details…** gives the EUT and the job. A run copies them into its record.

## The template editor

- The **name**, **standard** and **description** of the template go into every record. Tick the **lines** that
  you will measure. A single-phase EUT is L1 and N.
- **Scan**: time domain (the TDS option of the receiver; stepped where the receiver does not have it) or
  stepped. **Coupling**: DC, as the suite of the lab runs it. AC coupling is not specified at the low end of a
  conducted scan.
- The run scans the **Ranges** in one scan of the table of the receiver, in frequency sequence. **Add** starts
  from the bandwidth of CISPR 16-1-1 for the band that is selected beside it (150 kHz–30 MHz at 9 kHz,
  9–150 kHz at 200 Hz). It keeps the limits, input and attenuation of the selected range. A range can stay in
  the template and not be used (the 9–150 kHz range under FCC 15.207: FCC 15.207 starts at 150 kHz).
- Each range has the start and stop in MHz, the RBW in kHz, the dwell in ms, and the **attenuation** of the
  receiver. For less than 10 dB, the *Allow less than 10 dB* of the template and an impulse limiter in the path
  are necessary (the suite of the lab ran 0 dB behind a limiter). The range also has the **RF input** that the
  cable of the LISN is on (the bench of the lab: Input 2), and the internal preamp (off for a LISN
  measurement). It has the **uncertainty** of the lab for the range (reported, never used for a decision). Then
  it has the **scan limit** (the quasi-peak line) and the **average limit**, and the **finals** (detector,
  dwell, limit). Last, it has **which peaks go to final measurement**. These are the local maxima nearest a
  limit: the peak trace compared with the quasi-peak line and the average trace compared with the average
  line. The maximum number is *Max peaks* (six for each range in the suite). They can have any level unless
  *Within dB of limit* sets a limit.
- The program examines the plan as you type, with the tables of CaffeinatedData. ✖ lines are the items that a
  run would refuse. ⚠ lines go on the record. Every save goes through the audit log.

## Rehearse, then run

- **Simulated MXE**: the full run, with no connection to a receiver. The harmonics of a switching supply are
  simulated on the mains range. The record shows REHEARSAL. *Prompt for each line in a rehearsal* makes the
  rehearsal ask for the LISN as a real run does.
- **MXE (VISA address)**: the address of the receiver (its IP, or a VISA address). **Run** tells you what it
  will change on the receiver and asks first. It also tells you when TDK Emissions Lab runs on this PC.
- The **Chart** shows the line that the run scans: the peak trace and the average trace. The quasi-peak limit
  is solid and the average limit is dashed. The peaks that go to finals have a ring. Each final is a mark (▲
  quasi-peak, □ average; green below its limit, red above). Hold the pointer on the chart to see the levels at
  a frequency. **Finals** shows each final when it is made, with the reading, the applied factors and the
  margin. **Log** is the set-up of the receiver, its read-back and every measurement.
- **Stop** (Ctrl+C, Shift+F5, or the Stop of the bar) tells the receiver to abort the scan and stops the run.
  The program keeps the record, with the mark ABORTED.

## The verdict and the record

- **PASS**: every final is below its limit. Also, no part of the peak trace is above the lowest limit at that
  frequency (the quasi-peak or the average line) without a final. **FAIL**: a final is above its limit.
  **INCOMPLETE**: a part of the peak trace above the limit got no final (increase the *Max peaks* of the range).
  Or the run could not measure a selected final. Or the receiver reported an **overload**: a measurement with
  an overload decides nothing. **PRESCAN ONLY**: a template with no finals.
- If Caffeinated EMC stops during a run (a crash, a power failure), the journal of the run becomes a record at
  the next start, with the mark RECOVERED. The run writes the journal after every line and every final. Examine
  the corrections, input and final detectors of the receiver at the MXE, because that run never set them back.
- The record is `CaffeinatedData\Results\Conducted\<record>\`. It contains `conducted.json`, a CSV for each line
  with the two traces and the limits, `finals.csv`, `report.html` and the manifest. It is closed as every other
  record is. **Note…** adds a signed note and an amended report. **Report…** writes a report from one of the
  conducted templates of Settings → Reports. `caffeinated-selftest --verify` verifies it with the other records.
- **Not** in the record: any value that the receiver did not read back. Examples are a range that the receiver
  refused, a scan type that it could not accept, and a marker that answered at a different frequency. Each is
  a warning on the record, or stops the run."),
    };
}
