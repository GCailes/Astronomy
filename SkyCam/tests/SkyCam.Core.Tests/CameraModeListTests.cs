using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Core.Recording;

namespace SkyCam.Core.Tests;

public class CameraModeListTests
{
    /// <summary>What the 4K fisheye advertises through DirectShow (docs/characterisation/camera-capabilities.md).</summary>
    internal static readonly CameraMode[] Fisheye =
    [
        new(3840, 2160, "MJPG", 30), new(1920, 1080, "MJPG", 30), new(2592, 1944, "MJPG", 30), new(2048, 1536, "MJPG", 30),
        new(1600, 1200, "MJPG", 30), new(1280, 960, "MJPG", 30), new(1280, 720, "MJPG", 30), new(1024, 768, "MJPG", 30),
        new(800, 600, "MJPG", 30), new(640, 480, "MJPG", 30), new(320, 240, "MJPG", 30),
        new(1920, 1080, "MJPG", 1), new(3840, 2160, "MJPG", 1), new(640, 480, "MJPG", 1),
        new(3840, 2160, "YUY2", 1), new(1920, 1080, "YUY2", 3), new(2592, 1944, "YUY2", 1), new(2048, 1536, "YUY2", 3),
        new(1600, 1200, "YUY2", 3), new(1280, 960, "YUY2", 5), new(1280, 720, "YUY2", 10), new(1024, 768, "YUY2", 10),
        new(800, 600, "YUY2", 20), new(640, 480, "YUY2", 30), new(320, 240, "YUY2", 30),
        new(1920, 1080, "YUY2", 1), new(640, 480, "YUY2", 1),
    ];

    [Fact]
    public void Duplicates_collapse_to_the_fastest_rate_and_slow_uncompressed_modes_are_hidden()
    {
        var list = CameraModeList.Build(Fisheye);

        Assert.Equal(11, list.Count(m => m.IsMjpeg));
        Assert.All(list.Where(m => m.IsMjpeg), m => Assert.Equal(30, m.FramesPerSecond));
        Assert.Equal(list.Count, list.Select(m => (m.Width, m.Height, m.FourCC)).Distinct().Count());

        // YUY2 under 5 fps (4K at 1 fps, 1080p at 3 fps, …) is left out; 5–14 fps is marked slow.
        var yuy2 = list.Where(m => !m.IsMjpeg).Select(m => (m.Width, m.Height, (int)m.FramesPerSecond!.Value, m.IsSlow)).ToList();
        Assert.Equal(
            new[] { (1280, 960, 5, true), (1280, 720, 10, true), (1024, 768, 10, true), (800, 600, 20, false), (640, 480, 30, false), (320, 240, 30, false) },
            yuy2);
    }

    [Fact]
    public void Largest_first_with_mjpeg_before_uncompressed_at_the_same_size()
    {
        var list = CameraModeList.Build(Fisheye);

        Assert.Equal("3840 × 2160 (4K) · MJPEG · 30 fps", list[0].Label);
        Assert.Equal("2592 × 1944 (5.0 MP) · MJPEG · 30 fps", list[1].Label);
        var areas = list.Select(m => (long)m.Width * m.Height).ToList();
        Assert.Equal(areas.OrderByDescending(a => a), areas);
        var hd = list.Where(m => m is { Width: 1280, Height: 720 }).ToList();
        Assert.Equal(["MJPG", "YUY2"], hd.Select(m => m.FourCC));
        Assert.Equal("1280 × 720 (720p) · YUY2 · 10 fps · slow", hd[1].Label);
        Assert.Equal("640 × 480 (VGA) · MJPEG · 30 fps", list.First(m => m.Width == 640).Label);
    }

