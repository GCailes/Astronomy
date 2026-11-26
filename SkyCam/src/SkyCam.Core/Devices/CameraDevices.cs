using System.Globalization;

namespace SkyCam.Core.Devices;

/// <summary>
/// A video capture device as the camera pickers show it.
/// </summary>
/// <param name="Index">DirectShow index: the order OpenCV's DSHOW backend and FlashCap both use.</param>
/// <param name="MsmfIndex">OpenCV's MSMF index (Media Foundation's own order, which can differ), or null if it isn't listed there.</param>
/// <param name="Name">The driver's friendly name, e.g. <c>HD USB CAMERA</c>.</param>
/// <param name="DisplayName">The name made unique: a second camera with the same name gets <c>#2</c>, and so on.</param>
/// <param name="DevicePath">The DirectShow device path (symbolic link), e.g. <c>\\?\usb#vid_32e4&amp;pid_0317&amp;mi_00#…</c>.</param>
/// <param name="Modes">Every mode the device advertises, in any pixel format (may be empty).</param>
public sealed record CameraDevice(
    int Index,
    int? MsmfIndex,
    string Name,
    string DisplayName,
    string? DevicePath,
    IReadOnlyList<CameraMode> Modes)
{
    /// <summary>The MJPEG modes among <see cref="Modes"/>.</summary>
    public IReadOnlyList<CameraMode> JpegModes => [.. Modes.Where(CameraModeList.IsMjpeg)];

    /// <summary>The stable id: the device path without its interface GUID (see <see cref="CameraDeviceCatalog.InstanceKey"/>).</summary>
    public string? Id => CameraDeviceCatalog.InstanceKey(DevicePath);

    /// <summary>USB vendor and product, e.g. <c>VID_32E4 PID_0317</c>, when the path has them.</summary>
    public string? UsbId => CameraDeviceCatalog.UsbId(DevicePath);

    /// <summary>A short hint of what the device can do, e.g. <c>4K MJPEG</c>; null when it has no MJPEG mode.</summary>
    public string? CapabilityHint => CameraDeviceCatalog.CapabilityHint(JpegModes);

    /// <summary>The largest MJPEG mode, or null.</summary>
    public CameraMode? LargestJpegMode => JpegModes
        .OrderByDescending(m => (long)m.Width * m.Height)
        .ThenByDescending(m => m.FramesPerSecond ?? 0)
        .FirstOrDefault();

    /// <summary>
    /// The index to open with <paramref name="backend"/>: MSMF's own index for <see cref="CaptureBackend.Msmf"/> and
    /// for <see cref="CaptureBackend.Any"/> (OpenCV tries MSMF first on Windows), else the DirectShow index. When
    /// the device wasn't found in Media Foundation's list, the DirectShow index is the best guess.
    /// </summary>
    public int IndexFor(CaptureBackend backend) => UsesMsmfOrder(backend) ? MsmfIndex ?? Index : Index;

    private static bool UsesMsmfOrder(CaptureBackend backend) => backend is CaptureBackend.Msmf or CaptureBackend.Any;

    /// <summary>
    /// The picker text, e.g. <c>HD USB CAMERA — 4K MJPEG (index 1)</c>. For MSMF it shows MSMF's index, or says the
    /// index may differ when the device couldn't be matched in Media Foundation's list.
    /// </summary>
    public string Label(CaptureBackend backend = CaptureBackend.DShow)
    {
        var hint = CapabilityHint is { } h ? $" — {h}" : string.Empty;
        return $"{DisplayName}{hint} ({IndexText(backend)})";
    }

    /// <summary><c>index 1</c>, <c>MSMF index 0</c> or <c>DSHOW index 1; MSMF index may differ</c>.</summary>
    public string IndexText(CaptureBackend backend = CaptureBackend.DShow) => backend switch
    {
        _ when !UsesMsmfOrder(backend) => string.Create(CultureInfo.InvariantCulture, $"index {Index}"),
        _ when MsmfIndex is { } m => string.Create(CultureInfo.InvariantCulture, $"MSMF index {m}"),
        _ => string.Create(CultureInfo.InvariantCulture, $"DSHOW index {Index}; MSMF index may differ"),
    };

    public override string ToString() => Label();
}

