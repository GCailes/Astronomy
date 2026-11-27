using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace SkyCam.Dialogs.Files;

/// <summary>What the file browser is for.</summary>
public enum FileBrowserMode
{
    Open,
    Save,
    Folder,
}

/// <summary>What pressing OK (or Enter, or a double-click) led to.</summary>
internal enum AcceptKind
{
    /// <summary>Nothing to do (for example OK with nothing chosen).</summary>
    None,

    /// <summary>The dialog is done: <see cref="AcceptOutcome.Paths"/> holds the result.</summary>
    Accept,

    /// <summary>The browser moved to another folder or filter instead of closing.</summary>
    Navigated,

    /// <summary>The input was wrong: show <see cref="AcceptOutcome.Message"/>.</summary>
    Error,

    /// <summary>Save mode: the file exists, so ask before replacing <see cref="AcceptOutcome.Paths"/>[0].</summary>
    ConfirmOverwrite,
}

internal sealed record AcceptOutcome(AcceptKind Kind, IReadOnlyList<string> Paths, string? Message = null)
{
    public static AcceptOutcome None { get; } = new(AcceptKind.None, []);

    public static AcceptOutcome Navigated { get; } = new(AcceptKind.Navigated, []);

    public static AcceptOutcome Error(string message) => new(AcceptKind.Error, [], message);

    public static AcceptOutcome Done(params string[] paths) => new(AcceptKind.Accept, paths);
}

/// <summary>An entry in the browser's left-hand list of places.</summary>
/// <param name="Path">The folder, or null for "This PC" (the list of drives).</param>
/// <param name="Icon">Which glyph to draw: Home, Desktop, Folder, Computer or Drive.</param>
public sealed record Place(string Name, string? Path, string Icon);

/// <summary>
/// Everything the themed file and folder dialogs do apart from drawing: the current folder and its listing, history,
/// filters, search, and what OK means for the typed name. Kept free of WPF windows so it can be tested.
/// </summary>
internal sealed partial class FileBrowserModel : INotifyPropertyChanged
{
    public const string ThisPcName = "This PC";

    private readonly Stack<string?> _back = new();
    private readonly Stack<string?> _forward = new();
    private IReadOnlyList<FileEntry> _all = [];
    private IReadOnlyList<FileEntry> _entries = [];
    private CancellationTokenSource? _loading;
    private string? _currentFolder;
    private FileFilter? _selectedFilter;
    private string? _customPattern;
    private string _searchText = string.Empty;
    private string _fileNameText = string.Empty;
    private string? _message;
    private bool _isLoading;
    private FileEntryComparer _sort = new(FileColumn.Name, System.ComponentModel.ListSortDirection.Ascending);

