using OpenCvSharp;
using SkyCam.Core;
using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Rendering;

namespace SkyCam.Simulation.Tests;

public class SceneTests
{
    [Fact]
    public void Same_seed_gives_identical_frames()
    {
        using var a = new SkyScene(TestScenes.Options(7));
        using var b = new SkyScene(TestScenes.Options(7));
        var capture = TestScenes.Small(jpeg: 85);
        a.Add(TestScenes.BrightMeteor(TestScenes.Night), capture.Width, capture.Height);
        b.Add(TestScenes.BrightMeteor(TestScenes.Night), capture.Width, capture.Height);

        for (var seq = 0; seq < 3; seq++)
        {
            var t = TestScenes.Night + TimeSpan.FromSeconds(0.5 * seq);
            using var fa = a.Render(t, capture, seq, CameraSettings.Unknown);
            using var fb = b.Render(t, capture, seq, CameraSettings.Unknown);
            Assert.True(TestScenes.Identical(fa.Image, fb.Image), $"frame {seq} differs");
            Assert.True(fa.Encoded!.Value.Span.SequenceEqual(fb.Encoded!.Value.Span));
        }
    }

    [Fact]
    public void Different_seed_or_frame_gives_different_noise()
    {
        using var a = new SkyScene(TestScenes.Options(7));
        using var b = new SkyScene(TestScenes.Options(8));
        var capture = TestScenes.Small();
        using var f0 = a.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);
        using var f1 = a.Render(TestScenes.Night, capture, 1, CameraSettings.Unknown);
        using var g0 = b.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);
        Assert.False(TestScenes.Identical(f0.Image, f1.Image));
        Assert.False(TestScenes.Identical(f0.Image, g0.Image));
    }

    [Fact]
    public void Random_objects_are_reproducible_from_the_seed()
    {
        var spec = new MeteorSpec();
        var m1 = SimObjectFactory.Meteor(new SimRandom(99), TestScenes.Night, spec);
        var m2 = SimObjectFactory.Meteor(new SimRandom(99), TestScenes.Night, spec);
        Assert.Equal(m1.Start, m2.Start);
        Assert.Equal(m1.AngularSpeedDegPerSec, m2.AngularSpeedDegPerSec);
        Assert.Equal(m1.Duration, m2.Duration);
        Assert.InRange(m1.Duration, 0.1, 3.0);
    }

    [Fact]
    public void Meteor_appears_along_its_logged_track()
    {
        using var scene = new SkyScene(TestScenes.Options());
        var capture = TestScenes.Small(exposure: 1.0);
        var meteor = TestScenes.BrightMeteor(TestScenes.Night + TimeSpan.FromSeconds(0.2), duration: 0.6);

        using var before = scene.RenderSignal(TestScenes.Night, capture, 0);
        var record = scene.Add(meteor, capture.Width, capture.Height);
        using var after = scene.RenderSignal(TestScenes.Night, capture, 0);

        Assert.Equal("meteor-00001", record.Id);
        Assert.True(record.Track.Count > 10);
        Assert.Equal(meteor.StartUtc, record.StartUtc);
        Assert.Equal(meteor.EndUtc, record.EndUtc);
        Assert.InRange(record.PeakMagnitude, -2.01, -1.99);

        using var diff = new Mat();
        Cv2.Subtract(after, before, diff);
        using var grey = new Mat();
        Cv2.CvtColor(diff, grey, ColorConversionCodes.BGR2GRAY);

        // Every bright pixel of the difference lies close to the logged track…
        Cv2.MinMaxLoc(grey, out _, out double max);
        Assert.True(max > 100, $"meteor too faint: peak {max:0.0} e-");
        var threshold = max * 0.05;
        var rows = grey.Rows;
        var cols = grey.Cols;
        var bright = 0;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                if (grey.At<float>(y, x) > threshold)
                {
                    bright++;
                    Assert.True(DistanceToTrack(record.Track, x, y) < 4, $"bright pixel ({x},{y}) is off the track");
                }
            }
        }

        Assert.True(bright > 20);

        // …and every track point inside the image has signal under it.
        var mid = record.Track.Where(p => p.TimeUtc > meteor.StartUtc + TimeSpan.FromSeconds(0.1) && p.TimeUtc < meteor.EndUtc - TimeSpan.FromSeconds(0.1)).ToList();
        Assert.NotEmpty(mid);
        foreach (var p in mid.Where(p => p.X > 2 && p.Y > 2 && p.X < capture.Width - 3 && p.Y < capture.Height - 3))
        {
            Assert.True(grey.At<float>((int)Math.Round(p.Y), (int)Math.Round(p.X)) > threshold * 0.5, $"no signal at track point {p}");
        }
    }

    [Fact]
    public void Meteor_shows_in_the_noisy_frame()
    {
        using var scene = new SkyScene(TestScenes.Options());
        var capture = TestScenes.Small(exposure: 0.5);
        var record = scene.Add(TestScenes.BrightMeteor(TestScenes.Night, magnitude: -3, duration: 0.5), capture.Width, capture.Height);
        using var empty = new SkyScene(TestScenes.Options());

        using var with = scene.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);
        using var without = empty.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);
        using var grey1 = new Mat();
        using var grey0 = new Mat();
        Cv2.CvtColor(with.Image, grey1, ColorConversionCodes.BGR2GRAY);
        Cv2.CvtColor(without.Image, grey0, ColorConversionCodes.BGR2GRAY);

        var mid = record.Track[record.Track.Count / 2];
        var roi = new Rect((int)mid.X - 2, (int)mid.Y - 2, 5, 5);
        using var r1 = new Mat(grey1, roi);
        using var r0 = new Mat(grey0, roi);
        Assert.True(Cv2.Mean(r1).Val0 > Cv2.Mean(r0).Val0 + 20, $"{Cv2.Mean(r1).Val0} vs {Cv2.Mean(r0).Val0}");
    }

    [Fact]
    public void Dark_frame_noise_matches_the_sensor_model()
    {
        // Outside the image circle there is no light: only black level, dark current and read noise.
        var sensor = new SensorOptions { ReadNoiseElectrons = 3, DarkCurrentElectronsPerSecond = 4, BlackLevelDn = 60, HotPixelFraction = 0 };
        using var scene = new SkyScene(TestScenes.Options() with { Sensor = sensor });
        var capture = new CaptureParameters(640, 360, 1.0, 4.0);
        using var frame = scene.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);

        // Left-hand strip, well outside the image circle.
        using var strip = new Mat(frame.Image, new Rect(0, 0, 100, 360));
        Cv2.MeanStdDev(strip, out var mean, out var std);

        var expectedMean = 60 + (4 * 1.0 * 4.0);
        var expectedStd = 4.0 * Math.Sqrt((3 * 3) + 4);
        Assert.InRange(mean.Val0, expectedMean - 0.5, expectedMean + 0.5);
        Assert.InRange(std.Val0, expectedStd * 0.95, expectedStd * 1.05);
    }

    [Fact]
    public void Sky_shot_noise_matches_the_signal()
    {
        // No stars, no vignetting: the variance of the difference of two frames is 2 × gain² × (signal + read²).
        var options = TestScenes.Options() with
        {
            Stars = new StarFieldOptions { LimitingMagnitude = -10 },
            Optics = new OpticsOptions { Vignetting = 0 },
            Sensor = new SensorOptions { HotPixelFraction = 0, DarkCurrentElectronsPerSecond = 0, ReadNoiseElectrons = 2, BlackLevelDn = 10 },
        };
        using var scene = new SkyScene(options);
        var capture = new CaptureParameters(640, 360, 1.0, 0.25);
        using var signal = scene.RenderSignal(TestScenes.Night, capture, 0);
        using var f0 = scene.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);
        using var f1 = scene.Render(TestScenes.Night, capture, 1, CameraSettings.Unknown);

        var roi = new Rect(300, 160, 40, 40);
        using var s = new Mat(signal, roi);
        var electrons = Cv2.Mean(s).Val1; // green channel
        Assert.True(electrons > 200, $"sky signal {electrons:0} e- is too low for the test");

        using var a = new Mat();
        using var b = new Mat();
        new Mat(f0.Image, roi).ConvertTo(a, MatType.CV_32FC3);
        new Mat(f1.Image, roi).ConvertTo(b, MatType.CV_32FC3);
        using var d = new Mat();
        Cv2.Subtract(a, b, d);
        Cv2.MeanStdDev(d, out _, out var std);
        var expected = Math.Sqrt(2 * ((0.25 * 0.25 * (electrons + 4)) + (1.0 / 12)));
        Assert.InRange(std.Val1, expected * 0.9, expected * 1.1);

        // Mean level: gain × signal + black.
        using var g = new Mat(f0.Image, roi);
        Assert.InRange(Cv2.Mean(g).Val1, (0.25 * electrons) + 10 - 1, (0.25 * electrons) + 10 + 1);
    }

    [Fact]
    public void Hot_pixels_are_fixed_between_frames()
    {
        var options = TestScenes.Options() with { Sensor = new SensorOptions { HotPixelFraction = 1e-3, HotPixelElectronsPerSecond = 2000, ReadNoiseElectrons = 1 } };
        using var scene = new SkyScene(options);
        var capture = new CaptureParameters(640, 360, 1.0, 0.5);
        using var f0 = scene.Render(TestScenes.Night, capture, 0, CameraSettings.Unknown);
        using var f1 = scene.Render(TestScenes.Night, capture, 5, CameraSettings.Unknown);
        var corner = new Rect(0, 0, 120, 360);
        var hot0 = HotPixels(new Mat(f0.Image, corner));
        var hot1 = HotPixels(new Mat(f1.Image, corner));
        Assert.NotEmpty(hot0);
        Assert.True(hot0.Intersect(hot1).Count() >= hot0.Count * 0.8);
    }

    [Fact]
    public void Twilight_makes_the_sky_brighter()
    {
        using var scene = new SkyScene(TestScenes.Options());
        var dusk = new DateTimeOffset(2026, 12, 13, 16, 30, 0, TimeSpan.Zero); // sun a few degrees below the horizon
        Assert.InRange(Astro.SunAltitudeDeg(dusk, scene.Options.Site), -8, 0);
        var night = scene.ZenithSkyElectronsPerSecond(TestScenes.Night, 640, 360);
        var twilight = scene.ZenithSkyElectronsPerSecond(dusk, 640, 360);
        Assert.True(twilight > night * 100, $"twilight {twilight:0} vs night {night:0}");
    }

    [Fact]
    public void Stars_move_with_the_sky()
    {
        using var scene = new SkyScene(TestScenes.Options());
        var capture = TestScenes.Small();
        var first = scene.Stars.Positions(TestScenes.Night, scene.Options.Site).First(s => s.Direction.Z > 0.5);
        var later = scene.Stars.Positions(TestScenes.Night + TimeSpan.FromHours(1), scene.Options.Site).First(s => s.Index == first.Index);
        var degrees = Astro.RadToDeg(first.Direction.AngleTo(later.Direction));
        Assert.InRange(degrees, 1, 15.1);
    }

    [Fact]
    public void Ground_truth_round_trips_as_json_lines()
    {
        using var scene = new SkyScene(TestScenes.Options());
        var record = scene.Add(TestScenes.BrightMeteor(TestScenes.Night), 640, 360);
        using var text = new StringWriter();
        using (var writer = new GroundTruthWriter(text))
        {
            writer.Write(record);
        }

        var line = text.ToString();
        Assert.Single(line.Split('\n', StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains("\"type\":\"meteor\"", line, StringComparison.Ordinal);
        var back = GroundTruthLog.Read(new StringReader(line)).Single();
        Assert.Equal(record.Id, back.Id);
        Assert.Equal(record.StartUtc, back.StartUtc);
        Assert.Equal(record.Track, back.Track);
        Assert.Equal(record.Parameters!["angularSpeedDegPerSec"], back.Parameters!["angularSpeedDegPerSec"]);
    }

    [Fact]
    public void Full_4k_frame_renders()
    {
        using var scene = new SkyScene(TestScenes.Options());
        using var frame = scene.Render(TestScenes.Night, new CaptureParameters(3840, 2160, 0.5, 0.5, 90), 0, CameraSettings.Unknown);
        Assert.Equal(3840, frame.Image.Width);
        Assert.Equal(2160, frame.Image.Height);
        Assert.Equal(MatType.CV_8UC3, frame.Image.Type());
    }

    private static HashSet<(int X, int Y)> HotPixels(Mat image)
    {
        using var grey = new Mat();
        Cv2.CvtColor(image, grey, ColorConversionCodes.BGR2GRAY);
        var set = new HashSet<(int, int)>();
        var rows = grey.Rows;
        var cols = grey.Cols;
        for (var y = 0; y < rows; y++)
        {
            for (var x = 0; x < cols; x++)
            {
                if (grey.At<byte>(y, x) > 60)
                {
                    set.Add((x, y));
                }
            }
        }

        return set;
    }

    private static double DistanceToTrack(IReadOnlyList<TrackPoint> track, double x, double y)
    {
        var best = double.MaxValue;
        for (var i = 1; i < track.Count; i++)
        {
            best = Math.Min(best, DistanceToSegment(track[i - 1], track[i], x, y));
        }

        return best;
    }

    private static double DistanceToSegment(TrackPoint a, TrackPoint b, double x, double y)
    {
        var dx = b.X - a.X;
        var dy = b.Y - a.Y;
        var len2 = (dx * dx) + (dy * dy);
        var t = len2 > 0 ? Math.Clamp((((x - a.X) * dx) + ((y - a.Y) * dy)) / len2, 0, 1) : 0;
        var px = a.X + (t * dx) - x;
        var py = a.Y + (t * dy) - y;
        return Math.Sqrt((px * px) + (py * py));
    }
}
