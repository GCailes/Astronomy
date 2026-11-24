using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkyCam.Simulation.GroundTruth;

/// <summary>Reads and writes ground truth as JSON lines (one <see cref="GroundTruthRecord"/> per line).</summary>
public static class GroundTruthLog
{
    public const string DefaultFileName = "groundtruth.jsonl";

    public static JsonSerializerOptions JsonOptions { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals,
    };

    public static string ToJsonLine(GroundTruthRecord record) => JsonSerializer.Serialize(record, JsonOptions);

    public static GroundTruthRecord FromJsonLine(string line) =>
        JsonSerializer.Deserialize<GroundTruthRecord>(line, JsonOptions)
        ?? throw new InvalidDataException("Empty ground-truth line.");

    public static IReadOnlyList<GroundTruthRecord> Read(TextReader reader)
    {
        ArgumentNullException.ThrowIfNull(reader);
        var records = new List<GroundTruthRecord>();
        while (reader.ReadLine() is { } line)
        {
            if (!string.IsNullOrWhiteSpace(line))
            {
                records.Add(FromJsonLine(line));
            }
        }

        return records;
    }

    public static IReadOnlyList<GroundTruthRecord> ReadFile(string path)
    {
        using var reader = new StreamReader(path, Encoding.UTF8);
        return Read(reader);
    }
}

/// <summary>Appends ground-truth records to a JSON-lines file as they happen. Thread-safe.</summary>
public sealed class GroundTruthWriter : IDisposable
{
    private readonly TextWriter _writer;
    private readonly Lock _lock = new();

    public GroundTruthWriter(string path, bool append = false)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (directory is not null)
        {
            Directory.CreateDirectory(directory);
        }

        _writer = new StreamWriter(path, append, new UTF8Encoding(false)) { NewLine = "\n" };
    }

    public GroundTruthWriter(TextWriter writer) => _writer = writer;

    public void Write(GroundTruthRecord record)
    {
        var line = GroundTruthLog.ToJsonLine(record);
        lock (_lock)
        {
            _writer.WriteLine(line);
            _writer.Flush();
        }
    }

    public void Dispose()
    {
        lock (_lock)
        {
            _writer.Dispose();
        }
    }
}