    public FileBrowserModel(FileBrowserMode mode, IReadOnlyList<FileFilter>? filters = null)
    {
        Mode = mode;
        Filters = mode == FileBrowserMode.Folder ? [] : filters ?? [];
        _selectedFilter = Filters.Count > 0 ? Filters[0] : null;
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public FileBrowserMode Mode { get; }

    public IReadOnlyList<FileFilter> Filters { get; }

    public bool Multiselect { get; init; }

    /// <summary>Open mode: refuse a typed name that is not an existing file.</summary>
    public bool CheckFileExists { get; init; } = true;

    /// <summary>Save mode: add the filter's extension (or <see cref="DefaultExt"/>) to a name typed without one.</summary>
    public bool AddExtension { get; init; } = true;

    /// <summary>Save mode: ask before replacing an existing file.</summary>
    public bool OverwritePrompt { get; init; } = true;

    /// <summary>Save mode: the extension added when the filter has no single one ("txt" or ".txt").</summary>
    public string? DefaultExt { get; init; }

    public bool ShowHidden { get; init; }

    /// <summary>The folder shown, or null for "This PC" (the drives).</summary>
    public string? CurrentFolder
    {
        get => _currentFolder;
        private set
        {
            if (Set(ref _currentFolder, value))
            {
                OnPropertyChanged(nameof(AddressText));
                OnPropertyChanged(nameof(CanGoUp));
            }
        }
    }

    /// <summary>What the address bar shows.</summary>
    public string AddressText => CurrentFolder ?? ThisPcName;

    /// <summary>The rows to show: the folder's contents after the type filter and the search box.</summary>
    public IReadOnlyList<FileEntry> Entries
    {
        get => _entries;
        private set => Set(ref _entries, value);
    }

    public FileFilter? SelectedFilter
    {
        get => _selectedFilter;
        set
        {
            if (Set(ref _selectedFilter, value))
            {
                _customPattern = null;
                _ = Refresh();
            }
        }
    }

    /// <summary>The search box: shows only rows whose name contains this text.</summary>
    public string SearchText
    {
        get => _searchText;
        set
        {
            if (Set(ref _searchText, value ?? string.Empty))
            {
                ApplySearch();
            }
        }
    }

    /// <summary>The "File name" (or "Folder") box.</summary>
    public string FileNameText
    {
        get => _fileNameText;
        set => Set(ref _fileNameText, value ?? string.Empty);
    }

    /// <summary>A problem to show in the status line (a folder that cannot be read, a bad name), or null.</summary>
    public string? Message
    {
        get => _message;
        set => Set(ref _message, value);
    }

    public bool IsLoading
    {
        get => _isLoading;
        private set => Set(ref _isLoading, value);
    }

    /// <summary>The order of <see cref="Entries"/>: folders first, then by this column (natural name order by default).</summary>
    public FileEntryComparer Sort
    {
        get => _sort;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (Set(ref _sort, value))
            {
                ApplySearch();
            }
        }
    }

    public bool CanGoBack => _back.Count > 0;

    public bool CanGoForward => _forward.Count > 0;

    public bool CanGoUp => CurrentFolder is not null;

    /// <summary>The listing in progress (or finished), so tests and callers can wait for it.</summary>
    public Task Loading { get; private set; } = Task.CompletedTask;

    /// <summary>Shows <paramref name="folder"/> (null for This PC). False, with a message, if it does not exist.</summary>
    public bool Navigate(string? folder) => Navigate(folder, addToHistory: true);

    public void GoBack() => Step(_back, _forward);

    public void GoForward() => Step(_forward, _back);

    public void GoUp()
    {
        if (CurrentFolder is { } folder)
        {
            Navigate(Directory.GetParent(folder)?.FullName);
        }
    }

    /// <summary>Lists the current folder again, in the background; replaces <see cref="Loading"/>.</summary>
    public Task Refresh()
    {
        _loading?.Cancel();
        var cts = new CancellationTokenSource();
        _loading = cts;
        Loading = Load(CurrentFolder, cts);
        return Loading;
    }

    /// <summary>Fills the name box from what the user selected in the list, as the Windows dialogs do.</summary>
    public void OnSelectionChanged(IReadOnlyList<FileEntry> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        var files = selected.Where(e => e.Kind == FileEntryKind.File).ToList();
        switch (Mode)
        {
            case FileBrowserMode.Folder:
                FileNameText = selected.Count == 1 && selected[0].IsContainer ? selected[0].Name : string.Empty;
                break;
            case FileBrowserMode.Open when files.Count > 1 && Multiselect:
                FileNameText = string.Join(" ", files.Select(f => $"\"{f.Name}\""));
                break;
            case FileBrowserMode.Open or FileBrowserMode.Save when files.Count >= 1:
                FileNameText = files[0].Name;
                break;
        }
    }

