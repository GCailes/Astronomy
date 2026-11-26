using System.Globalization;
using System.Text.Json;
using SkyCam.Core.Recording;
using SkyCam.Core.Sources;
using SkyCam.Core.Storage;

namespace SkyCam.Core.Recordings;

public enum RecordingSessionKind
{
    /// <summary>A recorder session: a <c>logs\recording_&lt;id&gt;.json</c> sidecar (and usually a CSV).</summary>
    Recorded,

    /// <summary>Images in a product folder that no sidecar accounts for (e.g. replayed or simulated footage).</summary>
    Unindexed,
}

/// <summary>
/// A session found on disk, with the summary the browser shows. Summary figures come from the sidecar (cheap);
/// <see cref="RecordingIndex.LoadFrames"/> reads the CSV and folder for the exact frames.
/// </summary>
public sealed record RecordingSession
{
    public required string Id { get; init; }

    public required RecordingSessionKind Kind { get; init; }

    /// <summary>The night (folder date) the session is filed under; null for a folder opened directly.</summary>
    public DateOnly? Night { get; init; }

    /// <summary>Folders holding the frames (more than one if the session crossed a night rollover).</summary>
    public required IReadOnlyList<string> Folders { get; init; }

    public string? SidecarPath { get; init; }

    public string? CsvPath { get; init; }

    public string? LogPath { get; init; }

    public RecordingSessionInfo? Info { get; init; }

    public long FrameCount { get; init; }

    public long Bytes { get; init; }

    public DateTimeOffset? FirstFrameUtc { get; init; }

    public DateTimeOffset? LastFrameUtc { get; init; }

    public double? Coverage { get; init; }

    public long? Gaps { get; init; }

    public double? Exposure { get; init; }

    public double? Gain { get; init; }

    /// <summary>True while the recorder hasn't closed the session (no stop time in the sidecar).</summary>
    public bool IsOpen => Kind == RecordingSessionKind.Recorded && Info is { StoppedUtc: null };

    /// <summary>Product folder name the frames are in ("continuous", "events", …).</summary>
    public string FolderKind => Folders.Count > 0 ? Path.GetFileName(Folders[0].TrimEnd(Path.DirectorySeparatorChar)) : string.Empty;

    /// <summary>The newest instant the session is known to cover.</summary>
    public DateTimeOffset SortTimeUtc => LastFrameUtc ?? FirstFrameUtc ?? Info?.StartedUtc ?? DateTimeOffset.MinValue;
}

/// <summary>A night folder (<c>Root\YYYY\YYYY-MM-DD</c>) and its sessions, oldest first.</summary>
public sealed record RecordingNight(DateOnly Date, string Folder, IReadOnlyList<RecordingSession> Sessions)
{
    public long FrameCount => Sessions.Sum(s => s.FrameCount);

    public long Bytes => Sessions.Sum(s => s.Bytes);
}

