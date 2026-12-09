using ScopeCam.Core;
using SkyCam.Core;
using SkyCam.Core.Devices;

namespace ScopeCam.Core.Tests;

public sealed class ScopeSettingsTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "ScopeCamTests-" + Guid.NewGuid().ToString("N"));

    private string FilePath => Path.Combine(_dir, "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_dir))
        {
            Directory.Delete(_dir, recursive: true);
        }
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var s = ScopeSettingsFile.Load(FilePath);
        Assert.Same(ScopeSettings.Default, s);
        Assert.True(s.RecordFinder && s.RecordEyepiece);
        Assert.Equal(ViewLayout.SideBySide, s.Layout);
    }

    [Fact]
    public void Settings_round_trip()
    {
        var settings = ScopeSettings.Default
            .WithSelection(ScopeCamera.Finder, new CameraSelection("usb#vid_1&pid_2", "Finder cam", 0))
            .WithSelection(ScopeCamera.Eyepiece, new CameraSelection(null, "Eyepiece cam", 1))
            .WithMode("usb#vid_1&pid_2", new CameraMode(1920, 1080, "MJPG", 30))
            .WithRecord(ScopeCamera.Eyepiece, false) with
        {
            RecordRoot = @"D:\Scope",
            Layout = ViewLayout.Eyepiece,
            MinFreeGb = 5,
        };

        ScopeSettingsFile.Save(settings, FilePath);
        var loaded = ScopeSettingsFile.Load(FilePath);

        Assert.Equal(settings.Finder, loaded.Finder);
        Assert.Equal(settings.Eyepiece, loaded.Eyepiece);
        Assert.Equal(new CameraMode(1920, 1080, "MJPG", 30), loaded.ModeFor("usb#vid_1&pid_2"));
        Assert.True(loaded.RecordFinder);
        Assert.False(loaded.RecordEyepiece);
        Assert.Equal(@"D:\Scope", loaded.RecordRoot);
        Assert.Equal(ViewLayout.Eyepiece, loaded.Layout);
        Assert.Equal(5, loaded.MinFreeGb);
        Assert.Contains("\"Eyepiece\"", File.ReadAllText(FilePath), StringComparison.Ordinal);
    }

    [Fact]
    public void Display_state_round_trips()
    {
        var settings = ScopeSettings.Default
            .WithDisplay(ScopeCamera.Finder, new CameraDisplay(90, 2.5, 0.3, 0.7))
            .WithDisplay(ScopeCamera.Eyepiece, new CameraDisplay(-12, NightVisionTint: false)) with
        {
            SplitRatio = 0.35,
            ShowToolbar = false,
            Window = new WindowPlacement(-1800, 40, 1500, 900, true),
        };

        ScopeSettingsFile.Save(settings, FilePath);
        var loaded = ScopeSettingsFile.Load(FilePath);

        Assert.Equal(new CameraDisplay(90, 2.5, 0.3, 0.7), loaded.DisplayFor(ScopeCamera.Finder));
        Assert.Equal(new CameraDisplay(-12, NightVisionTint: false), loaded.DisplayFor(ScopeCamera.Eyepiece));
        Assert.Equal(0.35, loaded.SplitRatio);
        Assert.False(loaded.ShowToolbar);
        Assert.Equal(new WindowPlacement(-1800, 40, 1500, 900, true), loaded.Window);
    }

    [Fact]
    public void Odd_display_values_are_made_usable()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, """{ "finderDisplay": { "rotation": 450, "zoom": 0.2, "centerX": 3, "centerY": -1 }, "window": { "left": 0, "top": 0, "width": 0, "height": 10 } }""");

        var loaded = ScopeSettingsFile.Load(FilePath);

        Assert.Equal(new CameraDisplay(90, 1, 1, 0), loaded.FinderDisplay);
        Assert.True(loaded.FinderDisplay.NightVisionTint); // not in the file: red, as before the option existed
        Assert.Equal(CameraDisplay.Default, loaded.EyepieceDisplay);
        Assert.Null(loaded.Window);
        Assert.True(loaded.ShowToolbar);
    }

    [Fact]
    public void A_damaged_file_gives_defaults()
    {
        Directory.CreateDirectory(_dir);
        File.WriteAllText(FilePath, "{ not json");
        Assert.Same(ScopeSettings.Default, ScopeSettingsFile.Load(FilePath));
    }
}

public sealed class ScopeSettingsPartialFileTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "ScopeCamPartial-" + Guid.NewGuid().ToString("N") + ".json");

    public void Dispose() => File.Delete(_file);

    [Fact]
    public void A_hand_written_file_with_only_some_settings_keeps_the_rest_at_defaults()
    {
        File.WriteAllText(_file, """{ "recordRoot": "D:\\Scope", "layout": "Finder" }""");
        var s = ScopeSettingsFile.Load(_file);
        Assert.Equal(@"D:\Scope", s.RecordRoot);
        Assert.Equal(ViewLayout.Finder, s.Layout);
        Assert.True(s.RecordFinder);
        Assert.Equal(10, s.MinFreeGb);
    }

    [Fact]
    public void A_file_that_cannot_be_read_is_kept_aside_rather_than_overwritten()
    {
        // A single backslash is a common hand-editing slip; the next save must not lose the user's file.
        File.WriteAllText(_file, """{ "recordRoot": "D:\Scope" }""");
        Assert.Same(ScopeSettings.Default, ScopeSettingsFile.Load(_file));
        Assert.False(File.Exists(_file));
        var kept = _file + ".unreadable";
        Assert.Contains("Scope", File.ReadAllText(kept), StringComparison.Ordinal);
        File.Delete(kept);
    }
}
