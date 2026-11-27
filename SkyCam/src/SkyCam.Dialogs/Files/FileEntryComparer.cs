using System.Collections;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace SkyCam.Dialogs.Files;

/// <summary>The file browser's columns.</summary>
public enum FileColumn
{
    Name,
    Modified,
    Type,
    Size,
}

/// <summary>
/// Sorts browser rows like Explorer: drives and folders always before files, names in "natural" order
/// (img2 before img10), ties broken by name.
/// </summary>
public sealed class FileEntryComparer(FileColumn column, ListSortDirection direction) : IComparer<FileEntry>, IComparer
{
    public FileColumn Column { get; } = column;

    public ListSortDirection Direction { get; } = direction;

    public int Compare(FileEntry? x, FileEntry? y)
    {
        if (ReferenceEquals(x, y))
        {
            return 0;
        }

        if (x is null || y is null)
        {
            return x is null ? -1 : 1;
        }

        var group = Group(x).CompareTo(Group(y));
        if (group != 0)
        {
            return group;
        }

        var result = Column switch
        {
            FileColumn.Modified => Nullable.Compare(x.Modified, y.Modified),
            FileColumn.Type => string.Compare(x.TypeText, y.TypeText, StringComparison.CurrentCultureIgnoreCase),
            FileColumn.Size => Nullable.Compare(x.Size, y.Size),
            _ => 0,
        };
        if (result == 0)
        {
            result = NaturalCompare(x.Name, y.Name);
        }

        return Direction == ListSortDirection.Descending ? -result : result;
    }

    int IComparer.Compare(object? x, object? y) => Compare(x as FileEntry, y as FileEntry);

    /// <summary>Compares names as Explorer does, treating runs of digits as numbers.</summary>
    public static int NaturalCompare(string a, string b)
    {
        try
        {
            return Math.Sign(StrCmpLogicalW(a, b));
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
        {
            return string.Compare(a, b, StringComparison.CurrentCultureIgnoreCase);
        }
    }

    private static int Group(FileEntry e) => e.Kind == FileEntryKind.File ? 1 : 0;

    [DllImport("shlwapi.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int StrCmpLogicalW(string x, string y);
}
