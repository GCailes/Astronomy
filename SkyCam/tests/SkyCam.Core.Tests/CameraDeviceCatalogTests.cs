using SkyCam.Core;
using SkyCam.Core.Devices;

namespace SkyCam.Core.Tests;

public class CameraDeviceCatalogTests
{
    private const string LaptopPath = @"\\?\usb#vid_13d3&pid_5497&mi_00#6&8eee0cc&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";
    private const string FisheyePath = @"\\?\usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";
    private const string SecondFisheyePath = @"\\?\usb#vid_32e4&pid_0317&mi_00#6&11111111&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global";

    private static readonly CameraMode[] FourK = [new(3840, 2160, "MJPG", 30), new(1920, 1080, "MJPG", 30)];
    private static readonly CameraMode[] Hd = [new(1280, 720, "MJPG", 30), new(640, 480, "MJPG", 30)];

    private static IReadOnlyList<CameraDevice> ThisPc() => CameraDeviceCatalog.Build(
        [
            new(0, "USB2.0 HD UVC WebCam", LaptopPath, Hd),
            new(1, "HD USB CAMERA", FisheyePath, FourK),
        ],
        [(0, "USB2.0 HD UVC WebCam", LaptopPath.Replace("65e8773d", "e5323777", StringComparison.Ordinal)), (1, "HD USB CAMERA", FisheyePath)]);

    private static IReadOnlyList<CameraDevice> TwoFisheyes() => CameraDeviceCatalog.Build(
        [
            new(0, "USB2.0 HD UVC WebCam", LaptopPath, Hd),
            new(1, "HD USB CAMERA", FisheyePath, FourK),
            new(2, "HD USB CAMERA", SecondFisheyePath, FourK),
        ]);

    [Fact]
    public void Labels_show_name_capability_and_index()
    {
        var devices = ThisPc();
        Assert.Equal("USB2.0 HD UVC WebCam — 720p MJPEG (index 0)", devices[0].Label());
        Assert.Equal("HD USB CAMERA — 4K MJPEG (index 1)", devices[1].Label());
        Assert.Equal("VID_32E4 PID_0317", devices[1].UsbId);
        Assert.Equal("usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000", devices[1].Id);
    }

    [Fact]
    public void Same_name_gets_a_number_in_index_order()
    {
        var devices = TwoFisheyes();
        Assert.Equal("HD USB CAMERA", devices[1].DisplayName);
        Assert.Equal("HD USB CAMERA #2", devices[2].DisplayName);
        Assert.Equal("HD USB CAMERA #2 — 4K MJPEG (index 2)", devices[2].Label());
        Assert.All(devices.Skip(1), d => Assert.Equal("HD USB CAMERA", d.Name));
    }

    [Fact]
    public void Msmf_index_matches_by_path_and_says_when_unknown()
    {
        var mixed = CameraDeviceCatalog.Build(
            [new(0, "USB2.0 HD UVC WebCam", LaptopPath, Hd), new(1, "HD USB CAMERA", FisheyePath, FourK)],
            [(0, "HD USB CAMERA", FisheyePath), (1, "Something else", null)]);
        Assert.Equal(0, mixed[1].MsmfIndex);
        Assert.Null(mixed[0].MsmfIndex);
        Assert.Equal(0, mixed[1].IndexFor(CaptureBackend.Msmf));
        Assert.Equal(1, mixed[1].IndexFor(CaptureBackend.DShow));
        Assert.Equal("HD USB CAMERA — 4K MJPEG (MSMF index 0)", mixed[1].Label(CaptureBackend.Msmf));
        Assert.Equal("USB2.0 HD UVC WebCam — 720p MJPEG (DSHOW index 0; MSMF index may differ)", mixed[0].Label(CaptureBackend.Msmf));
        Assert.Equal(0, mixed[0].IndexFor(CaptureBackend.Msmf)); // best guess
    }

    [Fact]
    public void Msmf_name_fallback_only_for_unique_names()
    {
        var devices = CameraDeviceCatalog.Build(
            [new(0, "Cam", null, []), new(1, "Cam", null, []), new(2, "Solo", null, [])],
            [(0, "Solo", null), (1, "Cam", null), (2, "Cam", null)]);
        Assert.Null(devices[0].MsmfIndex);
        Assert.Null(devices[1].MsmfIndex);
        Assert.Equal(0, devices[2].MsmfIndex);
    }

