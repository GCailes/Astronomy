using OpenCvSharp;
using ScopeCam.Core;

namespace ScopeCam.Core.Tests;

public class ViewTransformTests
{
    // A 4K camera in a 1920 × 1080 view: it fits at half size.
    private const double Iw = 3840, Ih = 2160, Vw = 1920, Vh = 1080;

    [Fact]
    public void Fit_shows_the_whole_picture()
    {
        var g = ViewTransform.Fit.Layout(Iw, Ih, Vw, Vh);
        Assert.Equal(0.5, g.Scale, 6);
        Assert.Equal(new ViewRect(0, 0, Iw, Ih), g.Source);
        Assert.Equal(new ViewRect(0, 0, Vw, Vh), g.Destination);
    }

    [Fact]
    public void A_narrower_picture_is_centred_with_bars()
    {
        var g = ViewTransform.Fit.Layout(1000, 1000, 2000, 1000);
        Assert.Equal(1.0, g.Scale, 6);
        Assert.Equal(500, g.Destination.X, 6);
        Assert.Equal(1000, g.Destination.Width, 6);
    }

    [Fact]
    public void Zoom_keeps_the_point_under_the_mouse_still()
    {
        var t = ViewTransform.Fit.ZoomAt(2, 400, 300, Iw, Ih, Vw, Vh);
        var before = ViewTransform.Fit.Layout(Iw, Ih, Vw, Vh).ViewToImage(400, 300);
        var after = t.Layout(Iw, Ih, Vw, Vh).ViewToImage(400, 300);
        Assert.Equal(2, t.Zoom, 6);
        Assert.Equal(before.X, after.X, 6);
        Assert.Equal(before.Y, after.Y, 6);
    }

    [Fact]
    public void Zoom_never_goes_below_fit_or_above_eight_screen_pixels_per_camera_pixel()
    {
        Assert.Equal(1, ViewTransform.Fit.ZoomBy(0.25, Iw, Ih, Vw, Vh).Zoom, 6);
        var max = ViewTransform.Fit.ZoomBy(1000, Iw, Ih, Vw, Vh);
        Assert.Equal(8, max.Layout(Iw, Ih, Vw, Vh).Scale, 6);
    }

    [Fact]
    public void Panning_stops_at_the_edge_of_the_picture()
    {
        var t = ViewTransform.Fit.ZoomBy(2, Iw, Ih, Vw, Vh).PanBy(100_000, 100_000, Iw, Ih, Vw, Vh);
        var g = t.Layout(Iw, Ih, Vw, Vh);
        Assert.Equal(0, g.Source.X, 6);
        Assert.Equal(0, g.Source.Y, 6);
        Assert.Equal(0.25, t.CenterX, 6);
    }

    [Fact]
    public void Panning_at_fit_does_nothing()
    {
        Assert.Equal(ViewTransform.Fit, ViewTransform.Fit.PanBy(50, 50, Iw, Ih, Vw, Vh));
    }

    [Fact]
    public void Recentre_keeps_the_zoom()
    {
        var t = ViewTransform.Fit.ZoomAt(4, 10, 10, Iw, Ih, Vw, Vh).Recentre();
        Assert.Equal(4, t.Zoom, 6);
        Assert.Equal(0.5, t.CenterX);
        Assert.Equal(0.5, t.CenterY);
    }

    [Fact]
    public void Actual_pixels_is_one_to_one()
    {
        var t = ViewTransform.Fit.ActualPixels(Iw, Ih, Vw, Vh);
        Assert.Equal(1, t.Layout(Iw, Ih, Vw, Vh).Scale, 6);
    }

    [Fact]
    public void Render_cuts_out_the_visible_part_at_view_size()
    {
        // Left half white, right half black: zoomed 2× on the left quarter, the view is all white.
        using var image = new Mat(200, 400, MatType.CV_8UC3, Scalar.Black);
        using (var left = new Mat(image, new Rect(0, 0, 200, 200)))
        {
            left.SetTo(Scalar.White);
        }

        var t = new ViewTransform(2, 0.25, 0.5);
        using var view = ViewRenderer.Render(image, t, 400, 200);
        Assert.Equal(400, view.Width);
        Assert.Equal(200, view.Height);
        Assert.Equal(255, view.At<Vec3b>(100, 10).Item0);
        Assert.Equal(255, view.At<Vec3b>(100, 390).Item0);

        using var fit = ViewRenderer.Render(image, ViewTransform.Fit, 400, 200);
        Assert.Equal(255, fit.At<Vec3b>(100, 10).Item0);
        Assert.Equal(0, fit.At<Vec3b>(100, 390).Item0);
    }
}
