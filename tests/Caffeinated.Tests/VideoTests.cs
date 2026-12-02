using Caffeinated.Core;
using Caffeinated.Video;
using Caffeinated.Drivers;
using OpenCvSharp;

namespace Caffeinated.Tests;

public class VideoDetectionTests
{
    private const int W = 320, H = 240;

    /// <summary>A grayscale frame with a uniform background and an optional bright block.</summary>
    private static Mat Frame(byte background, Rect? block = null, byte blockValue = 200)
    {
        var m = new Mat(new Size(W, H), MatType.CV_8UC1, new Scalar(background));
        if (block is { } b) m.Rectangle(b, new Scalar(blockValue), thickness: -1);
        return m;
    }

    private static readonly RoiConfig CenterRoi = new()
    {
        Name = "roi", X = 0.25, Y = 0.25, W = 0.5, H = 0.5
    };

    private static Rect CenterPx => CenterRoi.PixelRect(W, H); // 80,60,160,120

    [Fact]
    public void Led_change_needs_two_frame_confirm_then_fails()
    {
        // a small ROI (1% of frame), the same as a real LED. When it toggles, that must not read as a
        // global exposure change
        var cfg = new RoiConfig { Name = "led", X = 0.4, Y = 0.4, W = 0.1, H = 0.1, Type = RoiType.LedState };
        var ledPx = cfg.PixelRect(W, H);
        var det = new RoiDetector(cfg, learnFrames: 10);

        // learning: the LED blinks normally → the p20/p80 thresholds bracket dark/bright
        for (var i = 0; i < 10; i++)
        {
            using var f = Frame(20, i % 2 == 0 ? ledPx : null, 220);
            det.Update(f);
        }
        Assert.False(det.Learning);

        // settle bright, then go dark: the first frame is unconfirmed, the second confirms
        using var on = Frame(20, ledPx, 220);
        det.Update(on); det.Update(on);

        using var off1 = Frame(20);
        var pending = det.Update(off1);
        Assert.Equal(EutVerdict.Ok, pending.Verdict);
        Assert.Contains("unconfirmed", pending.Detail);

        using var off2 = Frame(20);
        var confirmed = det.Update(off2);
        Assert.Equal(EutVerdict.Fail, confirmed.Verdict);
        Assert.Contains("OFF", confirmed.Detail);
    }

    [Fact]
    public void Still_roi_flags_new_motion_but_not_exposure_spikes()
    {
        var cfg = new RoiConfig { Name = "still", X = 0.25, Y = 0.25, W = 0.5, H = 0.5, Type = RoiType.Motion, MotionExpect = MotionExpect.Still };
        var det = new RoiDetector(cfg, learnFrames: 10);

        for (var i = 0; i < 10; i++) { using var f = Frame(60); det.Update(f); }

        // a global brightness jump (AGC/exposure) must be ignored, not flagged (§10.6.6)
        using var bright = Frame(120);
        var spike = det.Update(bright);
        Assert.Equal(EutVerdict.Ok, spike.Verdict);
        Assert.Contains("exposure spike", spike.Detail);
        using var settle = Frame(120); det.Update(settle); using var settle2 = Frame(120); det.Update(settle2);

        // real motion inside the ROI: the block moves between positions → confirmed fail on the 2nd frame
        using var m1 = Frame(120, new Rect(90, 70, 40, 30));
        det.Update(m1);
        using var m2 = Frame(120, new Rect(150, 110, 40, 30));
        var fail = det.Update(m2);
        Assert.Equal(EutVerdict.Fail, fail.Verdict);
        Assert.Contains("unexpected motion", fail.Detail);
    }

    [Fact]
    public void Active_roi_flags_stopped_motion()
    {
        var cfg = new RoiConfig { Name = "fan", X = 0.25, Y = 0.25, W = 0.5, H = 0.5, Type = RoiType.Motion, MotionExpect = MotionExpect.Active };
        var det = new RoiDetector(cfg, learnFrames: 12);

        // learning: constant strong motion (the block alternates position every frame)
        for (var i = 0; i < 12; i++)
        {
            using var f = Frame(60, i % 2 == 0 ? new Rect(90, 70, 60, 40) : new Rect(130, 110, 60, 40));
            det.Update(f);
        }

        // the fan stops: static frames → the activity decreases suddenly → confirmed fail
        using var s1 = Frame(60, new Rect(90, 70, 60, 40)); det.Update(s1);
        using var s2 = Frame(60, new Rect(90, 70, 60, 40)); det.Update(s2);
        using var s3 = Frame(60, new Rect(90, 70, 60, 40));
        var fail = det.Update(s3);
        Assert.Equal(EutVerdict.Fail, fail.Verdict);
        Assert.Contains("stopped", fail.Detail);
    }