    [Fact]
    public void Default_is_the_largest_mjpeg_mode()
    {
        Assert.Equal(new CameraMode(3840, 2160, "MJPG", 30), CameraModeList.Default(CameraModeList.Build(Fisheye))!.ToMode());

        // A camera whose largest mode is uncompressed still defaults to its largest MJPEG mode.
        var laptop = CameraModeList.Build([new(1920, 1080, "YUY2", 30), new(1280, 720, "MJPG", 30), new(640, 480, "MJPG", 30)]);
        Assert.Equal("1920 × 1080 (1080p) · YUY2 · 30 fps", laptop[0].Label);
        Assert.Equal((1280, 720, "MJPG"), (CameraModeList.Default(laptop)!.Width, CameraModeList.Default(laptop)!.Height, CameraModeList.Default(laptop)!.FourCC));
    }

    [Fact]
    public void Without_mjpeg_the_default_is_the_largest_mode_that_is_not_slow()
    {
        var list = CameraModeList.Build([new(1280, 720, "YUY2", 10), new(640, 480, "YUY2", 30)]);

        Assert.Equal((640, 480), (CameraModeList.Default(list)!.Width, CameraModeList.Default(list)!.Height));
        Assert.Null(CameraModeList.Default([]));
    }

    [Fact]
    public void A_camera_with_only_slow_modes_still_lists_them()
    {
        var list = CameraModeList.Build([new(3840, 2160, "YUY2", 1), new(1920, 1080, "YUY2", 3)]);

        Assert.Equal(2, list.Count);
        Assert.All(list, m => Assert.True(m.IsSlow));
        Assert.Equal(3840, CameraModeList.Default(list)!.Width);
    }

    [Fact]
    public void Formats_are_normalised_and_unusable_entries_ignored()
    {
        var list = CameraModeList.Build(
        [
            new(1280, 720, "mjpg", 15), new(1280, 720, "MJPEG", 30), new(640, 480, "YUYV", 30), new(0, 0, "MJPG", 30), new(320, 240, null, 30),
        ]);

        Assert.Equal(["1280 × 720 (720p) · MJPEG · 30 fps", "640 × 480 (VGA) · YUY2 · 30 fps"], list.Select(m => m.Label));
        Assert.Empty(CameraModeList.Build(null));
    }

    [Fact]
    public void A_remembered_mode_is_found_by_size_and_format()
    {
        var list = CameraModeList.Build(Fisheye);

        Assert.Equal("YUY2", CameraModeList.Find(list, new CameraMode(640, 480, "YUY2", 30))!.FourCC);
        Assert.Equal("MJPG", CameraModeList.Find(list, new CameraMode(640, 480, "MJPG", 1))!.FourCC);
        Assert.Equal("MJPG", CameraModeList.Find(list, new CameraMode(640, 480, null, null))!.FourCC);
        Assert.Null(CameraModeList.Find(list, new CameraMode(2560, 1440, "MJPG", 30)));
        Assert.Null(CameraModeList.Find(list, null));
    }

    [Theory]
    [InlineData(3840, 2160, 3840, 2160)]
    [InlineData(1920, 1080, 1920, 1080)]
    [InlineData(2560, 1440, 2048, 1536)]
    [InlineData(1366, 768, 1280, 720)]
    [InlineData(4000, 3000, 3840, 2160)]
    [InlineData(100, 100, 320, 240)]
    public void Nearest_mode_to_a_requested_size_prefers_mjpeg(int width, int height, int expectedWidth, int expectedHeight)
    {
        var nearest = CameraModeList.Nearest(CameraModeList.Build(Fisheye), width, height)!;

        Assert.Equal((expectedWidth, expectedHeight, "MJPG"), (nearest.Width, nearest.Height, nearest.FourCC));
    }

    [Fact]
    public void Nearest_with_one_dimension_or_none()
    {
        var list = CameraModeList.Build(Fisheye);

        Assert.Equal((1920, 1080), Size(CameraModeList.Nearest(list, 1920, null)));
        Assert.Equal((1280, 720), Size(CameraModeList.Nearest(list, null, 720)));
        Assert.Equal((3840, 2160), Size(CameraModeList.Nearest(list, null, null)));
        Assert.Null(CameraModeList.Nearest([], 1920, 1080));

        static (int, int) Size(CameraModeChoice? m) => (m!.Width, m.Height);
    }

