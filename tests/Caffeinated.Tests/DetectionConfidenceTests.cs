using Caffeinated.Core;
using Caffeinated.Video;
using OpenCvSharp;

namespace Caffeinated.Tests;

/// <summary>
/// The items that make the result of the camera reliable. Every call has its margin, and a weak call reads Degraded,
/// not Fail. Learning ends with a readiness line, and a region that cannot judge keeps the channel Inconclusive. The
/// channel counts the frames that the detectors skipped and, if they are most of a sample, reports Inconclusive. The
/// detectors can be scored against footage with the events that a person marked in it.
/// </summary>
public class DetectionConfidenceTests
{
    private const int W = 320, H = 240;

    private static Mat Frame(byte background, Rect? block = null, byte blockValue = 200)
    {
        var m = new Mat(new Size(W, H), MatType.CV_8UC1, new Scalar(background));
        if (block is { } b) m.Rectangle(b, new Scalar(blockValue), thickness: -1);
        return m;
    }

    [Fact]
    public void A_strong_LED_change_is_Fail_with_a_wide_margin_and_a_marginal_one_is_a_weak_Degraded()
    {
        var cfg = new RoiConfig { Name = "led", X = 0.4, Y = 0.4, W = 0.1, H = 0.1, Type = RoiType.LedState };
        var px = cfg.PixelRect(W, H);
        var det = new RoiDetector(cfg, learnFrames: 10);
        for (var i = 0; i < 10; i++) { using var f = Frame(20, i % 2 == 0 ? px : null, 220); det.Update(f); }
        // learned: off ≈ 20/255 = 0.08, on ≈ 220/255 = 0.86; thresholds at 0.27 (off) and 0.67 (on)
        var ready = det.Readiness()!;
        Assert.True(ready.Ok, ready.Text);
        Assert.Contains("LED blinks between", ready.Text);

        using var on = Frame(20, px, 220); det.Update(on); det.Update(on);
        using var dark = Frame(20); det.Update(dark);
        var strong = det.Update(dark);
        Assert.Equal(EutVerdict.Fail, strong.Verdict);
        Assert.True(strong.Margin > 0.5, $"margin {strong.Margin}");
        Assert.False(strong.Weak);
        Assert.Contains("margin", strong.Detail);

        // back on, then a level slightly below the off threshold: a weak call — Degraded, and it says to look at the picture
        det.Update(on); det.Update(on);
        using var dim = Frame(20, px, 62);   // 62/255 = 0.24, slightly below the 0.27 threshold
        det.Update(dim);
        var weak = det.Update(dim);
        Assert.Equal(EutVerdict.Degraded, weak.Verdict);
        Assert.True(weak.Weak, $"margin {weak.Margin}");
        Assert.Contains("weak call", weak.Detail);
    }

    [Fact]
    public void A_steady_LED_region_whose_noise_crosses_its_band_is_not_ready()
    {
        var cfg = new RoiConfig { Name = "led", X = 0.4, Y = 0.4, W = 0.1, H = 0.1, Type = RoiType.LedState };
        var px = cfg.PixelRect(W, H);
        var det = new RoiDetector(cfg, learnFrames: 10);
        // a level that moves ±8/255 ≈ ±0.03 every frame: p80−p20 is less than 0.05, thus "steady", but 3σ is more than half the band
        for (var i = 0; i < 10; i++) { using var f = Frame(20, px, (byte)(120 + (i % 2 == 0 ? 5 : -5))); det.Update(f); }
        var ready = det.Readiness()!;
        Assert.False(ready.Ok);
        Assert.Contains("noise alone can cross", ready.Text);

        // a quiet region is ready
        var quiet = new RoiDetector(cfg, learnFrames: 10);
        for (var i = 0; i < 10; i++) { using var f = Frame(20, px, 120); quiet.Update(f); }
        Assert.True(quiet.Readiness()!.Ok);
        Assert.Contains("LED steady at", quiet.Readiness()!.Text);
    }

    [Fact]
    public void An_active_region_that_never_moved_while_learning_is_not_ready()
    {
        var cfg = new RoiConfig { Name = "fan", X = 0.25, Y = 0.25, W = 0.5, H = 0.5, Type = RoiType.Motion, MotionExpect = MotionExpect.Active };
        var det = new RoiDetector(cfg, learnFrames: 8);
        for (var i = 0; i < 8; i++) { using var f = Frame(60); det.Update(f); }
        var r = det.Readiness()!;
        Assert.False(r.Ok);
        Assert.Contains("no motion was seen", r.Text);
    }

