using OpenCvSharp;

namespace Caffeinated.Video;

/// <summary>
/// Synthetic bench scene: a LED that blinks (bottom-left), an activity bar that moves
/// (right half), and a static "display" block (top-left). With it, a person can operate
/// the full video pipeline with no webcam attached (§10.6: prototypable at a desk).
/// The pace is ~30 fps.
/// </summary>
public sealed class DemoSource : IFrameSource
{
    private int _tick;

    public string Name => "demo";
    public double Fps => 30;

    /// <summary>If false, the bar stops and the LED does not blink: the "EUT failed" act.</summary>
    public volatile bool Healthy = true;

    /// <summary>
    /// If &gt; 0, the scene makes itself fail for ~3 s from this frame and then
    /// recovers. Thus a monitored demo run gives a real event and a real evidence
    /// clip, and it is not necessary for a person to touch anything.
    /// </summary>
    public int AutoFailAtTick { get; init; }

    public bool TryRead(Mat frame)
    {
        Thread.Sleep(33);
        _tick++;
        if (AutoFailAtTick > 0)
            Healthy = _tick < AutoFailAtTick || _tick >= AutoFailAtTick + 90;

        using var f = new Mat(new Size(640, 480), MatType.CV_8UC3, new Scalar(38, 40, 44));

        // "display": static block, top-left
        f.Rectangle(new Rect(40, 40, 180, 120), new Scalar(70, 90, 110), thickness: -1);
        f.PutText("EUT DISPLAY", new Point(52, 105), HersheyFonts.HersheySimplex, 0.5, new Scalar(190, 200, 210));

        // "LED": blinks at ~1 Hz while healthy, stays dark when not healthy
        var ledOn = Healthy && _tick % 30 < 15;
        f.Circle(new Point(80, 380), 18, ledOn ? new Scalar(60, 230, 90) : new Scalar(40, 60, 45), thickness: -1);

        // "activity": a bar that moves across the right half while healthy
        var x = Healthy ? 340 + (_tick * 6) % 240 : 400;
        f.Rectangle(new Rect(x, 200, 40, 120), new Scalar(200, 160, 60), thickness: -1);

        f.CopyTo(frame);
        return true;
    }

    public void Dispose() { }
}
