using OpenCvSharp;
using SkyCam.Presentation.Theming;

namespace SkyCam.Presentation.Tests;

public sealed class DisplayImageFilterTests
{
    [Fact]
    public void Red_tint_leaves_green_and_blue_at_zero_and_puts_luminance_in_red()
    {
        using var source = RandomBgr(64, 48, seed: 1);
        using var expected = new Mat();
        Cv2.CvtColor(source, expected, ColorConversionCodes.BGR2GRAY);
        using var result = new Mat();

        DisplayImageFilter.Apply(source, result, ImageTint.Red);

        Assert.Equal(MatType.CV_8UC3, result.Type());
        Assert.Equal(source.Size(), result.Size());
        var channels = Cv2.Split(result);
        try
        {
            Assert.Equal(0, Cv2.CountNonZero(channels[0])); // blue
            Assert.Equal(0, Cv2.CountNonZero(channels[1])); // green
            Assert.Equal(0, MaxAbsDifference(channels[2], expected)); // red = luminance
        }
        finally
        {
            foreach (var c in channels)
            {
                c.Dispose();
            }
        }
    }

    [Theory]
    [InlineData(0.5)]
    [InlineData(0.25)]
    [InlineData(0.05)]
    public void Red_tint_scales_luminance_by_brightness(double brightness)
    {
        using var source = RandomBgr(40, 30, seed: 2);
        using var gray = new Mat();
        Cv2.CvtColor(source, gray, ColorConversionCodes.BGR2GRAY);
        using var result = new Mat();

        DisplayImageFilter.Apply(source, result, ImageTint.Red, brightness);

        int rows = source.Rows, cols = source.Cols;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                var pixel = result.At<Vec3b>(y, x);
                Assert.Equal(0, pixel.Item0);
                Assert.Equal(0, pixel.Item1);
                Assert.InRange(pixel.Item2, Math.Floor(gray.At<byte>(y, x) * brightness), Math.Ceiling(gray.At<byte>(y, x) * brightness));
            }
        }
    }

    [Fact]
    public void Red_tint_preserves_relative_brightness_of_a_gradient()
    {
        using var source = new Mat(1, 256, MatType.CV_8UC1);
        for (var x = 0; x < 256; x++)
        {
            source.Set(0, x, (byte)x);
        }

        using var result = new Mat();
        DisplayImageFilter.Apply(source, result, ImageTint.Red);

        for (var x = 0; x < 256; x++)
        {
            Assert.Equal(new Vec3b(0, 0, (byte)x), result.At<Vec3b>(0, x));
        }
    }

    [Fact]
    public void Red_tint_accepts_bgra()
    {
        using var source = new Mat(4, 4, MatType.CV_8UC4, new Scalar(10, 200, 30, 255));
        using var result = new Mat();

        DisplayImageFilter.Apply(source, result, ImageTint.Red);

        var pixel = result.At<Vec3b>(2, 2);
        Assert.Equal(0, pixel.Item0);
        Assert.Equal(0, pixel.Item1);
        Assert.InRange(pixel.Item2, 127, 128); // 0.299*30 + 0.587*200 + 0.114*10 = 127.5
    }

    [Fact]
    public void Natural_tint_keeps_colour_and_converts_grey_to_bgr()
    {
        using var colour = RandomBgr(16, 16, seed: 3);
        using var same = new Mat();
        DisplayImageFilter.Apply(colour, same, ImageTint.Natural);
        Assert.Equal(0, MaxAbsDifference(colour, same));

        using var grey = new Mat(2, 2, MatType.CV_8UC1, Scalar.All(77));
        using var bgr = new Mat();
        DisplayImageFilter.Apply(grey, bgr, ImageTint.Natural);
        Assert.Equal(MatType.CV_8UC3, bgr.Type());
        Assert.Equal(new Vec3b(77, 77, 77), bgr.At<Vec3b>(1, 1));
    }

    [Fact]
    public void The_source_is_not_modified()
    {
        using var source = RandomBgr(8, 8, seed: 4);
        using var copy = source.Clone();
        using var result = new Mat();

        DisplayImageFilter.Apply(source, result, ImageTint.Red, 0.3);

        Assert.Equal(0, MaxAbsDifference(source, copy));
    }

    [Fact]
    public void Brightness_outside_zero_to_one_is_clamped()
    {
        using var source = new Mat(1, 1, MatType.CV_8UC1, Scalar.All(200));
        using var result = new Mat();

        DisplayImageFilter.Apply(source, result, ImageTint.Red, 4.0);
        Assert.Equal(200, result.At<Vec3b>(0, 0).Item2);

        DisplayImageFilter.Apply(source, result, ImageTint.Red, double.NaN);
        Assert.Equal(200, result.At<Vec3b>(0, 0).Item2);
    }

    [Fact]
    public void Unsupported_images_are_refused()
    {
        using var floats = new Mat(2, 2, MatType.CV_32FC1);
        using var result = new Mat();
        Assert.Throws<NotSupportedException>(() => DisplayImageFilter.Apply(floats, result, ImageTint.Red));
    }

    private static Mat RandomBgr(int width, int height, int seed)
    {
        var random = new Random(seed);
        var image = new Mat(height, width, MatType.CV_8UC3);
        for (var y = 0; y < height; y++)
        {
            for (var x = 0; x < width; x++)
            {
                image.Set(y, x, new Vec3b((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256)));
            }
        }

        return image;
    }

    private static double MaxAbsDifference(Mat a, Mat b)
    {
        using var diff = new Mat();
        Cv2.Absdiff(a, b, diff);
        using var flat = diff.Reshape(1);
        Cv2.MinMaxLoc(flat, out _, out double max);
        return max;
    }
}
