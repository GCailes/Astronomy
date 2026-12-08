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
