using Caffeinated.Core;
using OpenCvSharp;

namespace Caffeinated.Video;

public enum RoiType { LedState, Motion, DisplayChange }

/// <summary>What "healthy" means for a Motion ROI.</summary>
public enum MotionExpect
{
    Still,  // the EUT region should be static: new motion is the failure
    Active  // the EUT region should continue to move (fan, display animation): a stop is the failure
}

/// <summary>
/// One region of interest that the operator draws (§10.6.2). Rect is normalized (0–1), so a
/// resolution change does not move the ROI.
/// </summary>
public sealed class RoiConfig
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    public string Name { get; set; } = "";
    public RoiType Type { get; set; } = RoiType.LedState;
    public double X { get; set; }
    public double Y { get; set; }
    public double W { get; set; } = 0.1;
    public double H { get; set; } = 0.1;

    /// <summary>LedState/DisplayChange: a confirmed change fails the ROI (if not, it is only for information).</summary>
    public bool FailOnChange { get; set; } = true;

    public MotionExpect MotionExpect { get; set; } = MotionExpect.Still;

    public Rect PixelRect(int width, int height)
    {
        var r = new Rect(
            (int)(X * width), (int)(Y * height),
            Math.Max(1, (int)(W * width)), Math.Max(1, (int)(H * height)));
        return r.Intersect(new Rect(0, 0, width, height));
    }
}

/// <summary>The judgement of one ROI on one frame.</summary>
/// <param name="Margin">
/// How far past its threshold the finding is, as a fraction of the threshold (or of the LED band): 0 = on the
/// line, 1 = twice the threshold. If it is less than <see cref="DetectionDefaults.WeakMargin"/>, the call is weak
/// and reads Degraded, not Fail: the person looks at the picture. Ok readings have 1.
/// </param>
public sealed record RoiReading(string RoiName, double Metric, EutVerdict Verdict, string Detail, double Margin = 1)
{
    /// <summary>
    /// The finding continues from an earlier frame (an LED still dark): it counts toward the verdict
    /// of every dwell that it lasts through, and starts no evidence clip of its own. The clip was made when
    /// the finding started.
    /// </summary>
    public bool Sustained { get; init; }

    /// <summary>The full frame jumped (exposure/AGC): the detector did not judge this frame at all.</summary>
    public bool Suppressed { get; init; }

    public bool Weak => Verdict is EutVerdict.Fail or EutVerdict.Degraded && Margin < DetectionDefaults.WeakMargin;
}

/// <summary>What a detector learned, and if it is reliable to judge (reported one time).</summary>
public sealed record RoiReadiness(string RoiName, bool Ok, string Text);

/// <summary>
/// Detection constants from an earlier browser prototype (§10.6.6).
/// These numbers were tuned on real bench video; change them against evidence only.
/// </summary>
public static class DetectionDefaults
{
    /// <summary>Frames of baseline learning before judging starts (rehearsal seeds).</summary>
    public const int LearnFrames = 60;

    /// <summary>The number of consecutive frames for which a change must stay before it counts (two-step confirm).</summary>
    public const int ConfirmFrames = 2;

    /// <summary>
    /// Global mean-luma jump (0–1) that is treated as an exposure/AGC spike: the full frame
    /// changed, so the detector skips the per-ROI judgement for that frame (§10.6.6 false-positive stack).
    /// </summary>
    public const double ExposureSpikeGate = 0.06;

    /// <summary>Motion threshold = baseline mean + K·σ.</summary>
    public const double MotionSigmaK = 4.0;

    /// <summary>Floor for the motion threshold: sensor noise must never cause an alarm (SNR gate).</summary>
    public const double MotionFloor = 0.015;

    /// <summary>Active-motion ROIs: activity less than this fraction of baseline = "stopped".</summary>
    public const double StoppedFraction = 0.25;

    /// <summary>Display-change threshold = baseline-jitter mean + K·σ, with a floor.</summary>
    public const double DisplaySigmaK = 5.0;
    public const double DisplayFloor = 0.03;

    /// <summary>A finding less than this far past its threshold (as a fraction of it) is a weak call: Degraded, not Fail.</summary>
    public const double WeakMargin = 0.5;

    /// <summary>A Still-motion or display ROI that learned an alarm threshold this high has too much noise to judge.</summary>
    public const double NoisyThreshold = 0.2;
}

/// <summary>
/// Per-ROI detector. Give it every frame (grayscale, full-frame). The first
/// <see cref="DetectionDefaults.LearnFrames"/> frames teach it "normal", and after them it
/// judges. Pure per-instance state (no OpenCV UI, no threads), so unit tests can run it on
/// synthetic frames.
/// </summary>
public sealed class RoiDetector : IDisposable
{
    public RoiConfig Config { get; }

