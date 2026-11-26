using SkyCam.Core.Devices;

namespace SkyCam.Tools.CameraProbe.Devices;

/// <summary>Matches the same physical camera across DirectShow and Media Foundation, whose orders can differ.</summary>
/// <remarks>Thin wrappers over <see cref="CameraDeviceCatalog"/>, which the App and Recorder pickers share.</remarks>
public static class DeviceMap
{
    /// <inheritdoc cref="CameraDeviceCatalog.InstanceKey"/>
    public static string? InstanceKey(string? path) => CameraDeviceCatalog.InstanceKey(path);

    /// <inheritdoc cref="CameraDeviceCatalog.MatchByPath"/>
    public static int? Match(string? path, string? name, IEnumerable<(int Index, string Name, string? Path)> candidates) =>
        CameraDeviceCatalog.MatchByPath(path, name, candidates);
}
