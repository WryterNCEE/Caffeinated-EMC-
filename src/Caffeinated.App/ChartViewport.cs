namespace Caffeinated.App;

/// <summary>
/// The part of a log-frequency chart that is shown: the full range (the band), the range in view, and an optional level
/// range (null = the chart fits the data). This is plain arithmetic, so a test can check the zoom rules without a window.
/// A zoom keeps the frequency at the pointer where it is. Nothing zooms out to more than the full range, and nothing
/// zooms in to less than a span of <see cref="MinSpanRatio"/>.
/// </summary>
public sealed class ChartViewport
{
    /// <summary>The narrowest view, as hi/lo: approximately ±0.05 %, which is a small number of points of the finest scan.</summary>
    public const double MinSpanRatio = 1.001;

    public double FullLo { get; private set; } = 30e6;
    public double FullHi { get; private set; } = 1e9;
    public double Lo { get; private set; } = 30e6;
    public double Hi { get; private set; } = 1e9;
    public double? YLo { get; private set; }
    public double? YHi { get; private set; }

    public bool IsZoomed => Lo > FullLo * (1 + 1e-9) || Hi < FullHi * (1 - 1e-9) || YLo is not null;

    /// <summary>The full range; a change of it resets the view (a different band is a different chart).</summary>
    public void SetFull(double lo, double hi)
    {
        if (!(hi > lo) || !(lo > 0)) return;
        if (Math.Abs(lo - FullLo) < 1e-9 * lo && Math.Abs(hi - FullHi) < 1e-9 * hi) return;
        (FullLo, FullHi) = (lo, hi);
        Reset();
    }

    public void Reset()
    {
        (Lo, Hi) = (FullLo, FullHi);
        (YLo, YHi) = (null, null);
    }

    /// <summary>Zooms in (factor &lt; 1) or out around <paramref name="hz"/>, which stays at the same position across the chart.</summary>
    public void ZoomAt(double hz, double factor)
    {
        if (!(factor > 0) || !(hz > 0)) return;
        var lo = Math.Log10(Lo); var hi = Math.Log10(Hi); var at = Math.Clamp(Math.Log10(hz), lo, hi);
        var span = Math.Max((hi - lo) * factor, Math.Log10(MinSpanRatio));
        span = Math.Min(span, Math.Log10(FullHi) - Math.Log10(FullLo));
        var frac = (at - lo) / (hi - lo);
        Set(at - frac * span, at + (1 - frac) * span);
    }

    /// <summary>The view between two frequencies (in any sequence), and between two levels if the caller gives the two levels.</summary>
    public void ZoomBox(double hz1, double hz2, double? db1 = null, double? db2 = null)
    {
        if (!(hz1 > 0) || !(hz2 > 0)) return;
        var (a, b) = (Math.Log10(Math.Min(hz1, hz2)), Math.Log10(Math.Max(hz1, hz2)));
        if (b - a < Math.Log10(MinSpanRatio)) { var mid = (a + b) / 2; var half = Math.Log10(MinSpanRatio) / 2; (a, b) = (mid - half, mid + half); }
        Set(a, b);
        if (db1 is { } y1 && db2 is { } y2 && Math.Abs(y1 - y2) >= 1) (YLo, YHi) = (Math.Min(y1, y2), Math.Max(y1, y2));
    }

    /// <summary>Centres the view on <paramref name="hz"/>, with a width of <paramref name="ratio"/> (hi/lo).</summary>
    public void ZoomTo(double hz, double ratio = 1.1)
    {
        if (!(hz > 0) || !(ratio > 1)) return;
        var half = Math.Log10(Math.Max(ratio, MinSpanRatio)) / 2;
        Set(Math.Log10(hz) - half, Math.Log10(hz) + half);
    }

    /// <summary>Moves the view by a fraction of its own width (positive = in the direction of higher frequencies), never out of the full range.</summary>
    public void Pan(double fraction)
    {
        var lo = Math.Log10(Lo); var hi = Math.Log10(Hi);
        var by = (hi - lo) * fraction;
        Set(lo + by, hi + by);
    }

    /// <summary>Zooms the level axis around <paramref name="dbAt"/>; <paramref name="autoLo"/>/<paramref name="autoHi"/> are the fitted range from which it starts.</summary>
    public void ZoomY(double dbAt, double factor, double autoLo, double autoHi)
    {
        var (lo, hi) = (YLo ?? autoLo, YHi ?? autoHi);
        if (!(hi > lo) || !(factor > 0)) return;
        var at = Math.Clamp(dbAt, lo, hi);
        var span = Math.Clamp((hi - lo) * factor, 2, 400);
        var frac = (at - lo) / (hi - lo);
        (YLo, YHi) = (at - frac * span, at + (1 - frac) * span);
    }

    /// <summary>Moves the level axis by a fraction of its height (positive = up).</summary>
    public void PanY(double fraction, double autoLo, double autoHi)
    {
        var (lo, hi) = (YLo ?? autoLo, YHi ?? autoHi);
        var by = (hi - lo) * fraction;
        (YLo, YHi) = (lo + by, hi + by);
    }

    /// <summary>The frequency at a fraction (0–1) across the view.</summary>
    public double HzAt(double fraction) => Math.Pow(10, Math.Log10(Lo) + fraction * (Math.Log10(Hi) - Math.Log10(Lo)));

    /// <summary>The position of a frequency across the view (0–1; if the frequency is out of the view, the value is out of that range).</summary>
    public double FractionOf(double hz) => (Math.Log10(hz) - Math.Log10(Lo)) / (Math.Log10(Hi) - Math.Log10(Lo));

    /// <summary>
    /// A log range. If the range would go past an edge, the method moves it into the full range. If the range is wider than the
    /// full range, the method clips it to the full range.
    /// </summary>
    private void Set(double logLo, double logHi)
    {
        var (fLo, fHi) = (Math.Log10(FullLo), Math.Log10(FullHi));
        var span = Math.Min(logHi - logLo, fHi - fLo);
        if (logLo < fLo) (logLo, logHi) = (fLo, fLo + span);
        if (logHi > fHi) (logLo, logHi) = (fHi - span, fHi);
        (Lo, Hi) = (Math.Pow(10, logLo), Math.Pow(10, logHi));
    }
}