/// <summary>Lists the video capture devices connected now.</summary>
public interface ICameraDeviceEnumerator
{
    /// <summary>The connected devices in DirectShow index order. May take a few hundred milliseconds (it reads each device's formats).</summary>
    IReadOnlyList<CameraDevice> List();
}

/// <summary>A remembered camera choice: matched by <see cref="Id"/>, then <see cref="Name"/>, then <see cref="Index"/>.</summary>
public sealed record CameraSelection(string? Id, string? Name, int? Index)
{
    public static CameraSelection From(CameraDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return new CameraSelection(device.Id, device.DisplayName, device.Index);
    }

    /// <summary>The name to show when the camera isn't connected.</summary>
    public string Describe() => Name
        ?? (Index is { } i ? string.Create(CultureInfo.InvariantCulture, $"Camera index {i}") : Id ?? "Camera");
}

/// <summary>The outcome of looking a camera up by a <c>--device</c> value.</summary>
public sealed record CameraLookup(CameraDevice? Device, string? Error)
{
    public static CameraLookup Found(CameraDevice device) => new(device, null);

    public static CameraLookup NotFound(string error) => new(null, error);
}

/// <summary>Pure helpers for naming, labelling and finding cameras (no hardware access).</summary>
public static class CameraDeviceCatalog
{
    /// <summary>A raw device as an enumerator reads it, before names are made unique.</summary>
    public sealed record RawDevice(int Index, string Name, string? DevicePath, IReadOnlyList<CameraMode> Modes);

    /// <summary>
    /// Builds the picker list: names are made unique (<c>HD USB CAMERA</c>, <c>HD USB CAMERA #2</c>, … in index
    /// order) and each device is matched to its MSMF index by path, else by a name only one device has.
    /// </summary>
    public static IReadOnlyList<CameraDevice> Build(
        IEnumerable<RawDevice> devices,
        IEnumerable<(int Index, string Name, string? Path)>? msmf = null)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var raw = devices.OrderBy(d => d.Index).ToList();
        var msmfList = msmf?.ToList();
        var seen = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var result = new List<CameraDevice>(raw.Count);
        foreach (var d in raw)
        {
            var name = string.IsNullOrWhiteSpace(d.Name)
                ? string.Create(CultureInfo.InvariantCulture, $"Camera {d.Index}")
                : d.Name.Trim();
            var count = seen.TryGetValue(name, out var n) ? n + 1 : 1;
            seen[name] = count;
            var display = count == 1 ? name : string.Create(CultureInfo.InvariantCulture, $"{name} #{count}");

            int? msmfIndex = null;
            if (msmfList is not null)
            {
                var unique = raw.Count(r => string.Equals(r.Name?.Trim(), name, StringComparison.OrdinalIgnoreCase)) == 1;
                msmfIndex = MatchByPath(d.DevicePath, unique ? name : null, msmfList);
            }

            result.Add(new CameraDevice(d.Index, msmfIndex, name, display, d.DevicePath, d.Modes));
        }

