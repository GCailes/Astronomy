using System.Diagnostics;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;
using SkyCam.Core;
using SkyCam.Core.Devices;

namespace ScopeCam.Core;

/// <summary>What ScopeCam remembers between runs.</summary>
public sealed record ScopeSettings
{
    public static ScopeSettings Default { get; } = new();

    /// <summary>The finder camera, by device id and name (not just index, which changes when cameras are plugged in).</summary>
    public CameraSelection? Finder { get; init; }

    public CameraSelection? Eyepiece { get; init; }

    /// <summary>The resolution chosen for each camera, keyed by <see cref="CameraModeList.PreferenceKey"/>.</summary>
    public IReadOnlyDictionary<string, CameraMode> Modes { get; init; } = new Dictionary<string, CameraMode>();

    /// <summary>Recordings folder; null for <see cref="DefaultRecordRoot"/>.</summary>
    public string? RecordRoot { get; init; }

    public bool RecordFinder { get; init; } = true;

    public bool RecordEyepiece { get; init; } = true;

    /// <summary>Recording stops when the drive has less free space than this.</summary>
    public double MinFreeGb { get; init; } = 10;

    public ViewLayout Layout { get; init; } = ViewLayout.SideBySide;

    /// <summary>The finder's share of the width when both are shown (the splitter), 0.1–0.9.</summary>
    public double SplitRatio { get; init; } = 0.5;

    public bool FinderCrosshair { get; init; }

    public bool EyepieceCrosshair { get; init; }

    /// <summary>The toolbar clock shows UTC rather than local time.</summary>
    public bool ClockUtc { get; init; }

    /// <summary>How the finder's picture was turned, zoomed and panned.</summary>
    public CameraDisplay FinderDisplay { get; init; } = CameraDisplay.Default;

    public CameraDisplay EyepieceDisplay { get; init; } = CameraDisplay.Default;

    /// <summary>Whether the toolbar is shown (Ctrl+H hides it).</summary>
    public bool ShowToolbar { get; init; } = true;

    /// <summary>Where the main window was, and its size; null the first time.</summary>
    public WindowPlacement? Window { get; init; }

    public CameraDisplay DisplayFor(ScopeCamera camera) => camera == ScopeCamera.Finder ? FinderDisplay : EyepieceDisplay;

    public ScopeSettings WithDisplay(ScopeCamera camera, CameraDisplay display) =>
        camera == ScopeCamera.Finder ? this with { FinderDisplay = display } : this with { EyepieceDisplay = display };

    public bool CrosshairFor(ScopeCamera camera) => camera == ScopeCamera.Finder ? FinderCrosshair : EyepieceCrosshair;

    public ScopeSettings WithCrosshair(ScopeCamera camera, bool on) =>
        camera == ScopeCamera.Finder ? this with { FinderCrosshair = on } : this with { EyepieceCrosshair = on };

    /// <summary>Keeps a splitter position usable: both cameras keep at least a tenth of the width.</summary>
    public static double ClampSplit(double ratio) => double.IsFinite(ratio) ? Math.Clamp(ratio, 0.1, 0.9) : 0.5;

    /// <summary><c>%USERPROFILE%\ScopeCam\recordings</c>.</summary>
    public static string DefaultRecordRoot { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "ScopeCam", "recordings");

    public CameraSelection? SelectionFor(ScopeCamera camera) => camera == ScopeCamera.Finder ? Finder : Eyepiece;

    public ScopeSettings WithSelection(ScopeCamera camera, CameraSelection? selection) =>
        camera == ScopeCamera.Finder ? this with { Finder = selection } : this with { Eyepiece = selection };

    public bool RecordFor(ScopeCamera camera) => camera == ScopeCamera.Finder ? RecordFinder : RecordEyepiece;

    public ScopeSettings WithRecord(ScopeCamera camera, bool record) =>
        camera == ScopeCamera.Finder ? this with { RecordFinder = record } : this with { RecordEyepiece = record };

    public CameraMode? ModeFor(string key) => Modes.TryGetValue(key, out var mode) ? mode : null;

