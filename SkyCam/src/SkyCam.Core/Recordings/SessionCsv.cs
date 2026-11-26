using System.Globalization;
using System.Text;

namespace SkyCam.Core.Recordings;

/// <summary>One line of a session's per-frame CSV (<c>logs\recording_&lt;id&gt;.csv</c>).</summary>
public sealed record FrameRecord
{
    public required DateTimeOffset TimestampUtc { get; init; }

    public required string File { get; init; }

    public long? Sequence { get; init; }

    public long? Bytes { get; init; }

    /// <summary>Exposure in the driver's units.</summary>
    public double? Exposure { get; init; }

    public double? Gain { get; init; }

    public bool? AutoExposure { get; init; }

    /// <summary>"passthrough" or "reencoded".</summary>
    public string? Encoding { get; init; }

    public double? ExposureSeconds { get; init; }

    public double? IntervalMs { get; init; }

    /// <summary>The recorder's own gap figure (missing ms) for the interval before this frame; null when none.</summary>
    public double? GapMs { get; init; }
}

/// <summary>
/// Parses the recorder's per-frame CSV. Columns are found by their header names, so added or reordered columns are
/// tolerated; <c>timestamp_utc</c> and <c>file</c> are required. Lines that can't be read are skipped and counted.
/// </summary>
public sealed class SessionCsvParser
{
    private Dictionary<string, int>? _columns;

    public bool HasHeader => _columns is not null;

    public int SkippedLines { get; private set; }

    /// <summary>Parses a whole CSV.</summary>
    public static IReadOnlyList<FrameRecord> ParseAll(string text, out int skipped)
    {
        var parser = new SessionCsvParser();
        var records = new List<FrameRecord>();
        foreach (var line in text.Split('\n'))
        {
            if (parser.ParseLine(line) is { } record)
            {
                records.Add(record);
            }
        }

        skipped = parser.SkippedLines;
        return records;
    }

    /// <summary>Feeds one complete line (the header first). Returns a record for a data line, else null.</summary>
    public FrameRecord? ParseLine(string line)
    {
        line = line.TrimEnd('\r').TrimStart('﻿');
        if (line.Length == 0)
        {
            return null;
        }

        var fields = line.Split(',');
        if (_columns is null)
        {
            var columns = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            for (var i = 0; i < fields.Length; i++)
            {
                columns[fields[i].Trim()] = i;
            }

            if (!columns.ContainsKey("timestamp_utc") || !columns.ContainsKey("file"))
            {
                SkippedLines++;
                return null;
            }

            _columns = columns;
            return null;
        }

        string? Field(string name) =>
            _columns.TryGetValue(name, out var i) && i < fields.Length && fields[i].Length > 0 ? fields[i].Trim() : null;

        if (!DateTimeOffset.TryParse(
                Field("timestamp_utc"),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var timestamp)
            || Field("file") is not { } file)
        {
            SkippedLines++;
            return null;
        }

        return new FrameRecord
        {
            TimestampUtc = timestamp,
            File = file,
            Sequence = Long(Field("sequence")),
            Bytes = Long(Field("bytes")),
            Exposure = Double(Field("exposure")),
            Gain = Double(Field("gain")),
            AutoExposure = Field("auto_exposure") switch
            {
                "1" => true,
                "0" => false,
                _ => null,
            },
            Encoding = Field("encoding"),
            ExposureSeconds = Double(Field("exposure_s")),
            IntervalMs = Double(Field("interval_ms")),
            GapMs = Double(Field("gap_ms")),
        };
    }

    private static long? Long(string? s) => long.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var v) ? v : null;

    private static double? Double(string? s) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
}

/// <summary>
/// Reads a CSV that is still being appended to: each <see cref="ReadNew"/> opens the file with shared access, reads
/// from where the last call stopped and returns only complete lines. A trailing partial line is kept for next time.
/// The file is never held open between calls.
/// </summary>
public sealed class SessionCsvTail(string path)
{
    private readonly SessionCsvParser _parser = new();
    private readonly StringBuilder _partial = new();
    private readonly Decoder _decoder = new UTF8Encoding(false).GetDecoder();
    private long _offset;

    public string Path { get; } = path;

    public int SkippedLines => _parser.SkippedLines;

    /// <summary>Bytes consumed so far.</summary>
    public long Offset => _offset;

    public IReadOnlyList<FrameRecord> ReadNew()
    {
        var result = new List<FrameRecord>();
        byte[] chunk;
        try
        {
            using var stream = SharedFile.OpenRead(Path);
            if (stream.Length < _offset)
            {
                // Truncated or replaced: start again.
                Reset();
            }

            var available = stream.Length - _offset;
            if (available <= 0)
            {
                return result;
            }

            stream.Seek(_offset, SeekOrigin.Begin);
            chunk = new byte[available];
            var read = 0;
            while (read < chunk.Length)
            {
                var n = stream.Read(chunk, read, chunk.Length - read);
                if (n == 0)
                {
                    break;
                }

                read += n;
            }

            if (read < chunk.Length)
            {
                Array.Resize(ref chunk, read);
            }
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return result;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return result; // try again next poll
        }

        _offset += chunk.Length;
        var chars = new char[_decoder.GetCharCount(chunk, 0, chunk.Length)];
        _decoder.GetChars(chunk, 0, chunk.Length, chars, 0);
        foreach (var c in chars)
        {
            if (c == '\n')
            {
                if (_parser.ParseLine(_partial.ToString()) is { } record)
                {
                    result.Add(record);
                }

                _partial.Clear();
            }
            else
            {
                _partial.Append(c);
            }
        }

        return result;
    }

    private void Reset()
    {
        _offset = 0;
        _partial.Clear();
        _decoder.Reset();
    }
}