        return result;
    }

    /// <summary>
    /// The part of a device interface path that identifies the device instance, without the interface class GUID:
    /// <c>\\?\usb#vid_32e4&amp;pid_0317&amp;mi_00#6&amp;37ae7eb1&amp;0&amp;0000#{guid}\global</c> → <c>usb#vid_32e4&amp;pid_0317&amp;mi_00#6&amp;37ae7eb1&amp;0&amp;0000</c>.
    /// DirectShow and Media Foundation give the same key for the same camera. It can change if the camera is
    /// moved to another USB port, which is why a saved choice falls back to the name.
    /// </summary>
    public static string? InstanceKey(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        var p = path.Trim();
        if (p.StartsWith(@"\\?\", StringComparison.Ordinal))
        {
            p = p[4..];
        }

        var brace = p.IndexOf("#{", StringComparison.Ordinal);
        if (brace >= 0)
        {
            p = p[..brace];
        }

        return p.ToLowerInvariant();
    }

    /// <summary><c>VID_32E4 PID_0317</c> from a USB device path, or null.</summary>
    public static string? UsbId(string? path)
    {
        var key = InstanceKey(path);
        if (key is null)
        {
            return null;
        }

        var vid = Field(key, "vid_");
        var pid = Field(key, "pid_");
        return vid is null || pid is null ? null : $"VID_{vid.ToUpperInvariant()} PID_{pid.ToUpperInvariant()}";

        static string? Field(string key, string prefix)
        {
            var at = key.IndexOf(prefix, StringComparison.Ordinal);
            if (at < 0 || at + prefix.Length + 4 > key.Length)
            {
                return null;
            }

            return key.Substring(at + prefix.Length, 4);
        }
    }

    /// <summary>Finds the index in <paramref name="candidates"/> of the device with <paramref name="path"/>'s instance key, or failing that the only one named <paramref name="name"/>.</summary>
    public static int? MatchByPath(string? path, string? name, IEnumerable<(int Index, string Name, string? Path)> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var list = candidates.ToList();
        var key = InstanceKey(path);
        if (key is not null)
        {
            foreach (var c in list)
            {
                if (InstanceKey(c.Path) == key)
                {
                    return c.Index;
                }
            }
        }

        if (name is null)
        {
            return null;
        }

        var byName = list.Where(c => string.Equals(c.Name?.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)).ToList();
        return byName.Count == 1 ? byName[0].Index : null;
    }

    /// <summary>
    /// <c>4K MJPEG</c>, <c>1080p MJPEG</c>, <c>720p MJPEG</c>, else the largest size such as <c>640×480 MJPEG</c>; null without MJPEG modes.
    /// </summary>
    public static string? CapabilityHint(IReadOnlyList<CameraMode>? jpegModes)
    {
        if (jpegModes is null || jpegModes.Count == 0)
        {
            return null;
        }

        var largest = jpegModes.MaxBy(m => (long)m.Width * m.Height)!;
        var size = (largest.Width, largest.Height) switch
        {
            ( >= 3840, >= 2160) => "4K",
            (2560, 1440) => "1440p",
            (1920, 1080) => "1080p",
            (1280, 720) => "720p",
            var (w, h) => string.Create(CultureInfo.InvariantCulture, $"{w}×{h}"),
        };
        return $"{size} MJPEG";
    }

    /// <summary>
    /// Finds the camera a remembered <paramref name="selection"/> refers to: the same device id, else the same
    /// (unique) name, else — only when the selection has neither id nor name, as from <c>--Device 1</c> — the
    /// same index. Returns null when the camera isn't connected: it never quietly picks a different camera.
    /// </summary>
    public static CameraDevice? Match(IReadOnlyList<CameraDevice> devices, CameraSelection? selection)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (selection is null)
        {
            return null;
        }

        if (selection.Id is { Length: > 0 } id)
        {
            var key = id.ToLowerInvariant();
            if (devices.FirstOrDefault(d => d.Id == key) is { } byId)
            {
                return byId;
            }
        }

        if (selection.Name is { Length: > 0 } name)
        {
            // The display name first (it is unique), then the plain name when only one device has it.
            if (devices.FirstOrDefault(d => string.Equals(d.DisplayName, name, StringComparison.OrdinalIgnoreCase)) is { } byDisplay)
            {
                return byDisplay;
            }

            var byName = devices.Where(d => string.Equals(d.Name, name, StringComparison.OrdinalIgnoreCase)).ToList();
            return byName.Count switch
            {
                1 => byName[0],
                > 1 => byName.FirstOrDefault(d => d.Index == selection.Index),
                _ => null,
            };
        }

        return selection.Index is { } index && selection.Id is null
            ? devices.FirstOrDefault(d => d.Index == index)
            : null;
    }

    /// <summary>
    /// Finds a camera from a <c>--device</c> value: a number is a DirectShow index; otherwise an exact name that only one camera has, an exact display name
    /// (<c>HD USB CAMERA #2</c>), a device id, then a name containing the text. Several matches are
    /// an error that lists them, rather than a guess.
    /// </summary>
    public static CameraLookup Find(IReadOnlyList<CameraDevice> devices, string? spec)
    {
        ArgumentNullException.ThrowIfNull(devices);
        var text = spec?.Trim().Trim('"') ?? string.Empty;
        if (text.Length == 0)
        {
            return CameraLookup.NotFound("No camera given.");
        }

        if (TryParseIndex(text, out var index))
        {
            return devices.FirstOrDefault(d => d.Index == index) is { } byIndex
                ? CameraLookup.Found(byIndex)
                : CameraLookup.NotFound(string.Create(CultureInfo.InvariantCulture, $"There is no camera with index {index}. {Available(devices)}"));
        }

        // A name several cameras share is ambiguous, even though the first of them shows it unnumbered.
        var exact = devices.Where(d => string.Equals(d.Name, text, StringComparison.OrdinalIgnoreCase)).ToList();
        if (exact.Count == 1)
        {
            return CameraLookup.Found(exact[0]);
        }

        if (exact.Count == 0 && devices.FirstOrDefault(d => string.Equals(d.DisplayName, text, StringComparison.OrdinalIgnoreCase)) is { } byDisplay)
        {
            return CameraLookup.Found(byDisplay);
        }

        if (exact.Count == 0 && devices.FirstOrDefault(d => d.Id is not null && d.Id == InstanceKey(text)) is { } byId)
        {
            return CameraLookup.Found(byId);
        }

        var matches = exact.Count > 1
            ? exact
            : devices.Where(d => d.DisplayName.Contains(text, StringComparison.OrdinalIgnoreCase)).ToList();
        return matches.Count switch
        {
            1 => CameraLookup.Found(matches[0]),
            0 => CameraLookup.NotFound($"No camera matches '{text}'. {Available(devices)}"),
            _ => CameraLookup.NotFound($"'{text}' matches {matches.Count} cameras: {string.Join(", ", matches.Select(m => m.Label()))}. Use the full name (with #2 etc.) or the index."),
        };
    }

    /// <summary>True when <paramref name="text"/> is a whole non-negative number (a device index).</summary>
    public static bool TryParseIndex(string? text, out int index) =>
        int.TryParse(text?.Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out index);

    /// <summary>
    /// The camera to pre-select when nothing is remembered: the one with the largest MJPEG mode (the sky camera
    /// rather than a laptop's built-in one), first by index on a tie; null when there are no cameras.
    /// </summary>
    public static CameraDevice? DefaultChoice(IReadOnlyList<CameraDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return devices
            .OrderByDescending(d => d.LargestJpegMode is { } m ? (long)m.Width * m.Height : 0)
            .ThenBy(d => d.Index)
            .FirstOrDefault();
    }

    /// <summary>Lines for a <c>--list-devices</c> listing.</summary>
    public static IEnumerable<string> Describe(IReadOnlyList<CameraDevice> devices)
    {
        ArgumentNullException.ThrowIfNull(devices);
        if (devices.Count == 0)
        {
            yield return "No video capture devices found.";
            yield break;
        }

        foreach (var d in devices)
        {
            var largest = d.LargestJpegMode;
            var mode = largest is null
                ? "no MJPEG modes"
                : string.Create(CultureInfo.InvariantCulture, $"largest MJPEG {largest.Width}x{largest.Height} @ {largest.FramesPerSecond:0.###} fps");
            var msmf = d.MsmfIndex is { } m ? m.ToString(CultureInfo.InvariantCulture) : "?";
            yield return string.Create(CultureInfo.InvariantCulture, $"{d.Index}: {d.DisplayName}  (DSHOW {d.Index}, MSMF {msmf}; {mode}{(d.UsbId is { } u ? $"; {u}" : string.Empty)})");
            yield return $"    {d.DevicePath}";
        }
    }

    /// <summary>
    /// A device that is streaming can list no formats while another app (or this one) holds it. Keeps the modes
    /// read earlier for the same device id, so its capability hint doesn't vanish from the picker.
    /// </summary>
    public static IReadOnlyList<CameraDevice> KeepKnownModes(IReadOnlyList<CameraDevice> fresh, IReadOnlyList<CameraDevice>? previous)
    {
        ArgumentNullException.ThrowIfNull(fresh);
        if (previous is null || previous.Count == 0)
        {
            return fresh;
        }

        return [.. fresh.Select(d => d.Modes.Count == 0 && d.Id is not null
            && previous.FirstOrDefault(p => p.Id == d.Id && p.Modes.Count > 0) is { } known
                ? d with { Modes = known.Modes }
                : d)];
    }

    private static string Available(IReadOnlyList<CameraDevice> devices) => devices.Count == 0
        ? "No cameras are connected."
        : $"Cameras: {string.Join(", ", devices.Select(d => d.Label()))}.";
}
