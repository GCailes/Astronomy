using System.ComponentModel;
using System.Windows;
using SkyCam.Dialogs.Files;
using SkyCam.Dialogs.Messages;

namespace SkyCam.Dialogs.Tests;

/// <summary>The small parts: filters, sizes, sort order and message box buttons.</summary>
public sealed class DialogPartsTests
{
    [Fact]
    public void Parses_a_win32_filter_string()
    {
        var filters = FileFilter.Parse("Video files|*.mp4;*.avi;*.mkv|All files|*.*");

        Assert.Equal(2, filters.Count);
        Assert.Equal("Video files", filters[0].Name);
        Assert.Equal(["*.mp4", "*.avi", "*.mkv"], filters[0].Patterns);
        Assert.True(filters[1].MatchesEverything);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  ")]
    public void An_empty_filter_gives_no_filters(string? text) => Assert.Empty(FileFilter.Parse(text));

    [Fact]
    public void An_odd_number_of_parts_is_refused() => Assert.Throws<ArgumentException>(() => FileFilter.Parse("Videos|*.mp4|All files"));

    [Theory]
    [InlineData("night.MP4", true)]
    [InlineData("night.avi", true)]
    [InlineData("night.mp4.txt", false)]
    [InlineData("notes.txt", false)]
    public void Matches_by_pattern_ignoring_case(string name, bool expected) =>
        Assert.Equal(expected, FileFilter.Parse("Videos|*.mp4;*.avi")[0].Matches(name));

    [Fact]
    public void All_files_matches_names_without_an_extension() => Assert.True(FileFilter.All.Matches("README"));

    [Theory]
    [InlineData("*.json", ".json")]
    [InlineData("*.mp4;*.avi", null)]
    [InlineData("*.*", null)]
    [InlineData("data*.csv", null)]
    public void Single_extension_is_known_only_for_one_plain_pattern(string patterns, string? expected) =>
        Assert.Equal(expected, FileFilter.Parse($"x|{patterns}")[0].SingleExtension);

    [Fact]
    public void Drop_down_text_lists_the_patterns_unless_the_name_already_does()
    {
        Assert.Equal("Videos (*.mp4;*.avi)", FileFilter.Parse("Videos|*.mp4;*.avi")[0].ToString());
        Assert.Equal("Scenarios (*.json)", FileFilter.Parse("Scenarios (*.json)|*.json")[0].ToString());
    }

    [Theory]
    [InlineData(0, "0 KB")]
    [InlineData(1, "1 KB")]
    [InlineData(1024, "1 KB")]
    [InlineData(1025, "2 KB")]
    [InlineData(5L * 1024 * 1024, "5 MB")]
    [InlineData(3L * 1024 * 1024 * 1024, "3 GB")]
    public void Sizes_read_like_explorer(long bytes, string expected) => Assert.Equal(expected, FileEntry.FormatSize(bytes));

    [Fact]
    public void Folders_come_first_and_names_sort_naturally()
    {
        FileEntry File(string name, long size = 1) => new(FileEntryKind.File, name, @"C:\" + name, null, size, "");
        FileEntry Folder(string name) => new(FileEntryKind.Folder, name, @"C:\" + name, null, null, "");
        var entries = new List<FileEntry> { File("night10.avi"), Folder("zeta"), File("night2.avi"), Folder("Alpha"), File("a.avi") };

        entries.Sort(new FileEntryComparer(FileColumn.Name, ListSortDirection.Ascending));
        Assert.Equal(["Alpha", "zeta", "a.avi", "night2.avi", "night10.avi"], entries.Select(e => e.Name));

        entries.Sort(new FileEntryComparer(FileColumn.Name, ListSortDirection.Descending));
        Assert.Equal(["zeta", "Alpha", "night10.avi", "night2.avi", "a.avi"], entries.Select(e => e.Name));
    }

    [Theory]
    [InlineData(MessageBoxButton.OK, MessageBoxResult.OK)]
    [InlineData(MessageBoxButton.OKCancel, MessageBoxResult.Cancel)]
    [InlineData(MessageBoxButton.YesNo, MessageBoxResult.No)]
    [InlineData(MessageBoxButton.YesNoCancel, MessageBoxResult.Cancel)]
    public void Closing_a_message_box_gives_the_same_result_as_windows(MessageBoxButton buttons, MessageBoxResult expected) =>
        Assert.Equal(expected, ThemedMessageBox.CloseResultFor(buttons));

    [Fact]
    public void Message_box_buttons_are_in_windows_order() =>
        Assert.Equal([MessageBoxResult.Yes, MessageBoxResult.No, MessageBoxResult.Cancel], ThemedMessageBox.ButtonsFor(MessageBoxButton.YesNoCancel));
}
