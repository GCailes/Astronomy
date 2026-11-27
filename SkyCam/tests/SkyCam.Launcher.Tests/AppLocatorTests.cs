using System.IO;

namespace SkyCam.Launcher.Tests;

public sealed class AppLocatorTests
{
    private static readonly LaunchTarget Viewer = LaunchTarget.All.Single(t => t.Project == "SkyCam.Viewer");

    [Fact]
    public void Looks_next_to_the_launcher_then_in_the_apps_own_build_folder()
    {
        var candidates = AppLocator.Candidates(Viewer, @"C:\Repos\SkyCam\src\SkyCam.Launcher\bin\Release\net10.0-windows\", null);

        Assert.Equal(
            [
                @"C:\Repos\SkyCam\src\SkyCam.Launcher\bin\Release\net10.0-windows\SkyCam.Viewer.exe",
                @"C:\Repos\SkyCam\src\SkyCam.Viewer\bin\Release\net10.0-windows\SkyCam.Viewer.exe",
            ],
            candidates);
    }

    [Fact]
    public void A_published_folder_is_only_looked_in_itself()
    {
        var candidates = AppLocator.Candidates(Viewer, @"D:\Apps\SkyCam", null);

        Assert.Equal([@"D:\Apps\SkyCam\SkyCam.Viewer.exe"], candidates);
    }

    [Fact]
    public void A_configured_path_is_the_only_one_tried()
    {
        var candidates = AppLocator.Candidates(Viewer, @"C:\Repos\SkyCam\src\SkyCam.Launcher\bin\Debug\net10.0-windows", @"E:\Other\SkyCam.Viewer.exe");

        Assert.Equal([@"E:\Other\SkyCam.Viewer.exe"], candidates);
    }

    [Fact]
    public void Find_returns_the_first_that_exists()
    {
        var found = AppLocator.Find(Viewer, @"C:\Repos\SkyCam\src\SkyCam.Launcher\bin\Debug\net10.0-windows", null, p => p.Contains(@"\SkyCam.Viewer\", StringComparison.Ordinal));

        Assert.Equal(@"C:\Repos\SkyCam\src\SkyCam.Viewer\bin\Debug\net10.0-windows\SkyCam.Viewer.exe", found);
        Assert.Null(AppLocator.Find(Viewer, @"D:\Apps\SkyCam", null, _ => false));
    }

    [Fact]
    public void Every_app_has_its_own_instance_name()
    {
        Assert.Equal(LaunchTarget.All.Count, LaunchTarget.All.Select(t => t.InstanceName).Distinct().Count());
        Assert.Contains(LaunchTarget.All, t => t.IsConsole && t.Project == "SkyCam.Recorder");
    }
}

public sealed class LauncherSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "SkyCam.Launcher.Tests", Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_folder, "launcher-settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void Missing_file_gives_defaults()
    {
        var settings = LauncherSettings.Load(SettingsPath, out var readable);

        Assert.True(readable);
        Assert.Equal("", settings.RecorderArguments);
        Assert.Empty(settings.Programs);
        Assert.Null(settings.Left);
    }

    [Fact]
    public void Round_trips_and_matches_program_names_in_any_case()
    {
        new LauncherSettings
        {
            RecorderArguments = "--schedule on",
            Programs = new(StringComparer.OrdinalIgnoreCase) { ["SkyCam.Viewer"] = @"D:\x\SkyCam.Viewer.exe" },
            Left = 10,
            Top = 20,
        }.Save(SettingsPath);
        File.WriteAllText(SettingsPath, File.ReadAllText(SettingsPath).Replace("SkyCam.Viewer\"", "skycam.viewer\"", StringComparison.Ordinal));

        var loaded = LauncherSettings.Load(SettingsPath, out var readable);

        Assert.True(readable);
        Assert.Equal("--schedule on", loaded.RecorderArguments);
        Assert.Equal(@"D:\x\SkyCam.Viewer.exe", loaded.ProgramFor(LaunchTarget.All.Single(t => t.Project == "SkyCam.Viewer")));
        Assert.Equal(10, loaded.Left);
        Assert.Equal(20, loaded.Top);
    }

    [Fact]
    public void A_broken_file_is_reported_unreadable()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(SettingsPath, "{ \"recorderArguments\": ");

        LauncherSettings.Load(SettingsPath, out var readable);

        Assert.False(readable);
    }
}
