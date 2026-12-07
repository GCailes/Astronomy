using ScopeCam.Core;
using SkyCam.Core;
using SkyCam.Core.Devices;

namespace ScopeCam.Core.Tests;

public class CameraAssignmentTests
{
    private static readonly CameraMode Hd = new(1280, 720, "MJPG", 30);

    private static IReadOnlyList<CameraDevice> Devices(params string[] names) => CameraDeviceCatalog.Build(
        names.Select((n, i) => new CameraDeviceCatalog.RawDevice(i, n, $@"\?\usb#vid_000{i}&pid_0001&mi_00#7&{i}&0&0000#{{guid}}\global", [Hd])));

    [Fact]
    public void Nothing_remembered_gives_two_different_cameras_in_index_order()
    {
        var devices = Devices("USB Camera", "USB Camera");
        var a = CameraAssignment.Resolve(devices, null, null);
        Assert.Equal(0, a.Finder!.Index);
        Assert.Equal(1, a.Eyepiece!.Index);
    }

    [Fact]
    public void Remembered_cameras_are_found_by_id_even_when_indexes_change()
    {
        var before = Devices("Finder cam", "Eyepiece cam");
        var finder = CameraSelection.From(before[0]);
        var eyepiece = CameraSelection.From(before[1]);

        // Plugged in the other way round: indexes swap but the device paths go with the cameras.
        var after = CameraDeviceCatalog.Build(
        [
            new CameraDeviceCatalog.RawDevice(0, "Eyepiece cam", before[1].DevicePath, [Hd]),
            new CameraDeviceCatalog.RawDevice(1, "Finder cam", before[0].DevicePath, [Hd]),
        ]);

        var a = CameraAssignment.Resolve(after, finder, eyepiece);
        Assert.Equal("Finder cam", a.Finder!.Name);
        Assert.Equal("Eyepiece cam", a.Eyepiece!.Name);
    }

    [Fact]
    public void A_remembered_camera_that_is_missing_is_not_replaced()
    {
        var devices = Devices("Laptop webcam");
        var missing = new CameraSelection("usb#vid_9999&pid_9999&mi_00#x", "Finder cam", 1);
        var a = CameraAssignment.Resolve(devices, missing, null);
        Assert.Null(a.Finder);
        Assert.Equal("Laptop webcam", a.Eyepiece!.Name);
    }

    [Fact]
    public void The_two_are_never_the_same_camera()
    {
        var devices = Devices("Only camera");
        var same = CameraSelection.From(devices[0]);
        var a = CameraAssignment.Resolve(devices, same, same);
        Assert.NotNull(a.Finder);
        Assert.Null(a.Eyepiece);
    }

    [Fact]
    public void No_cameras_gives_none()
    {
        var a = CameraAssignment.Resolve([], null, null);
        Assert.Null(a.Finder);
        Assert.Null(a.Eyepiece);
    }
}