    public ScopeSettings WithMode(string key, CameraMode mode) =>
        this with { Modes = new Dictionary<string, CameraMode>(Modes, StringComparer.Ordinal) { [key] = mode } };
}

/// <summary>
/// One camera's display: rotation (degrees clockwise), zoom and pan (see <see cref="ViewTransform"/>), and whether its
/// picture turns red in night vision (false: it keeps its colours, still dimmed).
/// </summary>
public sealed record CameraDisplay(double Rotation = 0, double Zoom = 1, double CenterX = 0.5, double CenterY = 0.5, bool NightVisionTint = true)
{
    public static CameraDisplay Default { get; } = new();

    [JsonIgnore]
    public ViewTransform View => new(Zoom, CenterX, CenterY);

    /// <summary>Out-of-range values (a hand-edited file) back to something usable.</summary>
    public CameraDisplay Cleaned() => new(
        ImageRotation.Normalize(Rotation),
        double.IsFinite(Zoom) && Zoom >= 1 ? Math.Min(Zoom, 1000) : 1,
        double.IsFinite(CenterX) ? Math.Clamp(CenterX, 0, 1) : 0.5,
        double.IsFinite(CenterY) ? Math.Clamp(CenterY, 0, 1) : 0.5,
        NightVisionTint);
}

/// <summary>The main window's place and size (in device-independent units), and whether it was maximised.</summary>
public sealed record WindowPlacement(double Left, double Top, double Width, double Height, bool Maximized);

/// <summary>Keeps <see cref="ScopeSettings"/> in <c>%LOCALAPPDATA%\ScopeCam\scopecam-settings.json</c>.</summary>
public static class ScopeSettingsFile
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ScopeCam", "scopecam-settings.json");

    /// <summary>The saved settings, or <see cref="ScopeSettings.Default"/> if there are none or the file can't be read.</summary>
    public static ScopeSettings Load(string? path = null)
    {
        path ??= DefaultPath;
        try
        {
            if (!File.Exists(path))
            {
                return ScopeSettings.Default;
            }

            var settings = JsonSerializer.Deserialize<ScopeSettings>(File.ReadAllText(path), Json) ?? ScopeSettings.Default;
            var modes = settings.Modes
                .Where(kv => kv.Value is { Width: > 0, Height: > 0 })
                .ToDictionary(kv => kv.Key, kv => kv.Value, StringComparer.Ordinal);
            return settings with
            {
                Finder = Clean(settings.Finder),
                Eyepiece = Clean(settings.Eyepiece),
                Modes = modes,
                MinFreeGb = settings.MinFreeGb >= 0 ? settings.MinFreeGb : ScopeSettings.Default.MinFreeGb,
                Layout = Enum.IsDefined(settings.Layout) ? settings.Layout : ViewLayout.SideBySide,
                SplitRatio = ScopeSettings.ClampSplit(settings.SplitRatio),
                FinderDisplay = (settings.FinderDisplay ?? CameraDisplay.Default).Cleaned(),
                EyepieceDisplay = (settings.EyepieceDisplay ?? CameraDisplay.Default).Cleaned(),
                Window = settings.Window is { Width: > 0, Height: > 0 } w && double.IsFinite(w.Left) && double.IsFinite(w.Top) ? w : null,
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Trace.TraceWarning($"Could not read ScopeCam settings from {path}: {ex.Message}");
            if (ex is JsonException or NotSupportedException)
            {
                // Keep the damaged (perhaps hand-edited) file, so saving the defaults doesn't lose it.
                try
                {
                    File.Move(path, path + ".unreadable", overwrite: true);
                }
                catch (Exception moveError) when (moveError is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Could not keep the unreadable settings file aside: {moveError.Message}");
                }
            }

            return ScopeSettings.Default;
        }

        static CameraSelection? Clean(CameraSelection? s) => s is { Id: null, Name: null, Index: null } ? null : s;
    }

    /// <summary>Writes the settings; failures are logged, not thrown.</summary>
    public static void Save(ScopeSettings settings, string? path = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        path ??= DefaultPath;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(settings, Json));
            File.Move(temp, path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save ScopeCam settings to {path}: {ex.Message}");
        }
    }
}