    /// <summary>
    /// What OK means now, given the name box and the selected rows: close with a result, move to another folder
    /// (a typed or selected folder, or a typed wildcard as a filter), or an error to show.
    /// </summary>
    public AcceptOutcome Accept(IReadOnlyList<FileEntry> selected)
    {
        ArgumentNullException.ThrowIfNull(selected);
        Message = null;
        var typed = FileNameText.Trim();
        if (typed.Length == 0)
        {
            return AcceptSelection(selected);
        }

        if (Mode == FileBrowserMode.Open && Multiselect && QuotedNameRegex().Matches(typed) is { Count: > 1 } quoted)
        {
            return AcceptSeveral(quoted.Select(m => m.Groups[1].Value).ToList());
        }

        typed = typed.Trim('"');
        if (!IsValidInput(typed, allowWildcards: Mode != FileBrowserMode.Folder))
        {
            return Fail($"\"{typed}\" is not a valid name. A name can't contain any of these characters: \\ / : * ? \" < > |");
        }

        if (Resolve(typed) is not { } path)
        {
            return Fail($"Type a full path, such as C:\\{typed}, or open a folder first.");
        }

        if (Mode != FileBrowserMode.Folder && Path.GetFileName(path).IndexOfAny(['*', '?']) >= 0)
        {
            return ApplyPattern(path);
        }

        if (Directory.Exists(path))
        {
            if (Mode == FileBrowserMode.Folder)
            {
                return AcceptOutcome.Done(Path.TrimEndingDirectorySeparator(path) is { Length: > 2 } trimmed ? trimmed : path);
            }

            FileNameText = string.Empty;
            return Navigate(path) ? AcceptOutcome.Navigated : AcceptOutcome.Error(Message ?? string.Empty);
        }

        return Mode switch
        {
            FileBrowserMode.Folder => Fail($"The folder \"{typed}\" doesn't exist."),
            FileBrowserMode.Open => AcceptOpen(typed, path),
            _ => AcceptSave(path),
        };
    }

    /// <summary>The folders, and for Open and Save the matching files, in <paramref name="folder"/>.</summary>
    public static List<FileEntry> ListFolder(string folder, FileBrowserMode mode, Func<string, bool> fileMatches, bool showHidden, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(fileMatches);
        var options = new EnumerationOptions
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = showHidden ? 0 : FileAttributes.Hidden | FileAttributes.System,
        };
        var dir = new DirectoryInfo(folder);
        var result = new List<FileEntry>();
        foreach (var sub in dir.EnumerateDirectories("*", options))
        {
            cancel.ThrowIfCancellationRequested();
            result.Add(FileEntry.ForFolder(sub));
        }

        if (mode != FileBrowserMode.Folder)
        {
            foreach (var file in dir.EnumerateFiles("*", options))
            {
                cancel.ThrowIfCancellationRequested();
                if (fileMatches(file.Name))
                {
                    result.Add(FileEntry.ForFile(file));
                }
            }
        }

