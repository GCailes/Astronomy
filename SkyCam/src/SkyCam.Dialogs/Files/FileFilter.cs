using System.IO;
using System.IO.Enumeration;

namespace SkyCam.Dialogs.Files;

/// <summary>One entry of a file-type filter, such as "Video files" with *.mp4 and *.avi.</summary>
public sealed record FileFilter(string Name, IReadOnlyList<string> Patterns)
{
    /// <summary>Matches every file.</summary>
    public static FileFilter All { get; } = new("All files", ["*.*"]);

    /// <summary>True for "*.*" or "*", which match everything.</summary>
    public bool MatchesEverything => Patterns.Any(p => p is "*" or "*.*");

    /// <summary>
    /// The one extension this filter stands for (".json" for "*.json"), used to complete a typed file name;
    /// null when the filter has several extensions or a wildcard one.
    /// </summary>
    public string? SingleExtension
    {
        get
        {
            if (Patterns.Count != 1)
            {
                return null;
            }

            var ext = Path.GetExtension(Patterns[0]);
            return Patterns[0].StartsWith("*.", StringComparison.Ordinal) && ext.Length > 1 && ext.IndexOfAny(['*', '?']) < 0 ? ext : null;
        }
    }

    public bool Matches(string fileName) =>
        MatchesEverything || Patterns.Any(p => FileSystemName.MatchesSimpleExpression(p, fileName, ignoreCase: true));

    /// <summary>The text shown in the drop-down: "Video files (*.mp4;*.avi)" unless the name already lists them.</summary>
    public override string ToString()
    {
        var patterns = string.Join(";", Patterns);
        return Name.Contains(patterns, StringComparison.OrdinalIgnoreCase) || Name.Contains('*') ? Name : $"{Name} ({patterns})";
    }

    /// <summary>
    /// Parses a Win32-style filter string, "Name|*.a;*.b|Name 2|*.c". Empty or null gives no filters (everything is
    /// shown). Throws <see cref="ArgumentException"/> for an odd number of parts, as the Windows dialogs do.
    /// </summary>
    public static IReadOnlyList<FileFilter> Parse(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter))
        {
            return [];
        }

        var parts = filter.Split('|');
        if (parts.Length % 2 != 0)
        {
            throw new ArgumentException($"Filter '{filter}' must be pairs of name|patterns.", nameof(filter));
        }

        var result = new List<FileFilter>();
        for (var i = 0; i < parts.Length; i += 2)
        {
            var patterns = parts[i + 1].Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            result.Add(new FileFilter(parts[i].Trim(), patterns.Length == 0 ? ["*.*"] : patterns));
        }

        return result;
    }
}
