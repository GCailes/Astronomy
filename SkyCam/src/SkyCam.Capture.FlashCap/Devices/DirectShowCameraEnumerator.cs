using System.Diagnostics;
using System.Runtime.InteropServices;
using SkyCam.Core.Devices;

namespace SkyCam.Capture.FlashCap.Devices;

/// <summary>
/// Lists video capture devices through FlashCap's DirectShow descriptors: friendly name, device path and
/// every advertised mode, in DirectShow order. That is the order OpenCV's DSHOW backend numbers devices in (both walk the
/// video-input category of the system device enumerator; checked on the development PC: laptop webcam 0,
/// fisheye 1 in FlashCap, CameraProbe's own DirectShow walk and OpenCV). Each device is also matched by device
/// path to Media Foundation's list, whose order — OpenCV's MSMF index — can differ.
/// </summary>
public sealed class DirectShowCameraEnumerator : ICameraDeviceEnumerator
{
    public IReadOnlyList<CameraDevice> List()
    {
        var raw = FlashCapWebcamSource.ListDevices()
            .Select(d => new CameraDeviceCatalog.RawDevice(d.Index, d.Name, d.DevicePath, d.Modes));

        IReadOnlyList<(int Index, string Name, string? Path)>? msmf;
        try
        {
            msmf = [.. MediaFoundationDevices.List().Select(m => (m.Index, m.Name, m.SymbolicLink))];
        }
        catch (Exception ex) when (ex is COMException or DllNotFoundException or EntryPointNotFoundException)
        {
            // Media Foundation can be missing (Windows N editions); MSMF indexes are then shown as "may differ".
            Trace.TraceWarning($"Could not list Media Foundation devices: {ex.Message}");
            msmf = null;
        }

        return CameraDeviceCatalog.Build(raw, msmf);
    }
}