    [Fact]
    public void Preference_key_is_the_device_id_else_the_name()
    {
        var devices = CameraDeviceCatalog.Build(
        [
            new(0, "USB2.0 HD UVC WebCam", null, []),
            new(1, "HD USB CAMERA", @"\\?\usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global", Fisheye),
        ]);

        Assert.Equal("name:USB2.0 HD UVC WebCam", CameraModeList.PreferenceKey(devices[0]));
        Assert.Equal("usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000", CameraModeList.PreferenceKey(devices[1]));
        Assert.Equal(14, devices[1].JpegModes.Count);
        Assert.Equal("4K MJPEG", devices[1].CapabilityHint);
    }

    [Fact]
    public void Preferences_round_trip_and_keep_modes_when_the_selection_is_saved()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skycam-prefs-{Guid.NewGuid():N}.json");
        try
        {
            Assert.Same(CameraPreferences.Empty, CameraSelectionFile.LoadPreferences(path));

            var prefs = (CameraPreferences.Empty with { Selection = new CameraSelection("usb#a", "HD USB CAMERA", 1), CaptureMethod = "OpenCvDirectShow" })
                .WithMode("usb#a", new CameraMode(1920, 1080, "MJPG", 30))
                .WithMode("name:Laptop", new CameraMode(640, 480, "YUY2", 30));
            CameraSelectionFile.SavePreferences(prefs, path);

            var loaded = CameraSelectionFile.LoadPreferences(path);
            Assert.Equal(prefs.Selection, loaded.Selection);
            Assert.Equal("OpenCvDirectShow", loaded.CaptureMethod);
            Assert.Equal(new CameraMode(1920, 1080, "MJPG", 30), loaded.ModeFor("usb#a"));
            Assert.Equal(new CameraMode(640, 480, "YUY2", 30), loaded.ModeFor("name:Laptop"));
            Assert.Null(loaded.ModeFor("usb#other"));

            // Saving just the selection (the older API) keeps the modes and method.
            CameraSelectionFile.Save(new CameraSelection("usb#b", "Other", 0), path);
            var after = CameraSelectionFile.LoadPreferences(path);
            Assert.Equal(new CameraSelection("usb#b", "Other", 0), after.Selection);
            Assert.Equal(new CameraMode(1920, 1080, "MJPG", 30), after.ModeFor("usb#a"));
            Assert.Equal("OpenCvDirectShow", after.CaptureMethod);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void An_older_file_with_only_the_selection_still_loads()
    {
        var path = Path.Combine(Path.GetTempPath(), $"skycam-prefs-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, """
                {
                  "id": "usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000",
                  "name": "HD USB CAMERA",
                  "index": 1
                }
                """);

            var loaded = CameraSelectionFile.LoadPreferences(path);
            Assert.Equal(new CameraSelection("usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000", "HD USB CAMERA", 1), loaded.Selection);
            Assert.Null(loaded.CaptureMethod);
            Assert.Empty(loaded.Modes);

            File.WriteAllText(path, "not json");
            Assert.Same(CameraPreferences.Empty, CameraSelectionFile.LoadPreferences(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0, -1.12, "0.46 s")]
    [InlineData(-5, 0, "1/30 s")]
    [InlineData(-6, -1.12, "1/140 s")]
    [InlineData(-1, 0, "0.5 s")]
    [InlineData(-13, 0, "1/8000 s")]
    [InlineData(2, 0, "4 s")]
    [InlineData(-3, 0, "1/8 s")]
    public void Exposure_steps_read_as_shutter_times(double step, double offset, string expected) =>
        Assert.Equal(expected, ExposureConversion.FormatSeconds(ExposureConversion.Seconds(step, offset)));

    [Fact]
    public void The_measured_offset_applies_to_the_fisheye_only()
    {
        Assert.Equal(ExposureConversion.WebcamLog2Offset, ExposureConversion.OffsetFor("VID_32E4 PID_0317"));
        Assert.Equal(0, ExposureConversion.OffsetFor("VID_13D3 PID_5497"));
        Assert.Equal(0, ExposureConversion.OffsetFor(null));
    }
}
