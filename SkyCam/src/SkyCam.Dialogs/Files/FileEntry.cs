using System.Globalization;
using System.IO;

namespace SkyCam.Dialogs.Files;

/// <summary>What a row in the file browser stands for; also picks its icon.</summary>
public enum FileEntryKind
{
    Drive,
    Folder,
    File,
}

/// <summary>A row in the file browser: a drive, folder or file.</summary>
public sealed record FileEntry(FileEntryKind Kind, string Name, string FullPath, DateTime? Modified, long? Size, string TypeText)
{
    public bool IsContainer => Kind is FileEntryKind.Drive or FileEntryKind.Folder;

    /// <summary>Like Explorer: whole kilobytes, rounded up ("1 KB" for 1 byte), in MB or GB once large.</summary>
    public string SizeText => Size is { } size ? FormatSize(size) : string.Empty;

    public string ModifiedText => Modified is { } m ? m.ToString("g", CultureInfo.CurrentCulture) : string.Empty;

    public static string FormatSize(long bytes)
    {
        const double Kb = 1024, Mb = Kb * 1024, Gb = Mb * 1024, Tb = Gb * 1024;
        return bytes switch
        {
            < 0 => string.Empty,
            0 => "0 KB",
            < (long)Mb => string.Format(CultureInfo.CurrentCulture, "{0:N0} KB", Math.Ceiling(bytes / Kb)),
            < (long)Gb => string.Format(CultureInfo.CurrentCulture, "{0:0.#} MB", bytes / Mb),
            < (long)Tb => string.Format(CultureInfo.CurrentCulture, "{0:0.##} GB", bytes / Gb),
            _ => string.Format(CultureInfo.CurrentCulture, "{0:0.##} TB", bytes / Tb),
        };
    }

    internal static FileEntry ForFolder(DirectoryInfo dir) =>
        new(FileEntryKind.Folder, dir.Name, dir.FullName, SafeTime(dir), null, "File folder");

    internal static FileEntry ForFile(FileInfo file) =>
        new(FileEntryKind.File, file.Name, file.FullName, SafeTime(file), SafeLength(file), TypeOf(file.Name));

    /// <summary>A drive row; never touches the drive beyond what <paramref name="label"/> already holds.</summary>
    internal static FileEntry ForDrive(string root, string? label, string type)
    {
        var letter = root.TrimEnd('\\');
        var name = string.IsNullOrWhiteSpace(label) ? $"{type} ({letter})" : $"{label} ({letter})";
        return new(FileEntryKind.Drive, name, root, null, null, type);
    }

    /// <summary>"JPG File", like Explorer when no program description is known.</summary>
    internal static string TypeOf(string fileName)
    {
        var ext = Path.GetExtension(fileName);
        return ext.Length > 1 ? $"{ext[1..].ToUpperInvariant()} File" : "File";
    }

    private static DateTime? SafeTime(FileSystemInfo info)
    {
        try
        {
            return info.LastWriteTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static long? SafeLength(FileInfo file)
    {
        try
        {
            return file.Length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
