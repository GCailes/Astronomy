using System.Diagnostics;
using System.IO;
using System.Text.Json;
using SkyCam.Core.Astronomy;

namespace SkyCam.App.Services;

/// <summary>
/// The recording choices and the clock that Live view remembers between runs, so an unattended start
/// (<c>--Record true --AutoStart true</c>) uses them. Command-line options still win for that run.
/// </summary>
public sealed record LiveSettings
{
    public string? RecordRoot { get; init; }

    public double RecordFps { get; init; }

    public double MinFreeGb { get; init; } = 20;

    /// <summary>Record only while the Sun is below <see cref="SunAltitude"/> at the site.</summary>
    public bool Schedule { get; init; }

    /// <summary>Site latitude, degrees north.</summary>
    public double Latitude { get; init; } = 52.5;

    /// <summary>Site longitude, degrees east (west is negative).</summary>
    public double Longitude { get; init; } = -1.5;

    public double SunAltitude { get; init; } = SunPosition.NauticalTwilightDeg;

    public bool ClockUtc { get; init; }
}

/// <summary>Loads and saves <see cref="LiveSettings"/>.</summary>
public interface ILiveSettingsStore
{
    LiveSettings Load();

    void Save(LiveSettings settings);
}

/// <summary>Keeps <see cref="LiveSettings"/> in <c>%LOCALAPPDATA%\SkyCam\live-settings.json</c>; problems are logged, not thrown.</summary>
public sealed class LiveSettingsStore(string? path = null) : ILiveSettingsStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public static string DefaultPath { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SkyCam", "live-settings.json");

    public string FilePath { get; } = path ?? DefaultPath;

    public LiveSettings Load()
    {
        try
        {
            return File.Exists(FilePath) ? JsonSerializer.Deserialize<LiveSettings>(File.ReadAllText(FilePath), Json) ?? new() : new();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or NotSupportedException)
        {
            Trace.TraceWarning($"Could not read the Live view settings from {FilePath}: {ex.Message}");
            return new();
        }
    }

    public void Save(LiveSettings settings)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(settings, Json));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"Could not save the Live view settings to {FilePath}: {ex.Message}");
        }
    }
}

/// <summary>Remembers nothing (tests, and runs that must not change the saved settings).</summary>
public sealed class NoLiveSettingsStore : ILiveSettingsStore
{
    public LiveSettings Load() => new();

    public void Save(LiveSettings settings)
    {
    }
}