    private sealed class ScriptedSource : IFrameSource
    {
        private readonly Func<int, Mat?> _frame;
        private int _n;
        public ScriptedSource(Func<int, Mat?> frame) => _frame = frame;
        public string Name => "scripted";
        public double Fps => 10;
        public bool TryRead(Mat frame)
        {
            using var f = _frame(_n++);
            if (f is null) return false;
            Cv2.CvtColor(f, frame, ColorConversionCodes.GRAY2BGR);   // a camera supplies BGR
            return true;
        }
        public void Dispose() { }
    }

    private static void WaitFor(Func<bool> c, int ms = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!c()) { Assert.True(sw.ElapsedMilliseconds < ms, "timed out"); Thread.Sleep(10); }
    }

    [Fact]
    public void The_channel_says_what_it_learned_once_and_stays_inconclusive_on_a_region_that_cannot_judge()
    {
        var ledPx = new RoiConfig { X = 0.4, Y = 0.4, W = 0.1, H = 0.1 }.PixelRect(W, H);
        // a still region (fine) and a fan region that never moves (not ready)
        var cfg = new VideoChannelConfig
        {
            Name = "cam", LearnFrames = 6,
            Rois =
            {
                new RoiConfig { Name = "bench", X = 0.05, Y = 0.05, W = 0.2, H = 0.2, Type = RoiType.Motion, MotionExpect = MotionExpect.Still },
                new RoiConfig { Name = "fan", X = 0.6, Y = 0.6, W = 0.3, H = 0.3, Type = RoiType.Motion, MotionExpect = MotionExpect.Active }
            }
        };
        using var channel = new VideoMonitorChannel(cfg, new ScriptedSource(n => n < 60 ? Frame(60, ledPx, 200) : null));
        channel.Start();
        WaitFor(() => channel.Readiness is not null);
        WaitFor(() => channel.FramesProcessed >= 12);
        var s = channel.Sample();
        Assert.Equal(EutVerdict.Inconclusive, s.Verdict);
        Assert.Contains("not ready", s.Detail);
        Assert.Contains("fan:", s.Detail);
        Assert.Contains("no motion was seen", s.Detail);
        Assert.Contains("bench:", channel.Readiness!);
    }

    [Fact]
    public void A_ready_channel_says_what_it_learned_in_its_first_judging_sample_only()
    {
        var cfg = new VideoChannelConfig
        {
            Name = "cam", LearnFrames = 6,
            Rois = { new RoiConfig { Name = "bench", X = 0.05, Y = 0.05, W = 0.2, H = 0.2, Type = RoiType.Motion, MotionExpect = MotionExpect.Still } }
        };
        using var channel = new VideoMonitorChannel(cfg, new ScriptedSource(n => n < 200 ? Frame(60) : null));
        channel.Start();
        WaitFor(() => channel.Readiness is not null);
        WaitFor(() => channel.FramesProcessed >= 10);
        var first = channel.Sample();
        Assert.Equal(EutVerdict.Ok, first.Verdict);
        Assert.Contains("learned: bench: still region", first.Detail);
        WaitFor(() => channel.FramesProcessed >= 14);
        var second = channel.Sample();
        Assert.Equal(EutVerdict.Ok, second.Verdict);
        Assert.DoesNotContain("learned:", second.Detail);
    }

    [Fact]
    public void Frames_skipped_as_exposure_spikes_are_counted_and_most_of_a_sample_skipped_is_inconclusive()
    {
        var cfg = new VideoChannelConfig
        {
            Name = "cam", LearnFrames = 6,
            Rois = { new RoiConfig { Name = "bench", X = 0.05, Y = 0.05, W = 0.2, H = 0.2, Type = RoiType.Motion, MotionExpect = MotionExpect.Still } }
        };
        // after learning at 60, the full frame changes 60 ↔ 160 every frame: every frame is an exposure spike
        using var channel = new VideoMonitorChannel(cfg, new ScriptedSource(n => n < 300 ? Frame(n < 8 ? (byte)60 : n % 2 == 0 ? (byte)60 : (byte)160) : null));
        channel.Start();
        // frames 0–8 are never spikes (frame 8 is 60, the same as frame 7): with s spikes the sample holds 9 + s frames, and
        // for "most of it skipped" (2s ≥ 9 + s) s ≥ 9 is necessary — a wait for 8 was a race with the capture thread by one frame
        WaitFor(() => channel.SpikesTotal >= 12);
        var s = channel.Sample();
        Assert.Equal(EutVerdict.Inconclusive, s.Verdict);
        Assert.Contains("lighting unstable", s.Detail);
        Assert.Contains("skipped as exposure spikes", s.Detail);
    }

    [Fact]
    public void The_scorer_finds_the_marked_event_with_its_latency_and_reports_false_alarms_and_misses()
    {
        var led = new RoiConfig { Name = "power LED", X = 0.4, Y = 0.4, W = 0.1, H = 0.1, Type = RoiType.LedState };
        var px = led.PixelRect(W, H);
        // 10 fps: learning 0–1.0 s (blinking), lit 1–4 s, OFF 4–6 s (the event), lit 6–8 s, a glitch OFF at 9–9.3 s that no person marked
        Mat? Script(int n)
        {
            var t = n / 10.0;
            if (t >= 10) return null;
            var lit = t < 1.0 ? n % 2 == 1 : !(t is >= 4 and < 6 || t is >= 9 and < 9.3);
            return Frame(20, lit ? px : null, 220);
        }
        // an event window includes the LED when it goes dark AND when it comes back: the detector reports both changes
        var expected = new ClipExpectations { Events = { new ExpectedEvent { Roi = "power LED", FromSeconds = 4.0, ToSeconds = 6.5, Note = "LED went out" },
                                                         new ExpectedEvent { Roi = "power LED", FromSeconds = 7.0, ToSeconds = 7.5, Note = "a flicker the camera did not see" } } };
        var score = ClipScorer.Score(new ScriptedSource(Script), "synthetic", new[] { led }, expected, learnFrames: 10);

        Assert.Equal(100, score.Frames);
        Assert.Single(score.Readiness);
        Assert.True(score.Readiness[0].Ok);
        Assert.Equal(1, score.Hits);
        Assert.Equal(1, score.Misses);
        var (_, hit, latency) = score.Expected[0];
        Assert.NotNull(hit);
        Assert.Equal(EutVerdict.Fail, hit!.Worst);
        Assert.InRange(latency!.Value, 0, 0.3);           // two-frame confirm at 10 fps = 0.1 s
        // the unmarked glitch: dark at 9.1 s and back at 9.4 s — two episodes that no person marked
        Assert.Equal(2, score.FalseAlarms.Count);
        Assert.InRange(score.FalseAlarms[0].FromSeconds, 9.0, 9.4);
        Assert.False(score.Passed);
        var text = score.Describe();
        Assert.Contains("hit   power LED 4.00–6.50 s: Fail after", text);
        Assert.Contains("MISS  power LED 7.00–7.50 s", text);
        Assert.Contains("FALSE power LED", text);
        Assert.Contains("1 hit, 1 missed, 2 false alarm(s) → FAIL", text);

        // the same clip with the truth marked fully passes; with no expectations nothing is scored
        var truth = new ClipExpectations { Events = { new ExpectedEvent { Roi = "power LED", FromSeconds = 4.0, ToSeconds = 6.5 }, new ExpectedEvent { Roi = "power LED", FromSeconds = 9.0, ToSeconds = 9.6 } } };
        Assert.True(ClipScorer.Score(new ScriptedSource(Script), "synthetic", new[] { led }, truth, learnFrames: 10).Passed);
        var unscored = ClipScorer.Score(new ScriptedSource(Script), "synthetic", new[] { led }, null, learnFrames: 10);
        Assert.False(unscored.Scored);
        Assert.Equal(4, unscored.Episodes.Count);
    }

    [Fact]
    public void A_clip_on_disk_scores_through_the_same_path_and_the_events_file_round_trips()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-clip-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var led = new RoiConfig { Name = "power LED", X = 0.4, Y = 0.4, W = 0.1, H = 0.1, Type = RoiType.LedState };
            var px = led.PixelRect(W, H);
            var clip = Path.Combine(dir, "bench.avi");
            using (var w = new VideoWriter(clip, FourCC.MJPG, 10, new Size(W, H)))
            {
                Assert.True(w.IsOpened());
                for (var n = 0; n < 80; n++)
                {
                    var t = n / 10.0;
                    var lit = t < 1.0 ? n % 2 == 1 : !(t is >= 4 and < 6);
                    using var g = Frame(20, lit ? px : null, 220);
                    using var bgr = new Mat();
                    Cv2.CvtColor(g, bgr, ColorConversionCodes.GRAY2BGR);
                    w.Write(bgr);
                }
            }
            var events = Path.Combine(dir, "bench.events.json");
            new ClipExpectations { Notes = "synthetic", Events = { new ExpectedEvent { Roi = "power LED", FromSeconds = 4.0, ToSeconds = 6.5 } } }.Save(events);
            var loaded = ClipExpectations.Load(events);
            Assert.Equal("synthetic", loaded.Notes);

            var score = ClipScorer.Score(clip, new[] { led }, loaded, learnFrames: 10);
            Assert.Equal(80, score.Frames);
            Assert.True(score.Passed, score.Describe());
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, true);
        }
    }
}
