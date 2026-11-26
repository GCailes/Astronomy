namespace SkyCam.Core.Recording;

/// <summary>Reports free space, so the recorder's disk guard can be tested without filling a disk.</summary>
public interface IDiskSpaceProvider
{
    /// <summary>Bytes available to this user on the volume holding <paramref name="path"/>, or null if unknown.</summary>
    long? GetAvailableFreeBytes(string path);
}

/// <summary>Free space from <see cref="DriveInfo"/> for the volume at the path's root.</summary>
public sealed class DriveDiskSpaceProvider : IDiskSpaceProvider
{
    public static DriveDiskSpaceProvider Instance { get; } = new();

    public long? GetAvailableFreeBytes(string path)
    {
        try
        {
            var root = Path.GetPathRoot(Path.GetFullPath(path));
            return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }
}
