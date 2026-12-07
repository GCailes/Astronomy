using SkyCam.Core;
using SkyCam.Core.Recording;
using SkyCam.Core.Storage;

namespace ScopeCam.Core;

/// <summary>Where and how each camera records.</summary>
/// <remarks>
/// Each camera gets its own sub-folder of the recordings folder (<c>Finder</c>, <c>Eyepiece</c>), laid out exactly
/// as SkyCam's recorder does it: <c>&lt;camera&gt;\YYYY\YYYY-MM-DD\continuous\frame_….jpg</c> plus the session's
/// <c>logs</c> (JSON, CSV and log). So SkyCam's Viewer can open either camera's recordings, and both cameras'
/// files for the same moment carry the same UTC times in their names.
/// </remarks>
public static class ScopeRecording
{
    /// <summary>The recordings root for one camera: <c>&lt;root&gt;\Finder</c> or <c>&lt;root&gt;\Eyepiece</c>.</summary>
    public static string RootFor(string root, ScopeCamera camera)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        return Path.Combine(root.Trim().Trim('"'), ScopeCameras.FolderName(camera));
    }

    /// <summary>The recorder settings for one camera.</summary>
    /// <param name="root">The recordings folder (both cameras).</param>
    /// <param name="camera">Which camera.</param>
    /// <param name="sourceName">The frame source's name, for the session file.</param>
    /// <param name="usbId">The camera's USB id, to pick the exposure law (see <see cref="ExposureConversion.OffsetFor"/>).</param>
    /// <param name="minFreeGb">Recording stops when the drive has less free than this.</param>
    /// <param name="software">This program's name and version.</param>
    public static RecorderOptions Options(
        string root,
        ScopeCamera camera,
        string sourceName,
        string? usbId,
        double minFreeGb,
        SoftwareInfo software) => new()
        {
            Root = RootFor(root, camera),
            MinFreeGb = minFreeGb,
            Source = new SourceInfo(sourceName, "flashcap", $"ScopeCam {ScopeCameras.DisplayName(camera)}"),
            Software = software,
            ExposureSeconds = ExposureConversion.Log2(ExposureConversion.OffsetFor(usbId)),
        };
}
