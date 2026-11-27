using System.IO;
using System.Windows;

namespace SkyCam.Dialogs.Files;

/// <summary>
/// Shared settings of the themed file dialogs. The property names match <c>Microsoft.Win32.OpenFileDialog</c> and
/// friends, so swapping one for the other is a change of class name.
/// </summary>
public abstract class ThemedFileDialogBase
{
    private protected ThemedFileDialogBase(FileBrowserMode mode)
    {
        Mode = mode;
    }

    /// <summary>The title bar text; a sensible default for the kind of dialog if empty.</summary>
    public string Title { get; set; } = string.Empty;

    /// <summary>The folder to open in. If empty or missing: the folder of <see cref="FileName"/>, then the last folder used.</summary>
    public string InitialDirectory { get; set; } = string.Empty;

    /// <summary>Extra folders listed under the standard places, such as the app's recordings folder.</summary>
    public IList<string> CustomPlaces { get; } = [];

    /// <summary>Show hidden and system files and folders.</summary>
    public bool ShowHiddenItems { get; set; }

    /// <summary>
    /// Whether to remember the chosen folder and open there next time no <see cref="InitialDirectory"/> is given.
    /// </summary>
    public bool RememberFolder { get; set; } = true;

    private protected FileBrowserMode Mode { get; }

    /// <summary>Shows the dialog modally over <paramref name="owner"/> (default: the app's active window). True on OK.</summary>
    public bool? ShowDialog(Window? owner = null)
    {
        var model = CreateModel();
        var memoryKey = FolderMemory.KeyFor(Mode);
        var start = StartFolder() ?? (RememberFolder ? FolderMemory.Recall(memoryKey) : null) ?? DefaultFolder();
        var window = new FileBrowserWindow(model, string.IsNullOrWhiteSpace(Title) ? DefaultTitle : Title, start, FileBrowserModel.StandardPlaces(CustomPlaces));
        var ok = DialogHost.ShowModal(window, owner) == true && window.Result.Count > 0;
        if (!ok)
        {
            return false;
        }

        OnAccepted(window.Result, model);
        var folder = Mode == FileBrowserMode.Folder ? window.Result[0] : Path.GetDirectoryName(window.Result[0]);
        if (RememberFolder && !string.IsNullOrEmpty(folder))
        {
            FolderMemory.Remember(memoryKey, folder);
        }

        return true;
    }

    private protected abstract string DefaultTitle { get; }

    private protected abstract FileBrowserModel CreateModel();

    private protected abstract void OnAccepted(IReadOnlyList<string> paths, FileBrowserModel model);

    /// <summary>The InitialDirectory if it exists, else the folder of a full initial name.</summary>
    private protected virtual string? StartFolder() =>
        !string.IsNullOrWhiteSpace(InitialDirectory) && Directory.Exists(InitialDirectory) ? InitialDirectory : null;

    private static string DefaultFolder()
    {
        var docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
        return Directory.Exists(docs) ? docs : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    }
}

/// <summary>Shared by open and save: file names, filters and extensions.</summary>
public abstract class ThemedFileDialog : ThemedFileDialogBase
{
    private protected ThemedFileDialog(FileBrowserMode mode)
        : base(mode)
    {
    }

    /// <summary>The chosen file (full path) after OK. Before showing: a name, or full path, to start with.</summary>
    public string FileName { get; set; } = string.Empty;

    /// <summary>Every chosen file after OK (one unless multi-select).</summary>
    public string[] FileNames { get; private set; } = [];

    /// <summary>The chosen file's name without its folder.</summary>
    public string SafeFileName => Path.GetFileName(FileName);

    /// <summary>Win32-style filter, "Images|*.jpg;*.png|All files|*.*". Empty shows every file.</summary>
    public string Filter { get; set; } = string.Empty;

    /// <summary>The filter shown first, counting from 1 (as in the Windows dialogs); after OK, the one in use.</summary>
    public int FilterIndex { get; set; } = 1;

