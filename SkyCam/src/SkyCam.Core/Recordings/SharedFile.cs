namespace SkyCam.Core.Recordings;

/// <summary>
/// Reads files that another process (the recorder) may be writing, renaming or deleting, without ever locking them:
/// every open is read-only with <see cref="FileShare.ReadWrite"/> | <see cref="FileShare.Delete"/>, and nothing is
/// held open between calls.
/// </summary>
public static class SharedFile
{
    /// <summary>The sharing every reader in the viewer uses: never blocks a writer, a rename or a delete.</summary>
    public const FileShare Share = FileShare.ReadWrite | FileShare.Delete;

    public static FileStream OpenRead(string path, FileOptions options = FileOptions.SequentialScan) =>
        new(path, FileMode.Open, FileAccess.Read, Share, 64 * 1024, options);

    /// <summary>
    /// Reads the whole file, retrying sharing violations and transient errors. Returns null if the file doesn't exist
    /// (or vanished) or still can't be read after <paramref name="attempts"/> tries.
    /// </summary>
    public static byte[]? TryReadAllBytes(string path, int attempts = 3, TimeSpan? retryDelay = null)
    {
        var delay = retryDelay ?? TimeSpan.FromMilliseconds(50);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                using var stream = OpenRead(path);
                var length = stream.Length;
                if (length > int.MaxValue)
                {
                    return null;
                }

                var buffer = new byte[length];
                var read = 0;
                while (read < buffer.Length)
                {
                    var n = stream.Read(buffer, read, buffer.Length - read);
                    if (n == 0)
                    {
                        // Truncated while we read it: return what is there; the caller checks completeness.
                        Array.Resize(ref buffer, read);
                        break;
                    }

                    read += n;
                }

                return buffer;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                if (attempt >= attempts)
                {
                    return null;
                }

                Thread.Sleep(delay);
            }
        }
    }

    /// <summary>
    /// Reads a JPEG, retrying while it is missing its end-of-image marker (still being written). Returns null when it
    /// can't be read or is still incomplete after <paramref name="attempts"/> tries.
    /// </summary>
    public static byte[]? TryReadCompleteJpeg(string path, int attempts = 3, TimeSpan? retryDelay = null)
    {
        var delay = retryDelay ?? TimeSpan.FromMilliseconds(100);
        for (var attempt = 1; ; attempt++)
        {
            var bytes = TryReadAllBytes(path, attempts: 2);
            if (bytes is not null && IsCompleteJpeg(bytes))
            {
                return bytes;
            }

            if (attempt >= attempts || (bytes is null && !File.Exists(path)))
            {
                return null;
            }

            Thread.Sleep(delay);
        }
    }

    /// <summary>
    /// True when the bytes start with the JPEG start-of-image marker and end (ignoring zero padding, which some
    /// cameras add) with the end-of-image marker. A partly written file fails the second test.
    /// </summary>
    public static bool IsCompleteJpeg(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length < 4 || bytes[0] != 0xFF || bytes[1] != 0xD8)
        {
            return false;
        }

        var end = bytes.Length;
        while (end > 2 && bytes[end - 1] == 0)
        {
            end--;
        }

        return end >= 4 && bytes[end - 2] == 0xFF && bytes[end - 1] == 0xD9;
    }

    /// <summary>Reads a text file's lines with shared access; null if it doesn't exist or can't be read.</summary>
    public static string? TryReadAllText(string path, int attempts = 3)
    {
        var bytes = TryReadAllBytes(path, attempts);
        return bytes is null ? null : System.Text.Encoding.UTF8.GetString(bytes);
    }
}
