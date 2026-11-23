using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkyCam.Core.Storage;

/// <summary>
/// The JSON sidecar saved next to every product (clip, still, stack, recording), plan §4.4.
/// </summary>
public sealed record SidecarMetadata
{
    public const int CurrentSchemaVersion = 1;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>When the sidecar was written, from the injected <see cref="TimeProvider"/>.</summary>
    public required DateTimeOffset CreatedUtc { get; init; }

    /// <summary>File name of the product this sidecar describes.</summary>
    public required string Product { get; init; }

    public ProductKind? Kind { get; init; }

    public required SourceInfo Source { get; init; }

    /// <summary>Camera settings actually applied while the product was captured.</summary>
    public CameraSettings? Camera { get; init; }

    public required SoftwareInfo Software { get; init; }

    public IReadOnlyList<DetectorInfo> Detectors { get; init; } = [];

    /// <summary>Timestamp of the first frame in the product, if known.</summary>
    public DateTimeOffset? FirstFrameUtc { get; init; }

    /// <summary>Timestamp of the last frame in the product, if known.</summary>
    public DateTimeOffset? LastFrameUtc { get; init; }

    public long? FrameCount { get; init; }
}

/// <summary>Where the frames came from.</summary>
/// <param name="Name">Display name of the source.</param>
/// <param name="Kind">"webcam", "replay", "simulator", …</param>
/// <param name="Detail">Device path, replay file, scenario seed, …</param>
public sealed record SourceInfo(string Name, string Kind, string? Detail = null);

public sealed record SoftwareInfo(string Name, string Version)
{
    /// <summary>Uses the assembly's informational version (which includes the git commit when built from a repo).</summary>
    public static SoftwareInfo FromAssembly(Assembly assembly)
    {
        ArgumentNullException.ThrowIfNull(assembly);
        var name = assembly.GetName();
        var version = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? name.Version?.ToString()
            ?? "unknown";
        return new SoftwareInfo(name.Name ?? "unknown", version);
    }
}

/// <summary>A detector and the parameters it ran with, stored as arbitrary JSON.</summary>
public sealed record DetectorInfo(string Name, JsonElement Parameters)
{
    /// <summary>Captures <paramref name="parameters"/> (typically the detector's options record) as JSON.</summary>
    public static DetectorInfo Create<T>(string name, T parameters) =>
        new(name, JsonSerializer.SerializeToElement(parameters, SidecarJson.Options));

    public T? GetParameters<T>() => Parameters.Deserialize<T>(SidecarJson.Options);
}

public static class SidecarJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
}

/// <summary>Creates, writes and reads sidecars. The sidecar for <c>X</c> is <c>X.json</c>.</summary>
public sealed class SidecarWriter
{
    private readonly TimeProvider _time;

    public SidecarWriter(TimeProvider time, SoftwareInfo software)
    {
        ArgumentNullException.ThrowIfNull(time);
        ArgumentNullException.ThrowIfNull(software);
        _time = time;
        Software = software;
    }

    public SoftwareInfo Software { get; }

    public static string GetSidecarPath(string productPath) => productPath + ".json";

    /// <summary>Builds a sidecar stamped with the current time from the <see cref="TimeProvider"/>.</summary>
    public SidecarMetadata Create(
        string productPath,
        SourceInfo source,
        CameraSettings? camera,
        IEnumerable<DetectorInfo>? detectors = null,
        ProductKind? kind = null) =>
        new()
        {
            CreatedUtc = _time.GetUtcNow(),
            Product = Path.GetFileName(productPath),
            Kind = kind,
            Source = source,
            Camera = camera,
            Software = Software,
            Detectors = detectors?.ToArray() ?? [],
        };

    /// <summary>Writes the sidecar atomically (temp file + rename) and returns its path.</summary>
    public static async Task<string> WriteAsync(string productPath, SidecarMetadata metadata, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(productPath);
        ArgumentNullException.ThrowIfNull(metadata);

        var path = GetSidecarPath(productPath);
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var temp = path + ".tmp";
        await using (var stream = File.Create(temp))
        {
            await JsonSerializer.SerializeAsync(stream, metadata, SidecarJson.Options, ct).ConfigureAwait(false);
        }

        File.Move(temp, path, overwrite: true);
        return path;
    }

    public static async Task<SidecarMetadata> ReadAsync(string sidecarPath, CancellationToken ct = default)
    {
        await using var stream = File.OpenRead(sidecarPath);
        return await JsonSerializer.DeserializeAsync<SidecarMetadata>(stream, SidecarJson.Options, ct).ConfigureAwait(false)
            ?? throw new InvalidDataException($"Empty sidecar: {sidecarPath}");
    }
}
