namespace SkyCam.Tools.CameraProbe.Analysis;

/// <summary>Recognises an undecoded MJPEG frame in a raw buffer and finds its real length.</summary>
public static class JpegBytes
{
    public static bool StartsWithSoi(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0xFF && data[1] == 0xD8 && data[2] == 0xFF;

    /// <summary>
    /// The length of the JPEG at the start of <paramref name="data"/> (up to and including the last EOI marker), or
    /// -1 if the buffer doesn't start with a JPEG. Drivers often hand over a fixed-size buffer padded with zeros.
    /// </summary>
    public static int Length(ReadOnlySpan<byte> data)
    {
        if (!StartsWithSoi(data))
        {
            return -1;
        }

        for (var i = data.Length - 2; i >= 2; i--)
        {
            if (data[i] == 0xFF && data[i + 1] == 0xD9)
            {
                return i + 2;
            }
        }

        return data.Length;
    }
}
