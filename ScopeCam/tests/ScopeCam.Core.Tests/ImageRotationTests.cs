using OpenCvSharp;
using ScopeCam.Core;

namespace ScopeCam.Core.Tests;

public class ImageRotationTests
{
    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 90)]
    [InlineData(270, -90)]
    [InlineData(-180, 180)]
    [InlineData(540, 180)]
    [InlineData(-370, -10)]
    public void Angles_are_kept_between_minus_180_and_180(double input, double expected) =>
        Assert.Equal(expected, ImageRotation.Normalize(input), 9);

    [Fact]
    public void A_quarter_turn_swaps_width_and_height_exactly()
    {
        Assert.Equal((200.0, 400.0), ImageRotation.RotatedSize(400, 200, 90));
        Assert.Equal((400.0, 200.0), ImageRotation.RotatedSize(400, 200, 180));
    }

    [Fact]
    public void Clockwise_quarter_turn_takes_the_left_edge_to_the_top()
    {
        var (x, y) = ImageRotation.ToRotated(0, 100, 400, 200, 90);
        Assert.Equal(100, x, 6);
        Assert.Equal(0, y, 6);
    }

    [Theory]
    [InlineData(37)]
    [InlineData(-120)]
    [InlineData(90)]
    public void To_and_from_the_rotated_box_round_trip(double degrees)
    {
        var (rx, ry) = ImageRotation.ToRotated(123, 45, 640, 480, degrees);
        var (x, y) = ImageRotation.FromRotated(rx, ry, 640, 480, degrees);
        Assert.Equal(123, x, 6);
        Assert.Equal(45, y, 6);
    }

    [Fact]
    public void Render_rotates_the_display()
    {
        // Left half white: turned a quarter clockwise, the white half is at the top.
        using var image = new Mat(200, 400, MatType.CV_8UC3, Scalar.Black);
        using (var left = new Mat(image, new Rect(0, 0, 200, 200)))
        {
            left.SetTo(Scalar.White);
        }

        using var view = ViewRenderer.Render(image, ViewTransform.Fit, 200, 400, 90);
        Assert.Equal(255, view.At<Vec3b>(50, 100).Item0);
        Assert.Equal(0, view.At<Vec3b>(350, 100).Item0);

        // Half a turn: white on the right.
        using var half = ViewRenderer.Render(image, ViewTransform.Fit, 400, 200, 180);
        Assert.Equal(0, half.At<Vec3b>(100, 50).Item0);
        Assert.Equal(255, half.At<Vec3b>(100, 350).Item0);
    }

    [Fact]
    public void Render_shrinks_before_rotating_when_zoomed_out()
    {
        using var image = new Mat(2000, 4000, MatType.CV_8UC3, Scalar.White);
        using var view = ViewRenderer.Render(image, ViewTransform.Fit, 400, 400, 45);
        Assert.Equal(255, view.At<Vec3b>(200, 200).Item0); // the middle is picture
        Assert.Equal(0, view.At<Vec3b>(2, 2).Item0);       // a corner is outside it
    }
}