    private readonly int _learnFrames;
    private readonly List<double> _learnSamples = new();
    private Mat? _baselineImage;   // DisplayChange: learned reference of the ROI (unmanaged)
    private Mat? _previousRoi;     // Motion: the ROI of the last frame (unmanaged)
    private double _lastGlobalLuma = -1;

    // learned thresholds
    private double _ledOffThreshold, _ledOnThreshold;
    private double _learnStd, _learnP20, _learnP80;   // what learning saw, for the readiness line
    // an LED that did not blink during learning: the level that it had, and if it went away from that level
    private bool _ledSteady, _ledAway;
    private double _ledLearned;
    private const double SteadyBand = 0.08;
    private double _motionThreshold, _motionBaseline;
    private double _displayThreshold;

    // judged state
    private bool _ledOn;
    private int _pendingConfirms;
    private string _pendingState = "";

    public bool Learning => _learnSamples.Count < _learnFrames;

    /// <summary>
    /// After learning: what the detector learned and if it can judge. An LED with two levels that are too near,
    /// a "still" region that moved or a display that flickered during learning, an "active" region that never
    /// moved: the detector reports each of these here, before it judges. Null during learning.
    /// </summary>
    public RoiReadiness? Readiness()
    {
        if (Learning) return null;
        switch (Config.Type)
        {
            case RoiType.LedState when _ledSteady:
                return new RoiReadiness(Config.Name, 3 * _learnStd < SteadyBand / 2,
                    $"LED steady at {_ledLearned:F2} ±{_learnStd:F3}; judged away beyond ±{SteadyBand:F2}" +
                    (3 * _learnStd < SteadyBand / 2 ? "" : " — its noise alone can cross that band"));
            case RoiType.LedState:
                var span = _learnP80 - _learnP20;
                return new RoiReadiness(Config.Name, span >= 0.10,
                    $"LED blinks between {_learnP20:F2} and {_learnP80:F2}; off below {_ledOffThreshold:F2}, on above {_ledOnThreshold:F2}" +
                    (span >= 0.10 ? "" : " — the two levels are close; a change may read weak"));
            case RoiType.Motion when Config.MotionExpect == MotionExpect.Active:
                var moving = _motionBaseline > DetectionDefaults.MotionFloor * 2;
                return new RoiReadiness(Config.Name, moving,
                    $"expected motion: baseline activity {_motionBaseline:F3}; stopped below {_motionBaseline * DetectionDefaults.StoppedFraction:F3}" +
                    (moving ? "" : " — no motion was seen while learning, so 'stopped' means nothing"));
            case RoiType.Motion:
                var quiet = _motionThreshold < DetectionDefaults.NoisyThreshold;
                return new RoiReadiness(Config.Name, quiet,
                    $"still region: baseline activity {_motionBaseline:F3} ±{_learnStd:F3}; motion above {_motionThreshold:F3}" +
                    (quiet ? "" : " — too much moved while learning; real motion would be lost in it"));
            default:
                var stable = _displayThreshold < DetectionDefaults.NoisyThreshold;
                return new RoiReadiness(Config.Name, stable,
                    $"display reference learned; jitter ±{_learnStd:F3}; change above {_displayThreshold:F3}" +
                    (stable ? "" : " — the display flickered too much while learning to judge a change"));
        }
    }

    /// <summary>A confirmed finding with its margin: weak calls read Degraded, and the text tells this.</summary>
    private RoiReading Finding(double metric, EutVerdict verdict, string detail, double margin)
    {
        margin = Math.Max(0, margin);
        var weak = margin < DetectionDefaults.WeakMargin;
        var v = weak && verdict == EutVerdict.Fail ? EutVerdict.Degraded : verdict;
        return new RoiReading(Config.Name, metric, v, $"{detail} · margin {margin:F2}{(weak ? " — weak call, look at the picture" : "")}", margin);
    }

    public RoiDetector(RoiConfig config, int learnFrames = DetectionDefaults.LearnFrames)
    {
        Config = config;
        _learnFrames = learnFrames;
    }

    /// <summary>Processes one full grayscale frame; returns the reading of the ROI.</summary>
    public RoiReading Update(Mat gray)
    {
        var rect = Config.PixelRect(gray.Width, gray.Height);
        using var roi = new Mat(gray, rect);

        // exposure/AGC spike suppression: if the WHOLE frame jumped, judge nothing (§10.6.6)
        var globalLuma = Cv2.Mean(gray).Val0 / 255.0;
        var spiked = _lastGlobalLuma >= 0 &&
                     Math.Abs(globalLuma - _lastGlobalLuma) > DetectionDefaults.ExposureSpikeGate;
        _lastGlobalLuma = globalLuma;
        if (spiked && !Learning)
            return new RoiReading(Config.Name, 0, EutVerdict.Ok, "exposure spike — frame skipped") { Suppressed = true };

        return Config.Type switch
        {
            RoiType.LedState => UpdateLed(roi),
            RoiType.Motion => UpdateMotion(roi),
            _ => UpdateDisplay(roi)
        };
    }

