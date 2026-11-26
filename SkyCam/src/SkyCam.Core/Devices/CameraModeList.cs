using System.Globalization;

namespace SkyCam.Core.Devices;

/// <summary>
/// One entry in the Resolution drop-down: a size, pixel format and the fastest frame rate the camera advertises for
/// them, e.g. <c>3840 × 2160 (4K) · MJPEG · 30 fps</c>.
/// </summary>
/// <param name="FourCC">The pixel format code as the driver gives it, e.g. <c>MJPG</c> or <c>YUY2</c>.</param>
/// <param name="IsSlow">An uncompressed mode whose frame rate is low enough to matter (the USB link limits it).</param>
public sealed record CameraModeChoice(int Width, int Height, string FourCC, double? FramesPerSecond, bool IsSlow = false)
{
    /// <summary>True for MJPEG, the camera's own JPEGs (what the Standard capture method saves as they are).</summary>
    public bool IsMjpeg => CameraModeList.IsMjpeg(FourCC);

    /// <summary><c>MJPEG</c> for <c>MJPG</c>, otherwise the code itself (<c>YUY2</c>, <c>NV12</c>, …).</summary>
    public string FormatName => IsMjpeg ? "MJPEG" : FourCC;

    /// <summary>The drop-down text, e.g. <c>3840 × 2160 (4K) · MJPEG · 30 fps</c> or <c>1280 × 720 (720p) · YUY2 · 10 fps · slow</c>.</summary>
    public string Label
    {
        get
        {
            var size = string.Create(CultureInfo.InvariantCulture, $"{Width} × {Height}");
            if (CameraModeList.SizeName(Width, Height) is { } name)
            {
                size += $" ({name})";
            }

            var parts = new List<string> { size, FormatName };
            if (FramesPerSecond is { } fps)
            {
                parts.Add(string.Create(CultureInfo.InvariantCulture, $"{fps:0.##} fps"));
            }

            if (IsSlow)
            {
                parts.Add("slow");
            }

            return string.Join(" · ", parts);
        }
    }

    /// <summary>A one-line explanation of the pixel format and speed.</summary>
    public string ToolTip => IsMjpeg
        ? "MJPEG: the camera compresses each frame to a JPEG itself. Small files, full frame rate, and recordings keep the camera's own JPEGs."
        : IsSlow
            ? $"{FourCC}: uncompressed. At this size the USB link limits it to a few frames per second; recordings are re-compressed to JPEG."
            : $"{FourCC}: uncompressed (no JPEG artefacts). Recordings are compressed to JPEG by SkyCam.";

    /// <summary>The mode to remember or request.</summary>
    public CameraMode ToMode() => new(Width, Height, FourCC, FramesPerSecond);

    public override string ToString() => Label;
}

/// <summary>Builds the Resolution drop-down from a camera's advertised modes (pure; no hardware access).</summary>
public static class CameraModeList
{
    /// <summary>Uncompressed modes slower than this are left out (unless nothing else is left).</summary>
    public const double HideBelowFps = 5;

    /// <summary>Uncompressed modes slower than this are marked "slow".</summary>
    public const double SlowBelowFps = 15;

    public static bool IsMjpeg(CameraMode mode) => IsMjpeg(mode?.FourCC);

    public static bool IsMjpeg(string? fourCC) =>
        string.Equals(fourCC, "MJPG", StringComparison.OrdinalIgnoreCase) || string.Equals(fourCC, "MJPEG", StringComparison.OrdinalIgnoreCase);

    /// <summary><c>4K</c>, <c>1080p</c>, <c>720p</c>, <c>VGA</c>…, else megapixels for sizes of 1 MP or more (<c>5.0 MP</c>), else null.</summary>
    public static string? SizeName(int width, int height) => (width, height) switch
    {
        (4096, 2160) => "DCI 4K",
        (3840, 2160) => "4K",
        (2560, 1440) => "1440p",
        (1920, 1080) => "1080p",
        (1280, 720) => "720p",
        (640, 480) => "VGA",
        (320, 240) => "QVGA",
        _ when (long)width * height >= 1_000_000 => string.Create(CultureInfo.InvariantCulture, $"{width * (double)height / 1e6:0.0} MP"),
        _ => null,
    };

