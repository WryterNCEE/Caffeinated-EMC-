using Caffeinated.Video;
using OpenCvSharp;

namespace Caffeinated.Tests;

public class VideoPlayerTests
{
    [Fact]
    public void Demo_source_produces_frames_in_both_health_states()
    {
        using var demo = new DemoSource();
        using var frame = new Mat();

        Assert.True(demo.TryRead(frame));
        Assert.False(frame.Empty());
        Assert.Equal(640, frame.Width);

        demo.Healthy = false; // the "EUT failed" act still renders frames
        Assert.True(demo.TryRead(frame));
        Assert.False(frame.Empty());
    }

    [Fact]
    public void Player_opens_a_recorded_clip_and_seeks_by_frame()
    {
        var dir = Path.Combine(Path.GetTempPath(), "caffeinated-player-" + Guid.NewGuid().ToString("N"));
        try
        {
            // record a clip through the same path that runs use
            using (var buffer = new ClipBuffer(preRollSeconds: 10))
            {
                using var frame = new Mat(new Size(320, 240), MatType.CV_8UC3, new Scalar(50, 50, 50));
                for (var i = 0; i < 12; i++) buffer.Push(frame);
                Assert.NotNull(buffer.BeginClip(dir, "test", fps: 15, postRollFrames: 4));
                for (var i = 0; i < 4; i++) buffer.Push(frame); // post-roll closes the clip
            }

            var clip = Directory.EnumerateFiles(dir, "*.avi").Single();
            using var player = new VideoPlayer(clip);
            Assert.True(player.FrameCount >= 12, $"expected >=12 frames, got {player.FrameCount}");
            Assert.True(player.Fps > 0);

            using var read = new Mat();
            Assert.True(player.ReadFrameAt(0, read));                       // first
            Assert.True(player.ReadFrameAt(player.FrameCount / 2, read));   // seek middle
            Assert.True(player.ReadFrameAt(player.FrameCount - 1, read));   // last
            Assert.False(player.ReadFrameAt(player.FrameCount, read));      // past the end
            Assert.False(player.ReadFrameAt(-1, read));
        }
        finally { Directory.Delete(dir, recursive: true); }
    }
}
