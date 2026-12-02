using Caffeinated.Core;
using Caffeinated.Video;
using OpenCvSharp;

namespace Caffeinated.Tests;

/// <summary>
/// The camera between two frames, and the ring of stored frames. Wide frames are stored scaled.
/// </summary>
public class VideoEvidenceTests
{
    /// <summary>720p frames with a tick counter drawn in them, so that it is possible to tell one picture from a different picture.</summary>
    private sealed class WideSource : IFrameSource
    {
        public int Tick;
        public volatile bool Stop;
        public string Name => "wide";
        public double Fps => 30;
        public bool TryRead(Mat frame)
        {
            Thread.Sleep(5);
            if (Stop) return false;
            Tick++;
            using var f = new Mat(new Size(1280, 720), MatType.CV_8UC3, new Scalar(40, 40, 40));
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
            Assert.True(sw.ElapsedMilliseconds < timeoutMs, "timed out waiting for the video worker");
            Thread.Sleep(20);
        }
    }

    [Fact]
    public void A_sample_between_two_frames_carries_the_last_reading_and_a_quiet_camera_goes_inconclusive_in_time()
    {
        var cfg = new VideoChannelConfig { Name = "cam", LearnFrames = 3, NoFrameTimeoutMs = 300,
            Rois = { new RoiConfig { Name = "led", X = 0.1, Y = 0.1, W = 0.2, H = 0.2, Type = RoiType.Motion, MotionExpect = MotionExpect.Still } } };
        var source = new WideSource();
        using var channel = new VideoMonitorChannel(cfg, source);
        channel.Start();
        WaitFor(() => channel.FramesProcessed > 10);
        source.Stop = true;
        Thread.Sleep(60);
        channel.Sample(); // clears the frames that were counted up to now
        var between = channel.Sample();
        Assert.Equal(EutVerdict.Ok, between.Verdict);
        Assert.Contains("no new frame", between.Detail);
        Thread.Sleep(400);
        var quiet = channel.Sample();
        Assert.Equal(EutVerdict.Inconclusive, quiet.Verdict);
        Assert.Contains("camera glitch is not EUT evidence", quiet.Detail);
    }

    [Fact]
    public void The_ring_gives_the_frame_nearest_before_a_moment_and_scales_wide_frames()
    {
        using var ring = new ClipBuffer(preRollSeconds: 10, maxWidth: 320);
        using var frame = new Mat(new Size(1280, 720), MatType.CV_8UC3, new Scalar(10, 10, 10));
        ring.Push(frame);
        var t1 = DateTimeOffset.UtcNow;
        Thread.Sleep(30);
        frame.SetTo(new Scalar(200, 200, 200));
        ring.Push(frame);
        Assert.Equal(2, ring.Count);

        var before = ring.SnapshotAt(t1)!.Value;
        var latest = ring.Latest()!.Value;
        Assert.True(before.At <= t1 && latest.At > t1);
        using var decoded = Cv2.ImDecode(latest.Jpeg, ImreadModes.Color);
        Assert.Equal(new Size(320, 180), decoded.Size());
        Assert.True(latest.Jpeg.Length < 40_000, $"a 320-wide flat JPEG should be small, was {latest.Jpeg.Length} bytes");

        // a moment before anything was buffered gives the oldest frame and not nothing
        Assert.Equal(before.At, ring.SnapshotAt(t1.AddMinutes(-1))!.Value.At);
    }

    [Fact]
    public void MaxWidth_zero_keeps_frames_as_captured()
    {
        using var ring = new ClipBuffer(preRollSeconds: 10, maxWidth: 0);
        using var frame = new Mat(new Size(1280, 720), MatType.CV_8UC3, new Scalar(10, 10, 10));
        ring.Push(frame);
        using var decoded = Cv2.ImDecode(ring.Latest()!.Value.Jpeg, ImreadModes.Color);
        Assert.Equal(new Size(1280, 720), decoded.Size());
    }
}
