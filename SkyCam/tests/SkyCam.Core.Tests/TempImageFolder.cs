using OpenCvSharp;

namespace SkyCam.Core.Tests;

/// <summary>A temporary folder of small generated PNGs, deleted on dispose.</summary>
internal sealed class TempImageFolder : IDisposable
{
    public TempImageFolder()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "SkyCamTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    /// <summary>Writes a 16x8 grey image whose pixels all equal <paramref name="value"/>.</summary>
    public string Add(string fileName, byte value)
    {
        var file = System.IO.Path.Combine(Path, fileName);
        using var mat = new Mat(8, 16, MatType.CV_8UC1, new Scalar(value));
        if (!Cv2.ImWrite(file, mat))
        {
            throw new IOException($"Could not write {file}");
        }

        return file;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
    }
}
