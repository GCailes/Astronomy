using System.IO;
using SkyCam.Dialogs.Files;

namespace SkyCam.Dialogs.Tests;

/// <summary>The file browser's behaviour, on a real temporary folder.</summary>
public sealed class FileBrowserModelTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "skycam-dialog-tests-" + Guid.NewGuid().ToString("N"));

    public FileBrowserModelTests()
    {
        Directory.CreateDirectory(Path.Combine(_root, "2026"));
        Directory.CreateDirectory(Path.Combine(_root, "Exports"));
        foreach (var name in new[] { "night2.avi", "night10.avi", "meteor.mp4", "notes.txt", "scenario.json" })
        {
            File.WriteAllText(Path.Combine(_root, name), name);
        }

        var hidden = Path.Combine(_root, "hidden.avi");
        File.WriteAllText(hidden, "x");
        File.SetAttributes(hidden, FileAttributes.Hidden);
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(_root, recursive: true);
    }

    [Fact]
    public async Task Lists_folders_then_matching_files_and_skips_hidden_ones()
    {
        var model = await Open(FileBrowserMode.Open, "Videos|*.avi;*.mp4|All files|*.*");

        Assert.Equal(["2026", "Exports", "meteor.mp4", "night2.avi", "night10.avi"], model.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Changing_the_filter_relists()
    {
        var model = await Open(FileBrowserMode.Open, "Videos|*.avi|Scenarios|*.json");

        model.SelectedFilter = model.Filters[1];
        await model.Loading;

        Assert.Equal(["2026", "Exports", "scenario.json"], model.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Folder_mode_lists_only_folders()
    {
        var model = await Open(FileBrowserMode.Folder);

        Assert.All(model.Entries, e => Assert.Equal(FileEntryKind.Folder, e.Kind));
        Assert.Equal(2, model.Entries.Count);
    }

    [Fact]
    public async Task Search_narrows_the_list()
    {
        var model = await Open(FileBrowserMode.Open);

        model.SearchText = "NIGHT";

        Assert.Equal(["night2.avi", "night10.avi"], model.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Back_forward_and_up_move_through_history()
    {
        var model = await Open(FileBrowserMode.Open);
        var sub = Path.Combine(_root, "2026");

        model.Navigate(sub);
        await model.Loading;
        Assert.Equal(sub, model.CurrentFolder);
        Assert.True(model.CanGoBack);

        model.GoBack();
        Assert.Equal(_root, model.CurrentFolder);
        Assert.True(model.CanGoForward);

        model.GoForward();
        Assert.Equal(sub, model.CurrentFolder);

        model.GoUp();
        Assert.Equal(_root, model.CurrentFolder);
        await model.Loading;
    }

    [Fact]
    public async Task Navigating_to_a_missing_folder_stays_put_with_a_message()
    {
        var model = await Open(FileBrowserMode.Open);

        Assert.False(model.Navigate(Path.Combine(_root, "nope")));
        Assert.Equal(_root, model.CurrentFolder);
        Assert.NotNull(model.Message);
    }

    [Fact]
    public async Task Open_accepts_a_typed_existing_file()
    {
        var model = await Open(FileBrowserMode.Open);
        model.FileNameText = "meteor.mp4";

        var outcome = model.Accept([]);

        Assert.Equal(AcceptKind.Accept, outcome.Kind);
        Assert.Equal(Path.Combine(_root, "meteor.mp4"), outcome.Paths.Single());
    }

    [Fact]
    public async Task Open_refuses_a_missing_file()
    {
        var model = await Open(FileBrowserMode.Open);
        model.FileNameText = "missing.mp4";

        var outcome = model.Accept([]);

        Assert.Equal(AcceptKind.Error, outcome.Kind);
        Assert.Contains("missing.mp4", model.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Open_completes_the_extension_from_a_single_extension_filter()
    {
        var model = await Open(FileBrowserMode.Open, "Scenarios|*.json");
        model.FileNameText = "scenario";

        Assert.Equal(Path.Combine(_root, "scenario.json"), model.Accept([]).Paths.Single());
    }

    [Fact]
    public async Task Typing_a_folder_name_opens_it()
    {
        var model = await Open(FileBrowserMode.Open);
        model.FileNameText = "Exports";

        var outcome = model.Accept([]);
        await model.Loading;

        Assert.Equal(AcceptKind.Navigated, outcome.Kind);
        Assert.Equal(Path.Combine(_root, "Exports"), model.CurrentFolder);
        Assert.Equal(string.Empty, model.FileNameText);
    }

    [Fact]
    public async Task Typing_a_wildcard_filters_the_list()
    {
        var model = await Open(FileBrowserMode.Open);
        model.FileNameText = "*.txt";

        Assert.Equal(AcceptKind.Navigated, model.Accept([]).Kind);
        await model.Loading;

        Assert.Equal(["2026", "Exports", "notes.txt"], model.Entries.Select(e => e.Name));
    }

    [Fact]
    public async Task Selecting_a_file_fills_the_name_box_and_ok_opens_it()
    {
        var model = await Open(FileBrowserMode.Open);
        var file = model.Entries.Single(e => e.Name == "notes.txt");

        model.OnSelectionChanged([file]);
        Assert.Equal("notes.txt", model.FileNameText);
        Assert.Equal(file.FullPath, model.Accept([file]).Paths.Single());
    }

    [Fact]
    public async Task Multiselect_returns_every_selected_file()
    {
        var model = await Open(FileBrowserMode.Open, multiselect: true);
        var files = model.Entries.Where(e => e.Name.EndsWith(".avi", StringComparison.Ordinal)).ToList();

        model.OnSelectionChanged(files);
        Assert.Equal("\"night2.avi\" \"night10.avi\"", model.FileNameText);

        var outcome = model.Accept(files);
        Assert.Equal(files.Select(f => f.FullPath), outcome.Paths);
    }

    [Fact]
    public async Task Ok_on_a_selected_folder_opens_it_in_open_mode()
    {
        var model = await Open(FileBrowserMode.Open);
        var folder = model.Entries.First(e => e.Kind == FileEntryKind.Folder);

        Assert.Equal(AcceptKind.Navigated, model.Accept([folder]).Kind);
        Assert.Equal(folder.FullPath, model.CurrentFolder);
        await model.Loading;
    }

    [Fact]
    public async Task Save_adds_the_filter_extension_and_accepts_a_new_name()
    {
        var model = await Open(FileBrowserMode.Save, "Scenarios|*.json");
        model.FileNameText = "tonight";

        var outcome = model.Accept([]);

        Assert.Equal(AcceptKind.Accept, outcome.Kind);
        Assert.Equal(Path.Combine(_root, "tonight.json"), outcome.Paths.Single());
    }

    [Fact]
    public async Task Save_uses_the_default_extension_when_the_filter_has_none()
    {
        var model = await Open(FileBrowserMode.Save, "All files|*.*", defaultExt: "csv");
        model.FileNameText = "export";

        Assert.Equal(Path.Combine(_root, "export.csv"), model.Accept([]).Paths.Single());
    }

    [Fact]
    public async Task Save_asks_before_replacing_an_existing_file()
    {
        var model = await Open(FileBrowserMode.Save, "Scenarios|*.json");
        model.FileNameText = "scenario.json";

        var outcome = model.Accept([]);

        Assert.Equal(AcceptKind.ConfirmOverwrite, outcome.Kind);
        Assert.Equal(Path.Combine(_root, "scenario.json"), outcome.Paths.Single());
    }

    [Fact]
    public async Task Save_refuses_a_name_in_a_missing_folder_or_with_bad_characters()
    {
        var model = await Open(FileBrowserMode.Save);

        model.FileNameText = @"nope\file.txt";
        Assert.Equal(AcceptKind.Error, model.Accept([]).Kind);

        model.FileNameText = "bad<name>.txt";
        Assert.Equal(AcceptKind.Error, model.Accept([]).Kind);
    }

    [Fact]
    public async Task Folder_mode_picks_the_selected_folder_or_else_the_current_one()
    {
        var model = await Open(FileBrowserMode.Folder);
        var exports = model.Entries.Single(e => e.Name == "Exports");

        model.OnSelectionChanged([exports]);
        Assert.Equal("Exports", model.FileNameText);
        Assert.Equal(exports.FullPath, model.Accept([exports]).Paths.Single());

        model.OnSelectionChanged([]);
        Assert.Equal(_root, model.Accept([]).Paths.Single());
    }

    [Fact]
    public async Task Folder_mode_accepts_a_typed_existing_folder_and_refuses_a_missing_one()
    {
        var model = await Open(FileBrowserMode.Folder);

        model.FileNameText = "2026";
        Assert.Equal(Path.Combine(_root, "2026"), model.Accept([]).Paths.Single());

        model.FileNameText = "1999";
        Assert.Equal(AcceptKind.Error, model.Accept([]).Kind);
    }

    [Fact]
    public async Task This_pc_lists_the_drives()
    {
        var model = await Open(FileBrowserMode.Folder);

        model.Navigate(null);
        await model.Loading;

        Assert.Equal(FileBrowserModel.ThisPcName, model.AddressText);
        Assert.Contains(model.Entries, e => e.Kind == FileEntryKind.Drive && string.Equals(e.FullPath, Path.GetPathRoot(_root), StringComparison.OrdinalIgnoreCase));
        Assert.False(model.CanGoUp);
    }

    private async Task<FileBrowserModel> Open(FileBrowserMode mode, string? filter = null, bool multiselect = false, string? defaultExt = null)
    {
        var model = new FileBrowserModel(mode, FileFilter.Parse(filter)) { Multiselect = multiselect, DefaultExt = defaultExt };
        Assert.True(model.Navigate(_root));
        await model.Loading;
        return model;
    }
}