        return result;
    }

    /// <summary>The drives, for This PC. Network and optical drives are not queried (they can stall).</summary>
    public static List<FileEntry> ListDrives()
    {
        var result = new List<FileEntry>();
        foreach (var drive in DriveInfo.GetDrives())
        {
            var type = drive.DriveType switch
            {
                DriveType.Fixed => "Local Disk",
                DriveType.Removable => "USB Drive",
                DriveType.Network => "Network Drive",
                DriveType.CDRom => "DVD Drive",
                DriveType.Ram => "RAM Disk",
                _ => "Drive",
            };
            string? label = null;
            if (drive.DriveType is DriveType.Fixed or DriveType.Removable)
            {
                try
                {
                    label = drive.IsReady ? drive.VolumeLabel : null;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    Trace.TraceWarning($"Could not read the label of {drive.Name}: {ex.Message}");
                }
            }

            result.Add(FileEntry.ForDrive(drive.Name, label, type));
        }

        return result;
    }

    /// <summary>The standard places (home, desktop, documents and so on) that exist, then This PC and the drives.</summary>
    public static List<Place> StandardPlaces(IEnumerable<string>? custom = null)
    {
        var places = new List<Place>();
        void Add(string name, string? path, string icon)
        {
            if (!string.IsNullOrEmpty(path) && Directory.Exists(path) && !places.Any(p => string.Equals(p.Path, path, StringComparison.OrdinalIgnoreCase)))
            {
                places.Add(new Place(name, path, icon));
            }
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        Add(Path.GetFileName(home), home, "Home");
        Add("Desktop", Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), "Desktop");
        Add("Downloads", string.IsNullOrEmpty(home) ? null : Path.Combine(home, "Downloads"), "Folder");
        Add("Documents", Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Folder");
        Add("Pictures", Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Folder");
        Add("Videos", Environment.GetFolderPath(Environment.SpecialFolder.MyVideos), "Folder");
        foreach (var path in custom ?? [])
        {
            Add(Path.GetFileName(Path.TrimEndingDirectorySeparator(path)) is { Length: > 0 } name ? name : path, path, "Folder");
        }

        places.Add(new Place(ThisPcName, null, "Computer"));
        places.AddRange(ListDrives().Select(d => new Place(d.Name, d.FullPath, "Drive")));
        return places;
    }

    private bool Navigate(string? folder, bool addToHistory)
    {
        if (folder is not null)
        {
            if (!Directory.Exists(folder))
            {
                Message = $"Can't find \"{folder}\".";
                return false;
            }

            folder = Path.GetFullPath(folder);
            if (Path.GetPathRoot(folder) != folder)
            {
                folder = Path.TrimEndingDirectorySeparator(folder);
            }
        }

        if (addToHistory && !string.Equals(folder, CurrentFolder, StringComparison.OrdinalIgnoreCase))
        {
            _back.Push(CurrentFolder);
            _forward.Clear();
            OnHistoryChanged();
        }

        Message = null;
        CurrentFolder = folder;
        SearchText = string.Empty;
        _ = Refresh();
        return true;
    }

    private void Step(Stack<string?> from, Stack<string?> to)
    {
        while (from.Count > 0)
        {
            var target = from.Pop();
            if (target is null || Directory.Exists(target))
            {
                to.Push(CurrentFolder);
                Navigate(target, addToHistory: false);
                break;
            }
        }

        OnHistoryChanged();
    }

    private async Task Load(string? folder, CancellationTokenSource cts)
    {
        IsLoading = true;
        var matches = FileMatcher();
        try
        {
            var list = await Task.Run(
                () => folder is null ? ListDrives() : ListFolder(folder, Mode, matches, ShowHidden, cts.Token),
                cts.Token);
            if (!cts.IsCancellationRequested)
            {
                _all = list;
                ApplySearch();
            }
        }
        catch (OperationCanceledException)
        {
            // A newer listing replaced this one.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            if (!cts.IsCancellationRequested)
            {
                _all = [];
                ApplySearch();
                Message = $"Can't open \"{folder}\": {ex.Message}";
            }
        }
        finally
        {
            if (_loading == cts)
            {
                IsLoading = false;
            }
        }
    }

    private Func<string, bool> FileMatcher()
    {
        if (_customPattern is { } pattern)
        {
            var custom = new FileFilter(pattern, [pattern]);
            return custom.Matches;
        }

        return SelectedFilter is { } filter ? filter.Matches : _ => true;
    }

    private void ApplySearch()
    {
        var search = SearchText.Trim();
        var shown = search.Length == 0 ? _all.ToList() : _all.Where(e => e.Name.Contains(search, StringComparison.CurrentCultureIgnoreCase)).ToList();
        shown.Sort(Sort);
        Entries = shown;
    }

    private AcceptOutcome AcceptSelection(IReadOnlyList<FileEntry> selected)
    {
        if (selected.Count == 1 && selected[0].IsContainer)
        {
            if (Mode == FileBrowserMode.Folder)
            {
                return AcceptOutcome.Done(selected[0].FullPath);
            }

            return Navigate(selected[0].FullPath) ? AcceptOutcome.Navigated : AcceptOutcome.Error(Message ?? string.Empty);
        }

        if (Mode == FileBrowserMode.Folder)
        {
            return CurrentFolder is { } current ? AcceptOutcome.Done(current) : Fail("Choose a folder.");
        }

        var files = selected.Where(e => e.Kind == FileEntryKind.File).Select(e => e.FullPath).ToArray();
        if (Mode == FileBrowserMode.Open && files.Length > 0)
        {
            return AcceptOutcome.Done(Multiselect ? files : files[..1]);
        }

        return AcceptOutcome.None;
    }

    private AcceptOutcome AcceptSeveral(List<string> names)
    {
        var paths = new List<string>();
        foreach (var name in names)
        {
            if (!IsValidInput(name, allowWildcards: false) || Resolve(name) is not { } path)
            {
                return Fail($"\"{name}\" is not a valid file name.");
            }

            if (CheckFileExists && !File.Exists(path))
            {
                return Fail($"Can't find \"{name}\". Check the file name and try again.");
            }

            paths.Add(path);
        }

        return AcceptOutcome.Done([.. paths]);
    }

    private AcceptOutcome AcceptOpen(string typed, string path)
    {
        if (File.Exists(path))
        {
            return AcceptOutcome.Done(path);
        }

        if (!Path.HasExtension(path) && SelectedFilter?.SingleExtension is { } ext && File.Exists(path + ext))
        {
            return AcceptOutcome.Done(path + ext);
        }

        return CheckFileExists
            ? Fail($"Can't find \"{typed}\". Check the file name and try again.")
            : AcceptOutcome.Done(path);
    }

    private AcceptOutcome AcceptSave(string path)
    {
        if (AddExtension && !Path.HasExtension(path) && (SelectedFilter?.SingleExtension ?? NormalizedDefaultExt) is { } ext)
        {
            path += ext;
        }

        var folder = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(folder) || !Directory.Exists(folder))
        {
            return Fail($"The folder \"{folder}\" doesn't exist.");
        }

        if (Path.GetFileName(path).Length == 0)
        {
            return Fail("Type a file name.");
        }

        return File.Exists(path) && OverwritePrompt
            ? new AcceptOutcome(AcceptKind.ConfirmOverwrite, [path], $"{Path.GetFileName(path)} already exists.\nDo you want to replace it?")
            : AcceptOutcome.Done(path);
    }

    private string? NormalizedDefaultExt =>
        string.IsNullOrWhiteSpace(DefaultExt) ? null : DefaultExt.StartsWith('.') ? DefaultExt : "." + DefaultExt;

    /// <summary>The typed wildcard becomes the filter; a folder before it is opened.</summary>
    private AcceptOutcome ApplyPattern(string path)
    {
        var folder = Path.GetDirectoryName(path);
        _customPattern = Path.GetFileName(path);
        FileNameText = string.Empty;
        if (folder is not null && !string.Equals(Path.TrimEndingDirectorySeparator(folder), CurrentFolder, StringComparison.OrdinalIgnoreCase))
        {
            if (!Navigate(folder))
            {
                return AcceptOutcome.Error(Message ?? string.Empty);
            }
        }
        else
        {
            _ = Refresh();
        }

        return AcceptOutcome.Navigated;
    }

    /// <summary>The typed text as a full path: as is when rooted, else under the current folder.</summary>
    private string? Resolve(string typed)
    {
        try
        {
            if (Path.IsPathFullyQualified(typed))
            {
                return Path.GetFullPath(typed);
            }

            if (typed.Length == 2 && typed[1] == ':')
            {
                return Path.GetFullPath(typed + Path.DirectorySeparatorChar);
            }

            return CurrentFolder is { } current ? Path.GetFullPath(Path.Combine(current, typed)) : null;
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    private static bool IsValidInput(string text, bool allowWildcards)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            var bad = c switch
            {
                '\\' or '/' => false,
                ':' => i != 1,
                '*' or '?' => !allowWildcards,
                '"' or '<' or '>' or '|' => true,
                _ => c < 32,
            };
            if (bad)
            {
                return false;
            }
        }

        return true;
    }

    private AcceptOutcome Fail(string message)
    {
        Message = message;
        return AcceptOutcome.Error(message);
    }

    private void OnHistoryChanged()
    {
        OnPropertyChanged(nameof(CanGoBack));
        OnPropertyChanged(nameof(CanGoForward));
    }

    private bool Set<T>(ref T field, T value, [CallerMemberName] string name = "")
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(name);
        return true;
    }

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    [GeneratedRegex("\"([^\"]+)\"")]
    private static partial Regex QuotedNameRegex();
}