    [Theory]
    [InlineData(3840, 2160, "4K MJPEG")]
    [InlineData(4096, 2160, "4K MJPEG")]
    [InlineData(1920, 1080, "1080p MJPEG")]
    [InlineData(1280, 720, "720p MJPEG")]
    [InlineData(640, 480, "640×480 MJPEG")]
    public void Capability_hint_names_the_largest_mjpeg_mode(int w, int h, string expected) =>
        Assert.Equal(expected, CameraDeviceCatalog.CapabilityHint([new(320, 240, "MJPG", 30), new(w, h, "MJPG", 15)]));

    [Fact]
    public void Capability_hint_is_null_without_mjpeg()
    {
        Assert.Null(CameraDeviceCatalog.CapabilityHint([]));
        var device = CameraDeviceCatalog.Build([new(0, "IR camera", null, [])])[0];
        Assert.Equal("IR camera (index 0)", device.Label());
    }

    [Fact]
    public void Blank_names_get_a_placeholder()
    {
        var device = CameraDeviceCatalog.Build([new(3, "  ", null, [])])[0];
        Assert.Equal("Camera 3", device.DisplayName);
    }

    [Fact]
    public void Saved_selection_matches_by_id_first()
    {
        // The fisheye was saved at index 1; now it is index 0 and the other camera is at 1.
        var now = CameraDeviceCatalog.Build(
            [new(0, "HD USB CAMERA", FisheyePath, FourK), new(1, "USB2.0 HD UVC WebCam", LaptopPath, Hd)]);
        var saved = new CameraSelection("usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000", "HD USB CAMERA", 1);
        Assert.Equal(0, CameraDeviceCatalog.Match(now, saved)!.Index);
    }

    [Fact]
    public void Saved_selection_falls_back_to_name_when_the_id_changed()
    {
        // Moved to another USB port: new instance id, same name.
        var saved = new CameraSelection("usb#vid_32e4&pid_0317&mi_00#6&deadbeef&0&0000", "HD USB CAMERA", 0);
        Assert.Equal(1, CameraDeviceCatalog.Match(ThisPc(), saved)!.Index);
    }

    [Fact]
    public void Saved_selection_with_a_shared_name_uses_the_display_name_then_index()
    {
        var devices = TwoFisheyes();
        Assert.Equal(2, CameraDeviceCatalog.Match(devices, new CameraSelection("gone", "HD USB CAMERA #2", 2))!.Index);
        Assert.Equal(1, CameraDeviceCatalog.Match(devices, new CameraSelection("gone", "HD USB CAMERA", 1))!.Index);
    }

    [Fact]
    public void Saved_selection_by_index_only_when_nothing_else_is_known()
    {
        Assert.Equal(0, CameraDeviceCatalog.Match(ThisPc(), new CameraSelection(null, null, 0))!.Index);
        Assert.Null(CameraDeviceCatalog.Match(ThisPc(), new CameraSelection(null, null, 5)));
    }

    [Fact]
    public void Missing_camera_is_not_replaced_by_another_one()
    {
        // Only the laptop camera is connected; the saved fisheye must come back as "not connected" (null).
        var laptopOnly = CameraDeviceCatalog.Build([new(0, "USB2.0 HD UVC WebCam", LaptopPath, Hd)]);
        var saved = new CameraSelection("usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000", "HD USB CAMERA", 0);
        Assert.Null(CameraDeviceCatalog.Match(laptopOnly, saved));
        Assert.Null(CameraDeviceCatalog.Match(laptopOnly, null));
    }

    [Fact]
    public void Selection_from_a_device_remembers_id_display_name_and_index()
    {
        var s = CameraSelection.From(TwoFisheyes()[2]);
        Assert.Equal(new CameraSelection("usb#vid_32e4&pid_0317&mi_00#6&11111111&0&0000", "HD USB CAMERA #2", 2), s);
        Assert.Equal("HD USB CAMERA #2", s.Describe());
        Assert.Equal("Camera index 4", new CameraSelection(null, null, 4).Describe());
    }

    [Theory]
    [InlineData("1", 1)]
    [InlineData(" 0 ", 0)]
    [InlineData("HD USB CAMERA", 1)]
    [InlineData("hd usb camera", 1)]
    [InlineData("\"HD USB CAMERA\"", 1)]
    [InlineData("usb2.0", 0)]
    [InlineData("WebCam", 0)]
    [InlineData(@"\\?\usb#vid_32e4&pid_0317&mi_00#6&37ae7eb1&0&0000#{65e8773d-8f56-11d0-a3b9-00a0c9223196}\global", 1)]
    public void Find_takes_an_index_a_name_or_part_of_one(string spec, int expected)
    {
        var found = CameraDeviceCatalog.Find(ThisPc(), spec);
        Assert.Null(found.Error);
        Assert.Equal(expected, found.Device!.Index);
    }