    [Fact]
    public void Display_roi_flags_content_change_against_learned_reference()
    {
        var cfg = new RoiConfig { Name = "lcd", X = 0.25, Y = 0.25, W = 0.5, H = 0.5, Type = RoiType.DisplayChange };
        var det = new RoiDetector(cfg, learnFrames: 8);

        for (var i = 0; i < 8; i++) { using var f = Frame(60, new Rect(100, 80, 60, 40), 180); det.Update(f); }

        // the display goes blank (the block is gone): two frames to confirm
        using var b1 = Frame(60); det.Update(b1);
        using var b2 = Frame(60);
        var fail = det.Update(b2);
        Assert.Equal(EutVerdict.Fail, fail.Verdict);
        Assert.Contains("display changed", fail.Detail);
    }
}

public class VideoChannelTests
{
    /// <summary>A scripted frame source with phases that the test can switch.</summary>
    private sealed class FakeSource : IFrameSource
    {
        public enum Phase { Static, Moving, Dry }
        public volatile Phase Mode = Phase.Static;
        private int _tick;

        public string Name => "fake";
        public double Fps => 30;

        public bool TryRead(Mat frame)
        {
            if (Mode == Phase.Dry) return false;
            Thread.Sleep(2);
            _tick++;
            using var f = new Mat(new Size(320, 240), MatType.CV_8UC3, new Scalar(60, 60, 60));
            if (Mode == Phase.Moving)
                f.Rectangle(_tick % 2 == 0 ? new Rect(90, 70, 40, 30) : new Rect(150, 110, 40, 30),
                    new Scalar(220, 220, 220), thickness: -1);
            f.CopyTo(frame);
            return true;
        }

        public void Dispose() { }
    }

    private static void WaitFor(Func<bool> condition, int timeoutMs = 5000)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(sw.ElapsedMilliseconds < timeoutMs, "timed out waiting for video worker");
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void Channel_learns_flags_motion_writes_clip_and_guards_camera_health()
    {
        var clipDir = Path.Combine(Path.GetTempPath(), "caffeinated-clips-" + Guid.NewGuid().ToString("N"));
        var source = new FakeSource();
        var cfg = new VideoChannelConfig
        {
            Name = "cam",
            LearnFrames = 10,
            PreRollSeconds = 2,
            PostRollSeconds = 0.2,
            ClipDirectory = clipDir,
            Rois = { new RoiConfig { Name = "bench", X = 0.25, Y = 0.25, W = 0.5, H = 0.5, Type = RoiType.Motion, MotionExpect = MotionExpect.Still } }
        };

        try
        {
        using (var channel = new VideoMonitorChannel(cfg, source))
        {
            channel.Start();

            WaitFor(() => channel.FramesProcessed > 20);
            var healthy = channel.Sample();
            Assert.Equal(EutVerdict.Ok, healthy.Verdict);

            source.Mode = FakeSource.Phase.Moving;
            var before = channel.FramesProcessed;
            WaitFor(() => channel.FramesProcessed > before + 10);
            var fail = channel.Sample();
            Assert.Equal(EutVerdict.Fail, fail.Verdict);
            Assert.Contains("unexpected motion", fail.Detail);
            Assert.Contains("clip:", fail.Detail);

            source.Mode = FakeSource.Phase.Dry;
            // the first sample after the switch can still count frames that are in transit; a dwell with none is inconclusive
            ChannelSample dry = channel.Sample();
            WaitFor(() => (dry = channel.Sample()).Verdict == EutVerdict.Inconclusive);
            Assert.Contains("camera glitch is not EUT evidence", dry.Detail);
        }

        // the evidence clip exists and decodes
        var clip = Directory.EnumerateFiles(clipDir, "*.avi").FirstOrDefault();
        Assert.NotNull(clip);
        using var check = new VideoCapture(clip!);
        Assert.True(check.IsOpened());
        Assert.True(check.FrameCount > 0, "clip has no frames");
        }
        finally
        {
            if (Directory.Exists(clipDir)) Directory.Delete(clipDir, recursive: true);
        }
    }
}

public class VideoFaultTests
{
    private sealed class BrokenSource : IFrameSource
    {
        public string Name => "broken camera";
        public double Fps => 30;
        public bool TryRead(Mat frame) => throw new InvalidOperationException("driver lost the device");
        public void Dispose() { }
    }

