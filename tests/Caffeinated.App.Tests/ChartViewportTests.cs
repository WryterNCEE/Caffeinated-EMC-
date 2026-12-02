using Caffeinated.App;

namespace Caffeinated.App.Tests;

/// <summary>The zoom and pan arithmetic of the emissions chart, without a window.</summary>
public sealed class ChartViewportTests
{
    private static ChartViewport Band() { var v = new ChartViewport(); v.SetFull(30e6, 1e9); return v; }

    [Fact]
    public void A_zoom_keeps_the_frequency_under_the_pointer_where_it_was()
    {
        var v = Band();
        var before = v.FractionOf(200e6);
        v.ZoomAt(200e6, 0.5);
        Assert.Equal(before, v.FractionOf(200e6), 9);
        Assert.Equal(Math.Log10(1e9 / 30e6) / 2, Math.Log10(v.Hi / v.Lo), 9);
        Assert.True(v.IsZoomed);
    }

    [Fact]
    public void Nothing_zooms_out_past_the_band_or_in_past_the_narrowest_view()
    {
        var v = Band();
        v.ZoomAt(100e6, 3);
        Assert.Equal(30e6, v.Lo, 0);
        Assert.Equal(1e9, v.Hi, 0);
        Assert.False(v.IsZoomed);
        for (var i = 0; i < 100; i++) v.ZoomAt(100e6, 0.5);
        Assert.Equal(ChartViewport.MinSpanRatio, v.Hi / v.Lo, 6);
        Assert.InRange(100e6, v.Lo, v.Hi);
    }

    [Fact]
    public void A_box_zooms_to_its_frequencies_in_either_order_and_to_its_levels_only_when_given()
    {
        var v = Band();
        v.ZoomBox(300e6, 100e6);
        Assert.Equal((100e6, 300e6), (Math.Round(v.Lo), Math.Round(v.Hi)));
        Assert.Null(v.YLo);
        v.ZoomBox(100e6, 200e6, 60, 20);
        Assert.Equal((20.0, 60.0), (v.YLo, v.YHi));
        // if a box is narrower than the narrowest view, the viewport makes it wider around its middle
        v.ZoomBox(150e6, 150.001e6);
        Assert.Equal(ChartViewport.MinSpanRatio, v.Hi / v.Lo, 6);
    }

    [Fact]
    public void A_pan_slides_the_view_and_stops_at_the_edges_of_the_band()
    {
        var v = Band();
        v.ZoomBox(100e6, 200e6);
        v.Pan(1);
        Assert.Equal((200e6, 400e6), (Math.Round(v.Lo), Math.Round(v.Hi)));
        v.Pan(100);
        Assert.Equal(1e9, v.Hi, 0);
        Assert.Equal(2, v.Hi / v.Lo, 6); // the same width, moved to the end
        v.Pan(-100);
        Assert.Equal(30e6, v.Lo, 0);
    }

    [Fact]
    public void ZoomTo_centres_on_a_frequency_and_Reset_shows_the_whole_band_again()
    {
        var v = Band();
        v.ZoomTo(500e6, 1.1);
        Assert.Equal(500e6, Math.Sqrt(v.Lo * v.Hi), 0);
        Assert.Equal(1.1, v.Hi / v.Lo, 6);
        v.ZoomY(30, 0.5, 0, 80); // 30 dB stays at three-eighths of the height: 15–55
        Assert.Equal((15.0, 55.0), (v.YLo, v.YHi));
        v.Reset();
        Assert.False(v.IsZoomed);
        Assert.Equal((30e6, 1e9), (v.Lo, v.Hi));
        Assert.Null(v.YHi);
    }

    [Fact]
    public void Another_band_resets_the_view_and_the_same_band_again_does_not()
    {
        var v = Band();
        v.ZoomTo(500e6);
        v.SetFull(30e6, 1e9);
        Assert.True(v.IsZoomed);
        v.SetFull(1e9, 6e9);
        Assert.Equal((1e9, 6e9), (v.Lo, v.Hi));
        Assert.False(v.IsZoomed);
    }
}
