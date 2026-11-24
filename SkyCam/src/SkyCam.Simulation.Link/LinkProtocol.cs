using System.Text.Json;
using System.Text.Json.Serialization;
using SkyCam.Core;
using SkyCam.Simulation.GroundTruth;

namespace SkyCam.Simulation.Link;

/// <summary>
/// Names and message types of the Simulator ↔ main app link (plan §6.3): a memory-mapped ring of frame slots
/// for pixels, and a named pipe carrying one JSON message per line for control and metadata.
/// </summary>
public static class LinkProtocol
{
    public const int Version = 1;

    /// <summary>The channel used when none is given; one Simulator serves one channel.</summary>
    public const string DefaultChannel = "default";

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string PipeName(string channel) => $"SkyCam.Simulator.{channel}";

    public static string Serialize(LinkMessage message) => JsonSerializer.Serialize(message, JsonOptions);

    public static LinkMessage Deserialize(string line) =>
        JsonSerializer.Deserialize<LinkMessage>(line, JsonOptions) ?? throw new InvalidDataException("Empty link message.");
}

/// <summary>Message types on the pipe.</summary>
public static class LinkMessageTypes
{
    // Server → client.
    public const string Hello = "hello";
    public const string Frame = "frame";
    public const string GroundTruth = "groundTruth";
    public const string Settings = "settings";
    public const string Error = "error";

    // Client → server.
    public const string Start = "start";
    public const string Stop = "stop";
    public const string Apply = "apply";
    public const string ReadBack = "readBack";
}

/// <summary>One message on the pipe. Only the fields relevant to <see cref="Type"/> are set.</summary>
public sealed record LinkMessage
{
    public required string Type { get; init; }

    /// <summary>Request id, echoed in the reply to <c>apply</c> / <c>readBack</c>.</summary>
    public long? Id { get; init; }

    // hello
    public int? Version { get; init; }

    public string? Name { get; init; }

    public string? MapName { get; init; }

    public int? SlotCount { get; init; }

    public long? SlotSize { get; init; }

    public CameraCapabilities? Capabilities { get; init; }

    // frame
    public int? Slot { get; init; }

    public long? Sequence { get; init; }

    public DateTimeOffset? TimestampUtc { get; init; }

    // frame, settings, apply
    public CameraSettings? Settings { get; init; }

    // groundTruth
    public GroundTruthRecord? GroundTruth { get; init; }

    // error
    public string? Error { get; init; }
}