    /// <summary>
    /// The drop-down entries: one per size and pixel format at its fastest advertised rate (a camera lists most
    /// sizes again at 1 fps), largest first, MJPEG before uncompressed at the same size. Uncompressed modes under
    /// <see cref="HideBelowFps"/> are left out (4K YUY2 runs at about 1 fps), unless that would leave nothing;
    /// those under <see cref="SlowBelowFps"/> are marked slow.
    /// </summary>
    public static IReadOnlyList<CameraModeChoice> Build(IEnumerable<CameraMode>? modes)
    {
        if (modes is null)
        {
            return [];
        }

        var collapsed = modes
            .Where(m => m is { Width: > 0, Height: > 0 } && !string.IsNullOrWhiteSpace(m.FourCC))
            .GroupBy(m => (m.Width, m.Height, FourCC: Normalise(m.FourCC!)))
            .Select(g => (g.Key.Width, g.Key.Height, g.Key.FourCC, Fps: g.Max(m => m.FramesPerSecond)))
            .ToList();

        var shown = collapsed.Where(m => IsMjpeg(m.FourCC) || (m.Fps ?? 0) >= HideBelowFps).ToList();
        if (shown.Count == 0)
        {
            shown = collapsed;
        }

        return [.. shown
            .Select(m => new CameraModeChoice(m.Width, m.Height, m.FourCC, m.Fps, IsSlow: !IsMjpeg(m.FourCC) && (m.Fps ?? 0) < SlowBelowFps))
            .OrderByDescending(m => (long)m.Width * m.Height)
            .ThenByDescending(m => m.Width)
            .ThenByDescending(m => m.IsMjpeg)
            .ThenByDescending(m => m.FramesPerSecond ?? 0)
            .ThenBy(m => m.FourCC, StringComparer.Ordinal)];
    }

    /// <summary>The largest MJPEG mode; failing that the largest that isn't slow; failing that the first; null for an empty list.</summary>
    public static CameraModeChoice? Default(IReadOnlyList<CameraModeChoice> choices)
    {
        ArgumentNullException.ThrowIfNull(choices);
        return choices.FirstOrDefault(c => c.IsMjpeg) ?? choices.FirstOrDefault(c => !c.IsSlow) ?? choices.FirstOrDefault();
    }

    /// <summary>The entry with the remembered size and pixel format, or null.</summary>
    public static CameraModeChoice? Find(IReadOnlyList<CameraModeChoice> choices, CameraMode? saved)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (saved is null)
        {
            return null;
        }

        var sized = choices.Where(c => c.Width == saved.Width && c.Height == saved.Height).ToList();
        return saved.FourCC is { Length: > 0 } f
            ? sized.FirstOrDefault(c => string.Equals(c.FourCC, Normalise(f), StringComparison.Ordinal))
            : sized.FirstOrDefault();
    }

    /// <summary>
    /// The entry nearest a requested size (<c>--Width 1920 --Height 1080</c>): an exact size if there is one, else
    /// the closest by pixel count, then by width and height. MJPEG wins over uncompressed, then the faster mode.
    /// Either dimension may be null (only the other is matched). Null for an empty list.
    /// </summary>
    public static CameraModeChoice? Nearest(IReadOnlyList<CameraModeChoice> choices, int? width, int? height)
    {
        ArgumentNullException.ThrowIfNull(choices);
        if (choices.Count == 0)
        {
            return null;
        }

        if (width is null && height is null)
        {
            return Default(choices);
        }

        return choices
            .OrderBy(c => Distance(c, width, height))
            .ThenByDescending(c => c.IsMjpeg)
            .ThenBy(c => c.IsSlow)
            .ThenByDescending(c => c.FramesPerSecond ?? 0)
            .First();

        static double Distance(CameraModeChoice c, int? w, int? h)
        {
            // Pixel count first (log scale, so 2× too big and 2× too small are equally far), then the sides.
            var targetW = w ?? (h is { } hh ? hh * (double)c.Width / c.Height : c.Width);
            var targetH = h ?? (w is { } ww ? ww * (double)c.Height / c.Width : c.Height);
            var area = Math.Abs(Math.Log((double)c.Width * c.Height / (targetW * targetH)));
            var sides = Math.Abs(c.Width - targetW) + Math.Abs(c.Height - targetH);
            return (area * 1e6) + sides;
        }
    }

    /// <summary>The key a camera's remembered mode is stored under: its device id, else its display name.</summary>
    public static string PreferenceKey(CameraDevice device)
    {
        ArgumentNullException.ThrowIfNull(device);
        return device.Id ?? $"name:{device.DisplayName}";
    }

    private static string Normalise(string fourCC)
    {
        var f = fourCC.Trim().ToUpperInvariant();
        return f switch
        {
            "MJPEG" or "JPEG" => "MJPG",
            "YUYV" => "YUY2",
            _ => f,
        };
    }
}
