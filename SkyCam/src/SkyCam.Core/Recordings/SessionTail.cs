using SkyCam.Core.Recording;

namespace SkyCam.Core.Recordings;

/// <summary>What one <see cref="SessionTail.Poll"/> found.</summary>
/// <param name="NewFrames">Frames that appeared since the last poll, in time order.</param>
/// <param name="Sidecar">The sidecar as now on disk, if it was read this poll.</param>
public sealed record TailUpdate(IReadOnlyList<FrameEntry> NewFrames, RecordingSessionInfo? Sidecar);

/// <summary>
/// Follows a session while the recorder writes it, without ever locking its files.
/// </summary>
/// <remarks>
/// <para>
/// With a CSV (recorder sessions) new frames come from the lines appended since the last poll; the recorder writes
/// the line only after the JPEG has been renamed into place, so the file is complete. Without one (a plain folder),
/// new image files are found by listing the folder, and a file is only reported once it reads as a complete JPEG
/// (the end-of-image marker is present): a partly written file is held back and tried again on the next poll.
/// </para>
/// <para>Every read is read-only with <see cref="SharedFile.Share"/>, and nothing is held open between polls.</para>
/// </remarks>
public sealed class SessionTail
{
    private readonly RecordingSession _session;
    private readonly SessionCsvTail? _csv;
    private readonly HashSet<string> _seen = new(StringComparer.OrdinalIgnoreCase);
    private readonly TimeSpan _sidecarInterval;
    private DateTimeOffset _lastSidecarRead = DateTimeOffset.MinValue;

    public SessionTail(RecordingSession session, IEnumerable<FrameEntry>? alreadyKnown = null, TimeSpan? sidecarInterval = null)
    {
        ArgumentNullException.ThrowIfNull(session);
        _session = session;
        _sidecarInterval = sidecarInterval ?? TimeSpan.FromSeconds(5);
        if (session.CsvPath is { } csv && (File.Exists(csv) || session.Kind == RecordingSessionKind.Recorded))
        {
            _csv = new SessionCsvTail(csv);
        }

        foreach (var frame in alreadyKnown ?? [])
        {
            _seen.Add(frame.FileName);
        }
    }

    public RecordingSession Session => _session;

    /// <summary>Frames held back because they were still being written at the last poll.</summary>
    public int PendingIncomplete { get; private set; }

    /// <summary>Finds frames added since the last poll. Safe to call while the recorder is writing.</summary>
    public TailUpdate Poll(DateTimeOffset? nowUtc = null)
    {
        var fresh = new List<FrameEntry>();
        if (_csv is not null && File.Exists(_csv.Path))
        {
            foreach (var record in _csv.ReadNew())
            {
                if (_seen.Add(record.File))
                {
                    fresh.Add(RecordingIndex.ToEntry(record, Locate(record.File)));
                }
            }
        }
        else
        {
            PendingIncomplete = 0;
            foreach (var folder in _session.Folders)
            {
                foreach (var image in RecordingIndex.ListImages(folder).OrderBy(i => i.TimeUtc ?? DateTimeOffset.MaxValue))
                {
                    var name = Path.GetFileName(image.Path);
                    if (_seen.Contains(name)
                        || image.TimeUtc is null
                        || (_session.Kind == RecordingSessionKind.Recorded && !RecordingIndex.Claims(_session, image.TimeUtc)))
                    {
                        continue;
                    }

                    if (!IsReadable(image.Path))
                    {
                        PendingIncomplete++;
                        continue;
                    }

                    _seen.Add(name);
                    fresh.Add(new FrameEntry { TimestampUtc = image.TimeUtc.Value, Path = image.Path, Bytes = new FileInfo(image.Path).Length });
                }
            }
        }

        RecordingSessionInfo? sidecar = null;
        var now = nowUtc ?? DateTimeOffset.UtcNow;
        if (_session.SidecarPath is { } path && now - _lastSidecarRead >= _sidecarInterval)
        {
            _lastSidecarRead = now;
            sidecar = RecordingIndex.ReadSidecar(path);
        }

        fresh.Sort((a, b) => a.TimestampUtc.CompareTo(b.TimestampUtc));
        return new TailUpdate(fresh, sidecar);
    }

    private string Locate(string fileName)
    {
        foreach (var folder in _session.Folders.Reverse())
        {
            var candidate = Path.Combine(folder, fileName);
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        return Path.Combine(_session.Folders[^1], fileName);
    }

    private static bool IsReadable(string path)
    {
        if (!string.Equals(Path.GetExtension(path), ".jpg", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(Path.GetExtension(path), ".jpeg", StringComparison.OrdinalIgnoreCase))
        {
            // Other formats have no cheap end marker; accept them once they have stopped growing.
            try
            {
                var a = new FileInfo(path).Length;
                Thread.Sleep(20);
                return a > 0 && a == new FileInfo(path).Length;
            }
            catch (IOException)
            {
                return false;
            }
        }

        var bytes = SharedFile.TryReadAllBytes(path, attempts: 1);
        return bytes is not null && SharedFile.IsCompleteJpeg(bytes);
    }
}