    [Fact]
    public void Find_reports_ambiguous_and_unknown_names()
    {
        var ambiguous = CameraDeviceCatalog.Find(ThisPc(), "cam");
        Assert.Null(ambiguous.Device);
        Assert.Contains("matches 2 cameras", ambiguous.Error, StringComparison.Ordinal);

        var unknown = CameraDeviceCatalog.Find(ThisPc(), "Logitech");
        Assert.Null(unknown.Device);
        Assert.Contains("No camera matches 'Logitech'", unknown.Error, StringComparison.Ordinal);

        var badIndex = CameraDeviceCatalog.Find(ThisPc(), "7");
        Assert.Contains("no camera with index 7", badIndex.Error, StringComparison.Ordinal);

        Assert.NotNull(CameraDeviceCatalog.Find(ThisPc(), " ").Error);
    }

    [Fact]
    public void Find_with_duplicate_names_needs_the_number_or_index()
    {
        var devices = TwoFisheyes();
        Assert.Contains("matches 2 cameras", CameraDeviceCatalog.Find(devices, "HD USB CAMERA").Error, StringComparison.Ordinal);
        Assert.Equal(2, CameraDeviceCatalog.Find(devices, "HD USB CAMERA #2").Device!.Index);
        Assert.Equal(2, CameraDeviceCatalog.Find(devices, "#2").Device!.Index);
        Assert.Equal(1, CameraDeviceCatalog.Find(devices, "1").Device!.Index);
    }

    [Theory]
    [InlineData("3", true, 3)]
    [InlineData("-1", false, 0)]
    [InlineData("1.5", false, 0)]
    [InlineData("HD", false, 0)]
    [InlineData(null, false, 0)]
    public void Index_parsing_accepts_whole_non_negative_numbers(string? text, bool ok, int index)
    {
        Assert.Equal(ok, CameraDeviceCatalog.TryParseIndex(text, out var parsed));
        Assert.Equal(index, parsed);
    }

    [Fact]
    public void Default_choice_is_the_camera_with_the_largest_mjpeg_mode()
    {
        Assert.Equal(1, CameraDeviceCatalog.DefaultChoice(ThisPc())!.Index);
        Assert.Equal(1, CameraDeviceCatalog.DefaultChoice(TwoFisheyes())!.Index);
        Assert.Null(CameraDeviceCatalog.DefaultChoice([]));
    }

    [Fact]
    public void Known_modes_are_kept_when_a_busy_device_lists_none()
    {
        var before = ThisPc();
        var busy = CameraDeviceCatalog.Build(
            [new(0, "USB2.0 HD UVC WebCam", LaptopPath, Hd), new(1, "HD USB CAMERA", FisheyePath, [])]);
        var merged = CameraDeviceCatalog.KeepKnownModes(busy, before);
        Assert.Equal("4K MJPEG", merged[1].CapabilityHint);
        Assert.Same(busy[0], merged[0]);
    }

    [Fact]
    public void Describe_lists_every_device_with_both_indexes()
    {
        var lines = CameraDeviceCatalog.Describe(ThisPc()).ToList();
        Assert.Equal("1: HD USB CAMERA  (DSHOW 1, MSMF 1; largest MJPEG 3840x2160 @ 30 fps; VID_32E4 PID_0317)", lines[2]);
        Assert.Equal(["No video capture devices found."], CameraDeviceCatalog.Describe([]));
    }

    [Fact]
    public void Selection_file_round_trips_and_tolerates_bad_files()
    {
        var dir = Directory.CreateTempSubdirectory("skycam-camsel-");
        try
        {
            var path = Path.Combine(dir.FullName, "sub", "camera-selection.json");
            Assert.Null(CameraSelectionFile.Load(path));

            var selection = new CameraSelection("usb#vid_32e4&pid_0317", "HD USB CAMERA", 1);
            CameraSelectionFile.Save(selection, path);
            Assert.Equal(selection, CameraSelectionFile.Load(path));

            File.WriteAllText(path, "{ not json");
            Assert.Null(CameraSelectionFile.Load(path));

            File.WriteAllText(path, "{}");
            Assert.Null(CameraSelectionFile.Load(path));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