/// <summary>
/// Finds recordings under a root laid out as <c>Root\YYYY\YYYY-MM-DD\{continuous,events,stacks,...,logs}</c>
/// (see <see cref="RecordingLayout"/>) and loads a session's frames. Read-only: files are opened with shared access
/// and never locked, so it can run while the recorder is writing.
/// </summary>
public static class RecordingIndex
{
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".jpg", ".jpeg", ".png", ".bmp", ".tif", ".tiff",
    };

    private static readonly string LogsFolder = RecordingLayout.FolderName(ProductKind.Logs);

    public static bool IsImageFile(string path) => ImageExtensions.Contains(Path.GetExtension(path));

    /// <summary>The UTC time in a frame file name such as <c>frame_20261214_021530_250.jpg</c>; null if none.</summary>
    public static DateTimeOffset? TryParseFrameTime(string fileName) =>
        ImageFolderMedia.TryParseTimestamp(Path.GetFileNameWithoutExtension(fileName));

    /// <summary>Scans every night under <paramref name="root"/>, oldest first.</summary>
    public static IReadOnlyList<RecordingNight> Scan(string root, CancellationToken ct = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        return FindNightFolders(root)
            .Select(n =>
            {
                ct.ThrowIfCancellationRequested();
                return ScanNight(n.Date, n.Folder);
            })
            .Where(n => n.Sessions.Count > 0)
            .ToList();
    }

    /// <summary>
    /// Night folders under <paramref name="root"/>, oldest first. <paramref name="root"/> may also be a year folder
    /// or a single night folder.
    /// </summary>
    public static IReadOnlyList<(DateOnly Date, string Folder)> FindNightFolders(string root)
    {
        if (!Directory.Exists(root))
        {
            return [];
        }

        var full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar);
        if (TryParseNight(Path.GetFileName(full)) is { } single)
        {
            return [(single, full)];
        }

        var nights = new List<(DateOnly, string)>();
        IEnumerable<string> years = IsYear(Path.GetFileName(full))
            ? [full]
            : SafeDirectories(full).Where(d => IsYear(Path.GetFileName(d)));
        foreach (var year in years)
        {
            foreach (var night in SafeDirectories(year))
            {
                if (TryParseNight(Path.GetFileName(night)) is { } date)
                {
                    nights.Add((date, night));
                }
            }
        }

        return nights.OrderBy(n => n.Item1).ToList();
    }

    /// <summary>The sessions in one night folder: recorder sessions first, then unindexed images per folder.</summary>
    public static RecordingNight ScanNight(DateOnly date, string nightFolder)
    {
        var sessions = new List<RecordingSession>();
        var logs = Path.Combine(nightFolder, LogsFolder);
        foreach (var sidecar in SafeFiles(logs, "recording_*.json").Order(StringComparer.OrdinalIgnoreCase))
        {
            if (ReadSidecar(sidecar) is { } info)
            {
                sessions.Add(FromSidecar(info, sidecar, date, nightFolder));
            }
        }

        // Images that no sidecar's folder and time range accounts for.
        foreach (var folder in SafeDirectories(nightFolder).Order(StringComparer.OrdinalIgnoreCase))
        {
            if (string.Equals(Path.GetFileName(folder), LogsFolder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var owners = sessions.Where(s => s.Folders.Any(f => SamePath(f, folder))).ToList();
            var loose = ListImages(folder)
                .Where(img => !owners.Any(s => Claims(s, img.TimeUtc)))
                .ToList();
            if (loose.Count > 0)
            {
                sessions.Add(Unindexed(folder, loose, date));
            }
        }

        return new RecordingNight(date, nightFolder, sessions.OrderBy(s => s.FirstFrameUtc ?? DateTimeOffset.MaxValue).ToList());
    }

    /// <summary>
    /// Opens a session from a path: a session sidecar (<c>recording_*.json</c>), its CSV, or a folder of images.
    /// Returns null when nothing usable is there.
    /// </summary>
    public static RecordingSession? OpenPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var full = Path.GetFullPath(path);
        if (File.Exists(full))
        {
            var sidecar = string.Equals(Path.GetExtension(full), ".csv", StringComparison.OrdinalIgnoreCase)
                ? Path.ChangeExtension(full, ".json")
                : full;
            if (ReadSidecar(sidecar) is { } info)
            {
                var nightFolder = Path.GetDirectoryName(Path.GetDirectoryName(sidecar)!)!;
                var night = TryParseNight(Path.GetFileName(nightFolder));
                return FromSidecar(info, sidecar, night, nightFolder);
            }

            return null;
        }

        if (!Directory.Exists(full))
        {
            return null;
        }

        var images = ListImages(full);
        if (images.Count == 0)
        {
            // A night folder: the newest session in it.
            if (TryParseNight(Path.GetFileName(full)) is { } date)
            {
                return ScanNight(date, full).Sessions.MaxBy(s => s.SortTimeUtc);
            }

            return null;
        }

        var parent = Path.GetDirectoryName(full);
        return Unindexed(full, images, parent is null ? null : TryParseNight(Path.GetFileName(parent)));
    }

    /// <summary>The newest session under <paramref name="root"/> (looking at the last two nights), for following live.</summary>
    public static RecordingSession? FindNewestSession(string root)
    {
        var nights = FindNightFolders(root);
        return nights
            .TakeLast(2)
            .SelectMany(n => ScanNight(n.Date, n.Folder).Sessions)
            .OrderBy(s => s.IsOpen) // prefer a session that is still recording
            .ThenBy(s => s.Info?.StartedUtc ?? s.FirstFrameUtc ?? DateTimeOffset.MinValue)
            .LastOrDefault();
    }

    /// <summary>
    /// Reads the session's frames: from its CSV when it has one (with the CSV's sizes, exposure and gain), otherwise
    /// from the image files' names. Frames listed in the CSV whose file is missing are left out.
    /// </summary>
    public static FrameIndex LoadFrames(RecordingSession session, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(session);
        var options = IndexOptions(session);
        var files = FileMap(session.Folders);
        ct.ThrowIfCancellationRequested();

        if (session.CsvPath is { } csv && SharedFile.TryReadAllText(csv) is { } text)
        {
            var records = SessionCsvParser.ParseAll(text, out _);
            var entries = new List<FrameEntry>(records.Count);
            foreach (var record in records)
            {
                if (files.TryGetValue(record.File, out var file))
                {
                    entries.Add(ToEntry(record, file.Path));
                }
            }

            return FrameIndex.Create(entries, options);
        }

        var images = files.Values
            .Where(f => f.TimeUtc is not null && (session.Kind == RecordingSessionKind.Unindexed || Claims(session, f.TimeUtc)))
            .Select(f => new FrameEntry { TimestampUtc = f.TimeUtc!.Value, Path = f.Path, Bytes = f.Bytes });
        return FrameIndex.Create(images, options);
    }

    /// <summary>The CSV record as a frame entry at <paramref name="path"/>.</summary>
    public static FrameEntry ToEntry(FrameRecord record, string path) => new()
    {
        TimestampUtc = record.TimestampUtc,
        Path = path,
        Sequence = record.Sequence,
        Bytes = record.Bytes,
        Exposure = record.Exposure,
        Gain = record.Gain,
        AutoExposure = record.AutoExposure,
        ExposureSeconds = record.ExposureSeconds,
    };

    /// <summary>Gap options for a session: the mode rate and decimation interval from its sidecar.</summary>
    public static FrameIndexOptions IndexOptions(RecordingSession session)
    {
        var minimum = TimeSpan.Zero;
        if (session.Info is { } info)
        {
            if (info.TargetFps > 0)
            {
                minimum = TimeSpan.FromSeconds(1 / info.TargetFps);
            }

            if ((info.CameraLatest ?? info.CameraAtStart)?.FramesPerSecond is > 0 and var fps && TimeSpan.FromSeconds(1 / fps) > minimum)
            {
                minimum = TimeSpan.FromSeconds(1 / fps);
            }
        }

        return new FrameIndexOptions { MinimumInterval = minimum };
    }

    /// <summary>Reads a session sidecar with shared access; null if it is missing, partly written or not a sidecar.</summary>
    public static RecordingSessionInfo? ReadSidecar(string path)
    {
        for (var attempt = 0; attempt < 3; attempt++)
        {
            var bytes = SharedFile.TryReadAllBytes(path);
            if (bytes is null)
            {
                return null;
            }

            try
            {
                var info = JsonSerializer.Deserialize<RecordingSessionInfo>(bytes, SidecarJson.Options);
                return info is { SessionId.Length: > 0 } ? info : null;
            }
            catch (JsonException)
            {
                // The recorder replaces the sidecar atomically, so this is rare; try again.
                Thread.Sleep(50);
            }
        }

        return null;
    }

    /// <summary>The image files in a folder (not <c>.tmp</c> files), with the times in their names.</summary>
    public static IReadOnlyList<(string Path, DateTimeOffset? TimeUtc, long Bytes)> ListImages(string folder)
    {
        var result = new List<(string, DateTimeOffset?, long)>();
        try
        {
            foreach (var info in new DirectoryInfo(folder).EnumerateFiles())
            {
                if (IsImageFile(info.Name))
                {
                    result.Add((info.FullName, TryParseFrameTime(info.Name), info.Length));
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }

        return result;
    }

    internal static bool Claims(RecordingSession session, DateTimeOffset? timeUtc)
    {
        // A session that has only just started may not have its first frame in the sidecar yet: use its start time.
        var start = session.FirstFrameUtc ?? (session.IsOpen ? session.Info!.StartedUtc - TimeSpan.FromSeconds(5) : null);
        if (timeUtc is not { } t || start is not { } first)
        {
            return false;
        }

        // File names keep whole milliseconds (truncated) while the sidecar keeps ticks, so allow a millisecond.
        // An open session may have frames newer than its sidecar's last-frame time.
        var slack = TimeSpan.FromMilliseconds(1);
        return t >= first - slack && (session.IsOpen || session.LastFrameUtc is not { } last || t <= last + slack);
    }

    private static RecordingSession FromSidecar(RecordingSessionInfo info, string sidecarPath, DateOnly? night, string nightFolder)
    {
        var logs = Path.GetDirectoryName(sidecarPath)!;
        var root = Path.GetDirectoryName(Path.GetDirectoryName(nightFolder)!);
        var folders = info.Folders.Select(f => ResolveFolder(f, root)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (folders.Count == 0)
        {
            folders.Add(Path.Combine(nightFolder, RecordingLayout.FolderName(ProductKind.Continuous)));
        }

        var camera = info.CameraLatest ?? info.CameraAtStart;
        return new RecordingSession
        {
            Id = info.SessionId,
            Kind = RecordingSessionKind.Recorded,
            Night = night,
            Folders = folders,
            SidecarPath = sidecarPath,
            CsvPath = Path.Combine(logs, info.CsvFile ?? Path.GetFileNameWithoutExtension(sidecarPath) + ".csv"),
            LogPath = Path.Combine(logs, info.LogFile ?? Path.GetFileNameWithoutExtension(sidecarPath) + ".log"),
            Info = info,
            FrameCount = info.FramesWritten,
            Bytes = info.BytesWritten,
            FirstFrameUtc = info.FirstFrameUtc,
            LastFrameUtc = info.LastFrameUtc,
            Coverage = info.Coverage,
            Gaps = info.Gaps,
            Exposure = camera?.Exposure,
            Gain = camera?.Gain,
        };
    }

    private static RecordingSession Unindexed(string folder, IReadOnlyList<(string Path, DateTimeOffset? TimeUtc, long Bytes)> images, DateOnly? night)
    {
        var times = images.Where(i => i.TimeUtc is not null).Select(i => i.TimeUtc!.Value).ToList();
        return new RecordingSession
        {
            Id = Path.GetFileName(folder.TrimEnd(Path.DirectorySeparatorChar)) + " (no sidecar)",
            Kind = RecordingSessionKind.Unindexed,
            Night = night,
            Folders = [folder],
            FrameCount = images.Count,
            Bytes = images.Sum(i => i.Bytes),
            FirstFrameUtc = times.Count > 0 ? times.Min() : null,
            LastFrameUtc = times.Count > 0 ? times.Max() : null,
        };
    }

    /// <summary>
    /// The sidecar stores absolute folders as they were when recorded; if the root has since moved, find the same
    /// <c>YYYY\YYYY-MM-DD\kind</c> under the current root.
    /// </summary>
    private static string ResolveFolder(string recorded, string? currentRoot)
    {
        if (Directory.Exists(recorded) || currentRoot is null)
        {
            return recorded;
        }

        var parts = recorded.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        return parts.Length >= 3 ? Path.Combine(currentRoot, parts[^3], parts[^2], parts[^1]) : recorded;
    }

    private static Dictionary<string, (string Path, DateTimeOffset? TimeUtc, long Bytes)> FileMap(IEnumerable<string> folders)
    {
        var map = new Dictionary<string, (string, DateTimeOffset?, long)>(StringComparer.OrdinalIgnoreCase);
        foreach (var folder in folders)
        {
            foreach (var image in ListImages(folder))
            {
                map.TryAdd(Path.GetFileName(image.Path), image);
            }
        }

        return map;
    }

    private static bool IsYear(string name) => name.Length == 4 && name.All(char.IsAsciiDigit);

    private static DateOnly? TryParseNight(string name) =>
        DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    private static bool SamePath(string a, string b) =>
        string.Equals(
            Path.GetFullPath(a).TrimEnd(Path.DirectorySeparatorChar),
            Path.GetFullPath(b).TrimEnd(Path.DirectorySeparatorChar),
            StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<string> SafeDirectories(string folder)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    private static IEnumerable<string> SafeFiles(string folder, string pattern)
    {
        try
        {
            return Directory.Exists(folder) ? Directory.GetFiles(folder, pattern) : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