    [Fact]
    public void A_capture_thread_that_fails_makes_the_channel_inconclusive_and_the_process_lives()
    {
        using var channel = new VideoMonitorChannel(new VideoChannelConfig { Name = "cam" }, new BrokenSource());
        channel.Start();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        ChannelSample sample;
        do { Thread.Sleep(20); sample = channel.Sample(); }
        while (!sample.Detail.Contains("capture stopped") && DateTime.UtcNow < deadline);

        // before the correction, the exception stopped the process (during a run, with RF keyed)
        Assert.Equal(EutVerdict.Inconclusive, sample.Verdict);
        Assert.Contains("driver lost the device", sample.Detail);
    }
}

/// <summary>
/// Roadmap A-6: cameras by name, and a capture worker that owns its camera. The worker opens the camera (never
/// the caller's thread), and the worker releases it, in every way that the channel can stop.
/// </summary>
public class CameraOwnershipTests
{
    private sealed class TrackedSource : IFrameSource
    {
        public int? DisposedOn;
        public string Name => "tracked";
        public double Fps => 30;
        public bool TryRead(Mat frame)
        {
            Thread.Sleep(2);
            using var f = new Mat(new Size(64, 48), MatType.CV_8UC3, new Scalar(50, 50, 50));
            f.CopyTo(frame);
            return true;
        }
        public void Dispose() => DisposedOn = Environment.CurrentManagedThreadId;
    }

    [Fact]
    public void Two_identical_cameras_get_their_own_names_and_a_stored_choice_resolves_by_name_or_old_index()
    {
        var cams = CameraCatalog.Unique(new[] { "USB Camera", "Integrated Webcam", "usb camera", " " });
        Assert.Equal(new[] { "USB Camera", "Integrated Webcam", "usb camera #2", "Camera" }, cams.Select(c => c.Name));
        Assert.Equal(new[] { 0, 1, 2, 3 }, cams.Select(c => c.Index));

        Assert.True(CameraCatalog.Resolve("demo", cams).IsDemo);
        Assert.True(CameraCatalog.Resolve("", cams).IsDemo);
        var second = CameraCatalog.Resolve("USB CAMERA #2", cams);
        Assert.Equal(2, second.Index);
        Assert.Null(second.Problem);
        var old = CameraCatalog.Resolve("1", cams);                // a layout that was saved before names
        Assert.Equal(1, old.Index);
        Assert.Equal("Integrated Webcam", old.Name);
        var gone = CameraCatalog.Resolve("Bench cam", cams);
        Assert.Null(gone.Index);
        Assert.Contains("not connected", gone.Problem);
        Assert.Contains("'Integrated Webcam'", gone.Problem);

        Assert.NotNull(CameraCatalog.List());                     // the list never throws, for any cameras that this PC has
        Assert.IsType<DemoSource>(CameraCatalog.Open("demo"));
        Assert.Throws<InvalidOperationException>(() => CameraCatalog.Open("no such camera " + Guid.NewGuid()));
    }

    [Fact]
    public void The_worker_opens_the_camera_and_releases_it_on_its_own_thread()
    {
        var source = new TrackedSource();
        int? openedOn = null;
        var channel = new VideoMonitorChannel(new VideoChannelConfig { Name = "cam" },
            () => { openedOn = Environment.CurrentManagedThreadId; return source; }, "webcam:tracked");
        channel.Start();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (channel.FramesProcessed < 5 && DateTime.UtcNow < deadline) Thread.Sleep(10);
        channel.Dispose();

        Assert.NotNull(openedOn);
        Assert.NotEqual(Environment.CurrentManagedThreadId, openedOn);      // not the caller's (the UI) thread
        Assert.Equal(channel.WorkerThreadId, openedOn);
        Assert.Equal(channel.WorkerThreadId, source.DisposedOn);            // released by the worker that opened it
        Assert.True(channel.Released);
    }

    [Fact]
    public void A_camera_that_does_not_open_makes_the_channel_inconclusive_with_the_reason()
    {
        using var channel = new VideoMonitorChannel(new VideoChannelConfig { Name = "cam" },
            () => throw new InvalidOperationException("Camera 'Bench cam' is not connected (connected: none)."), "webcam:Bench cam");
        channel.Start();
        var deadline = DateTime.UtcNow.AddSeconds(5);
        ChannelSample sample;
        do { Thread.Sleep(20); sample = channel.Sample(); }
        while (!sample.Detail.Contains("did not open") && DateTime.UtcNow < deadline);

        Assert.Equal(EutVerdict.Inconclusive, sample.Verdict);
        Assert.StartsWith("webcam:Bench cam: capture stopped — the camera did not open", sample.Detail);
        Assert.Contains("not connected", sample.Detail);
    }
}
