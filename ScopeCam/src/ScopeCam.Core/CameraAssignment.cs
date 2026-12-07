using SkyCam.Core.Devices;

namespace ScopeCam.Core;

/// <summary>Which connected camera is the finder and which the eyepiece.</summary>
/// <param name="Finder">The finder camera, or null if none is connected (or the remembered one isn't).</param>
/// <param name="Eyepiece">The eyepiece camera, or null.</param>
public sealed record CameraAssignment(CameraDevice? Finder, CameraDevice? Eyepiece)
{
    public CameraDevice? For(ScopeCamera camera) => camera == ScopeCamera.Finder ? Finder : Eyepiece;

    /// <summary>
    /// Finds each remembered camera among <paramref name="devices"/> (by device id, then name; see
    /// <see cref="CameraDeviceCatalog.Match"/>). A camera with nothing remembered gets the first connected camera the
    /// other one isn't using. A remembered camera that isn't connected stays empty: ScopeCam never quietly swaps in a
    /// different camera, which could record the wrong view. The two are never the same camera.
    /// </summary>
    public static CameraAssignment Resolve(
        IReadOnlyList<CameraDevice> devices,
        CameraSelection? finder,
        CameraSelection? eyepiece)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var f = CameraDeviceCatalog.Match(devices, finder);
        var e = CameraDeviceCatalog.Match(devices, eyepiece);
        if (Same(f, e))
        {
            e = null;
        }

        if (finder is null)
        {
            f = devices.FirstOrDefault(d => !Same(d, e));
        }

        if (eyepiece is null)
        {
            e = devices.FirstOrDefault(d => !Same(d, f));
        }

        return new CameraAssignment(f, e);
    }

    /// <summary>True when both are the same connected camera (same DirectShow index in one listing).</summary>
    public static bool Same(CameraDevice? a, CameraDevice? b) => a is not null && b is not null && a.Index == b.Index;
}
