using Caffeinated.Core;
using Caffeinated.Video;
using OpenCvSharp;

namespace Caffeinated.Tests;

/// <summary>
/// The LED region of the video monitor, from the 2026-10-05 review. An LED that did not blink
/// while the detector learned is judged against the level that it was at, in the two directions. It
/// stays a finding for as long as it is away from that level.
/// </summary>
public class VideoReviewTests
{
    private const int W = 320, H = 240;

    private static Mat Frame(byte background, Rect? block = null, byte blockValue = 220)
    {
        var m = new Mat(new Size(W, H), MatType.CV_8UC1, new Scalar(background));
        if (block is { } b) m.Rectangle(b, new Scalar(blockValue), thickness: -1);
        return m;
    }

    // a small region (1 % of the frame), the same as a real LED: when it goes out, that is not a change of exposure
    private static RoiConfig Led(bool failOnChange = true) =>
        new() { Name = "power", X = 0.4, Y = 0.4, W = 0.1, H = 0.1, Type = RoiType.LedState, FailOnChange = failOnChange };

    private static RoiReading Show(RoiDetector det, bool lit)
    {
        using var f = Frame(20, lit ? det.Config.PixelRect(W, H) : null);
        return det.Update(f);
    }

    [Fact]
    public void A_steady_lit_LED_going_dark_is_seen_and_stays_a_failure_while_it_is_dark()
    {
        var det = new RoiDetector(Led(), learnFrames: 10);
        for (var i = 0; i < 10; i++) Show(det, lit: true);          // the power LED, on, as it should be
        Assert.False(det.Learning);
        Assert.Equal(EutVerdict.Ok, Show(det, lit: true).Verdict);

        // the EUT fails: the first dark frame is unconfirmed, the second is the finding
        var first = Show(det, lit: false);
        Assert.Equal(EutVerdict.Ok, first.Verdict);
        Assert.Contains("unconfirmed", first.Detail);
        var second = Show(det, lit: false);
        Assert.Equal(EutVerdict.Fail, second.Verdict);
        Assert.Contains("went dark", second.Detail);

        // and it is still dark at the next point, and at the point after that: still a failure, not "Ok" again
        for (var i = 0; i < 5; i++)
        {
            var still = Show(det, lit: false);
            Assert.Equal(EutVerdict.Fail, still.Verdict);
            Assert.Contains("still dark", still.Detail);
        }

        // it comes back: confirmed in two frames, then Ok. The recovery is not a second failure
        Assert.Equal(EutVerdict.Ok, Show(det, lit: true).Verdict);
        var back = Show(det, lit: true);
        Assert.Equal(EutVerdict.Ok, back.Verdict);
        Assert.Contains("back at its learned level", back.Detail);
        Assert.Equal("steady", Show(det, lit: true).Detail);
    }

    [Fact]
    public void A_steady_dark_LED_lighting_up_is_seen_too()
    {
        var det = new RoiDetector(Led(), learnFrames: 10);
        for (var i = 0; i < 10; i++) Show(det, lit: false);         // a fault LED, off, as it should be
        Assert.Equal(EutVerdict.Ok, Show(det, lit: false).Verdict);

        Show(det, lit: true);
        var lit = Show(det, lit: true);
        Assert.Equal(EutVerdict.Fail, lit.Verdict);
        Assert.Contains("went brighter", lit.Detail);
    }

    [Fact]
    public void A_region_that_only_logs_reports_the_change_as_degraded_not_failed()
    {
        var det = new RoiDetector(Led(failOnChange: false), learnFrames: 10);
        for (var i = 0; i < 10; i++) Show(det, lit: true);
        Show(det, lit: false);
        Assert.Equal(EutVerdict.Degraded, Show(det, lit: false).Verdict);
    }

    [Fact]
    public void A_flicker_of_one_frame_is_not_a_finding()
    {
        var det = new RoiDetector(Led(), learnFrames: 10);
        for (var i = 0; i < 10; i++) Show(det, lit: true);

        Assert.Equal(EutVerdict.Ok, Show(det, lit: false).Verdict); // one dark frame (a camera glitch)
        Assert.Equal(EutVerdict.Ok, Show(det, lit: true).Verdict);
        Assert.Equal(EutVerdict.Ok, Show(det, lit: true).Verdict);
    }
}
