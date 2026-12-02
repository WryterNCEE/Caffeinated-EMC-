# Validating the EUT camera against footage

The camera detectors (`Caffeinated.Video.RoiDetector`: LED state, motion, display change) make a statistical
judgement, not a measurement. It is not possible to make them infallible. It is possible to make them
**honest**: each call has its margin, a weak call reads Degraded, a region that cannot judge keeps
the channel Inconclusive, and skipped frames are counted. It is also possible to **measure** them
against footage with known events. This page is the procedure for that measurement. Change the
thresholds in `DetectionDefaults` only against this score, not against opinion.

## 1. Record footage

You can use all video that OpenCV decodes: the evidence clips of the camera
(`Results\T-…\clips\*.avi`), a phone, a screen recording. For a useful set, record at the bench with
the real camera, the real lighting and the real EUT:

- First, 10 s or more of the EUT in normal operation (the detectors learn their baseline from it:
  60 frames by default).
- The events that are important to you, with a stopwatch or a visible clock in frame: the power LED
  goes dark, the display goes blank, the fan stops, a reboot.
- The things that must **not** cause an alarm: a person who walks past, a change of the room light,
  the blink of the EUT itself.

Keep the regions that the lab really uses: draw them in the Rehearse tab of the main window on the
same camera, and copy `CaffeinatedData\video.rois.json` beside the footage.

## 2. Mark the truth

Write `<clip>.events.json` beside the clip:

```json
{
  "Notes": "bench, 2026-10-07, EUT XYZ, fluorescent light on",
  "Events": [
    { "Roi": "power LED", "FromSeconds": 14.0, "ToSeconds": 16.5, "Note": "LED went dark" },
    { "Roi": "display",   "FromSeconds": 31.2, "ToSeconds": 33.0, "Note": "display blanked" }
  ]
}
```

An event says: this region must read Fail or Degraded a minimum of one time in this window. After
the learning phase, a region must read Ok at all times that are not in one of its windows. First, run
without `--expect` to list the episodes that the detectors see. This gives the times to put in the
file.

## 3. Score

```
caffeinated-selftest --clip bench.avi --rois video.rois.json --expect bench.events.json
```

Output, per clip:

- what learning found for each region, and **NOT READY** where it cannot judge;
- each episode (a sequence of consecutive non-Ok frames) with its time, verdict, margin and the first
  detail;
- each marked event as **hit** with its latency from the start of the window, or **MISS**;
- each **FALSE** alarm;
- the tally and PASS / FAIL. Exit code 0 is a pass, 1 is a fail, 2 is "could not read".

The same scorer runs in the test suite (`DetectionConfidenceTests`) on synthetic frames. Thus a
threshold change that breaks a known case fails the build.

## 4. Change a threshold

Change a threshold only with footage that shows the reason, and with the scores before and after
in the commit message. The defaults (`DetectionDefaults`) came from the bench footage of an earlier
prototype. Nothing in the conditions of this lab is measured at this time. We recommend that the
first bench session with a camera records the set in step 1 and commits the scores of the clips
under `docs\validation\camera-<date>.txt`. Do not commit the clips, because they show the lab.

## What the live channel adds on top

The live channel (`VideoMonitorChannel`) is the same detectors with these additions:

- a camera-health guard that is measured in time (no frame for 1 s = Inconclusive);
- a learning phase that reads Inconclusive;
- a readiness line that is said one time;
- a region that cannot judge keeps the channel Inconclusive;
- skipped frames are counted and, when they are most of a sample, the sample is Inconclusive.

None of these additions changes a verdict that the detectors give. They only prevent an Ok from
the channel when it did not look.