    // ── LED state: mean brightness with p20/p80 hysteresis + two-step confirm ──
    private RoiReading UpdateLed(Mat roi)
    {
        var level = Cv2.Mean(roi).Val0 / 255.0;

        if (Learning)
        {
            _learnSamples.Add(level);
            if (!Learning)
            {
                var sorted = _learnSamples.OrderBy(v => v).ToList();
                var p20 = sorted[(int)(sorted.Count * 0.2)];
                var p80 = sorted[(int)(sorted.Count * 0.8)];
                _learnP20 = p20;
                _learnP80 = p80;
                var mean = _learnSamples.Average();
                _learnStd = Math.Sqrt(_learnSamples.Select(v => Math.Pow(v - mean, 2)).Average());
                // p20/p80 learned hysteresis (§10.6.6). An LED that never blinked during learning has no
                // different "on" and "off": it has ONE level, and the detector judges it against that level
                // in both directions. (When the level was split into an on/off pair around itself, a steady
                // lit LED started as "off". The only change that the detector could then see was an
                // increase in brightness: a power LED that went dark, the most frequent failure of all,
                // read Ok.)
                if (p80 - p20 < 0.05)
                {
                    _ledSteady = true;
                    _ledLearned = (p20 + p80) / 2;
                    return new RoiReading(Config.Name, level, EutVerdict.Ok, "learning");
                }
                // the thresholds are INSIDE the percentile band: a level exactly at a
                // percentile must also cross them (strict comparisons)
                var span = p80 - p20;
                _ledOffThreshold = p20 + 0.25 * span;
                _ledOnThreshold = p20 + 0.75 * span;
                _ledOn = level >= _ledOnThreshold;
            }
            return new RoiReading(Config.Name, level, EutVerdict.Ok, "learning");
        }

        if (_ledSteady)
        {
            // away from the level at which it was learned (darker or brighter). When it is away, it stays a
            // finding for as long as it is away: an EUT that latched off fails at every point after that, not
            // at one point. (Half the band on the way back, so a level on the edge does not flicker.)
            var away = Math.Abs(level - _ledLearned) > (_ledAway ? SteadyBand / 2 : SteadyBand);
            var changed = Config.FailOnChange ? EutVerdict.Fail : EutVerdict.Degraded;
            var how = level < _ledLearned ? "dark" : "brighter";
            var margin = (Math.Abs(level - _ledLearned) - SteadyBand) / SteadyBand;
            if (away == _ledAway)
            {
                _pendingConfirms = 0;
                return away
                    ? Finding(level, changed, $"LED still {how} (level {level:F2}, learned {_ledLearned:F2})", margin) with { Sustained = true }
                    : new RoiReading(Config.Name, level, EutVerdict.Ok, "steady");
            }
            return Confirm(away ? $"led:{how.ToUpperInvariant()}" : "led:BACK", () =>
            {
                _ledAway = away;
                return away
                    ? Finding(level, changed, $"LED went {how} (level {level:F2}, learned {_ledLearned:F2})", margin)
                    : new RoiReading(Config.Name, level, EutVerdict.Ok, $"LED back at its learned level ({level:F2})");
            }, level);
        }

        var newState = _ledOn switch
        {
            true when level < _ledOffThreshold => false,
            false when level > _ledOnThreshold => true,
            _ => _ledOn
        };

        if (newState != _ledOn)
            return Confirm($"led:{(newState ? "ON" : "OFF")}", () =>
            {
                _ledOn = newState;
                // the margin: how far past the threshold, relative to the quarter-span by which the thresholds are inside the levels
                var quarter = Math.Max((_ledOnThreshold - _ledOffThreshold) / 2, 1e-6);
                var margin = (newState ? level - _ledOnThreshold : _ledOffThreshold - level) / quarter;
                return Finding(level, Config.FailOnChange ? EutVerdict.Fail : EutVerdict.Degraded,
                    $"LED changed to {(newState ? "ON" : "OFF")} (level {level:F2}, threshold {(newState ? _ledOnThreshold : _ledOffThreshold):F2})", margin);
            }, level);

        _pendingConfirms = 0;
        return new RoiReading(Config.Name, level, EutVerdict.Ok, _ledOn ? "on" : "off");
    }