    private protected override string? StartFolder()
    {
        if (base.StartFolder() is { } folder)
        {
            return folder;
        }

        var dir = Path.IsPathFullyQualified(FileName) ? Path.GetDirectoryName(FileName) : null;
        return dir is not null && Directory.Exists(dir) ? dir : null;
    }

    private protected FileBrowserModel Configure(FileBrowserModel model)
    {
        if (model.Filters.Count > 0)
        {
            model.SelectedFilter = model.Filters[Math.Clamp(FilterIndex - 1, 0, model.Filters.Count - 1)];
        }

        model.FileNameText = Path.GetFileName(FileName);
        return model;
    }

    private protected override void OnAccepted(IReadOnlyList<string> paths, FileBrowserModel model)
    {
        FileNames = [.. paths];
        FileName = paths[0];
        if (model.SelectedFilter is { } filter)
        {
            FilterIndex = model.Filters.ToList().IndexOf(filter) + 1;
        }
    }
}

/// <summary>Themed replacement for <c>Microsoft.Win32.OpenFileDialog</c>.</summary>
public sealed class ThemedOpenFileDialog : ThemedFileDialog
{
    public ThemedOpenFileDialog()
        : base(FileBrowserMode.Open)
    {
    }

    /// <summary>Allow several files to be chosen (see <see cref="ThemedFileDialog.FileNames"/>).</summary>
    public bool Multiselect { get; set; }

    /// <summary>Refuse a typed name that is not an existing file. On by default.</summary>
    public bool CheckFileExists { get; set; } = true;

    private protected override string DefaultTitle => "Open";

    private protected override FileBrowserModel CreateModel() =>
        Configure(new FileBrowserModel(Mode, FileFilter.Parse(Filter)) { Multiselect = Multiselect, CheckFileExists = CheckFileExists, ShowHidden = ShowHiddenItems });
}

/// <summary>Themed replacement for <c>Microsoft.Win32.SaveFileDialog</c>.</summary>
public sealed class ThemedSaveFileDialog : ThemedFileDialog
{
    public ThemedSaveFileDialog()
        : base(FileBrowserMode.Save)
    {
    }

    /// <summary>Ask before replacing an existing file. On by default.</summary>
    public bool OverwritePrompt { get; set; } = true;

    /// <summary>Add the filter's extension, or <see cref="DefaultExt"/>, when the name has none. On by default.</summary>
    public bool AddExtension { get; set; } = true;

    /// <summary>The extension to add when the filter does not name a single one ("txt" or ".txt").</summary>
    public string DefaultExt { get; set; } = string.Empty;

    private protected override string DefaultTitle => "Save as";

    private protected override FileBrowserModel CreateModel() =>
        Configure(new FileBrowserModel(Mode, FileFilter.Parse(Filter))
        {
            OverwritePrompt = OverwritePrompt,
            AddExtension = AddExtension,
            DefaultExt = DefaultExt,
            ShowHidden = ShowHiddenItems,
        });
}

/// <summary>Themed replacement for <c>Microsoft.Win32.OpenFolderDialog</c>.</summary>
public sealed class ThemedFolderDialog : ThemedFileDialogBase
{
    public ThemedFolderDialog()
        : base(FileBrowserMode.Folder)
    {
    }

    /// <summary>The chosen folder (full path) after OK.</summary>
    public string FolderName { get; set; } = string.Empty;

    /// <summary>The chosen folder's name.</summary>
    public string SafeFolderName => Path.GetFileName(Path.TrimEndingDirectorySeparator(FolderName));

    private protected override string DefaultTitle => "Select folder";

    private protected override FileBrowserModel CreateModel() => new(Mode) { ShowHidden = ShowHiddenItems };

    private protected override string? StartFolder()
    {
        if (base.StartFolder() is { } folder)
        {
            return folder;
        }

        return !string.IsNullOrWhiteSpace(FolderName) && Directory.Exists(FolderName) ? FolderName : null;
    }

    private protected override void OnAccepted(IReadOnlyList<string> paths, FileBrowserModel model) => FolderName = paths[0];
}