    // ── Motion: frame-diff activity vs learned baseline ────────────────────────
    private RoiReading UpdateMotion(Mat roi)
    {
        double activity = 0;
        if (_previousRoi is not null && _previousRoi.Size() == roi.Size())
        {
            using var diff = new Mat();
            Cv2.Absdiff(roi, _previousRoi, diff);
            activity = Cv2.Mean(diff).Val0 / 255.0;
        }
        _previousRoi?.Dispose();
        _previousRoi = roi.Clone();

        if (Learning)
        {
            _learnSamples.Add(activity);
            if (!Learning)
            {
                _motionBaseline = _learnSamples.Skip(1).DefaultIfEmpty(0).Average();
                var std = Math.Sqrt(_learnSamples.Skip(1).Select(v => Math.Pow(v - _motionBaseline, 2)).DefaultIfEmpty(0).Average());
                _learnStd = std;
                _motionThreshold = Math.Max(
                    _motionBaseline + DetectionDefaults.MotionSigmaK * std,
                    DetectionDefaults.MotionFloor); // SNR floor: noise never causes an alarm
            }
            return new RoiReading(Config.Name, activity, EutVerdict.Ok, "learning");
        }

        if (Config.MotionExpect == MotionExpect.Still && activity > _motionThreshold)
            return Confirm("motion:new", () => Finding(activity, EutVerdict.Fail,
                $"unexpected motion (activity {activity:F3} > {_motionThreshold:F3})", (activity - _motionThreshold) / _motionThreshold), activity);

        if (Config.MotionExpect == MotionExpect.Active &&
            activity < _motionBaseline * DetectionDefaults.StoppedFraction)
        {
            var stoppedBelow = Math.Max(_motionBaseline * DetectionDefaults.StoppedFraction, 1e-6);
            return Confirm("motion:stopped", () => Finding(activity, EutVerdict.Fail,
                $"expected motion stopped (activity {activity:F3}, baseline {_motionBaseline:F3})", (stoppedBelow - activity) / stoppedBelow), activity);
        }

        _pendingConfirms = 0;
        return new RoiReading(Config.Name, activity, EutVerdict.Ok, "normal");
    }

    // ── Display change: absdiff vs learned reference image ─────────────────────
    private RoiReading UpdateDisplay(Mat roi)
    {
        if (_baselineImage is null || Learning)
        {
            if (_baselineImage is null) _baselineImage = roi.Clone();
            double jitter = 0;
            if (_baselineImage.Size() == roi.Size())
            {
                using var d = new Mat();
                Cv2.Absdiff(roi, _baselineImage, d);
                jitter = Cv2.Mean(d).Val0 / 255.0;
            }
            _learnSamples.Add(jitter);
            if (!Learning)
            {
                var mean = _learnSamples.Average();
                var std = Math.Sqrt(_learnSamples.Select(v => Math.Pow(v - mean, 2)).Average());
                _learnStd = std;
                _displayThreshold = Math.Max(
                    mean + DetectionDefaults.DisplaySigmaK * std,
                    DetectionDefaults.DisplayFloor);
            }
            return new RoiReading(Config.Name, jitter, EutVerdict.Ok, "learning");
        }

        double delta = 0;
        if (_baselineImage.Size() == roi.Size())
        {
            using var diff = new Mat();
            Cv2.Absdiff(roi, _baselineImage, diff);
            delta = Cv2.Mean(diff).Val0 / 255.0;
        }

        if (delta > _displayThreshold)
            return Confirm("display:changed", () => Finding(delta, Config.FailOnChange ? EutVerdict.Fail : EutVerdict.Degraded,
                $"display changed (delta {delta:F3} > {_displayThreshold:F3})", (delta - _displayThreshold) / _displayThreshold), delta);

        _pendingConfirms = 0;
        return new RoiReading(Config.Name, delta, EutVerdict.Ok, "stable");
    }

    /// <summary>Two-step confirm (§10.6.6): a change counts only if it stays.</summary>
    private RoiReading Confirm(string state, Func<RoiReading> confirmed, double metric)
    {
        if (_pendingState != state) { _pendingState = state; _pendingConfirms = 0; }
        _pendingConfirms++;
        if (_pendingConfirms >= DetectionDefaults.ConfirmFrames)
        {
            _pendingConfirms = 0;
            _pendingState = "";
            return confirmed();
        }
        return new RoiReading(Config.Name, metric, EutVerdict.Ok, $"unconfirmed {state} ({_pendingConfirms}/{DetectionDefaults.ConfirmFrames})");
    }

    /// <summary>Releases the OpenCV Mats that the detector holds (unmanaged): GC will not release them quickly.</summary>
    public void Dispose()
    {
        _previousRoi?.Dispose(); _previousRoi = null;
        _baselineImage?.Dispose(); _baselineImage = null;
    }
}
