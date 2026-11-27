using System.IO;
using SkyCam.Presentation.Theming;

namespace SkyCam.Presentation.Tests;

public sealed class ThemeSettingsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "skycam-theme-tests-" + Guid.NewGuid().ToString("N"));

    private string SettingsPath => Path.Combine(_folder, "nested", "theme-settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void TryLoad_rejects_missing_empty_and_half_written_files_so_followers_ignore_them()
    {
        Assert.False(ThemeSettings.TryLoad(SettingsPath, out _));
        new ThemeSettings { Theme = AppTheme.NightVision }.Save(SettingsPath);
        Assert.True(ThemeSettings.TryLoad(SettingsPath, out var loaded));
        Assert.Equal(AppTheme.NightVision, loaded.Theme);

        File.WriteAllText(SettingsPath, "");
        Assert.False(ThemeSettings.TryLoad(SettingsPath, out _));
        File.WriteAllText(SettingsPath, "{ \"theme\": \"Ni");
        Assert.False(ThemeSettings.TryLoad(SettingsPath, out _));
    }

    [Fact]
    public void Defaults_to_dark_at_full_brightness_when_nothing_is_saved()
    {
        var settings = ThemeSettings.Load(SettingsPath);

        Assert.Equal(AppTheme.Dark, settings.Theme);
        Assert.Equal(1.0, settings.UiBrightness);
        Assert.Equal(1.0, settings.ImageBrightness);
    }

    [Fact]
    public void Saved_settings_load_back()
    {
        new ThemeSettings { Theme = AppTheme.NightVision, UiBrightness = 0.45, ImageBrightness = 0.3 }.Save(SettingsPath);

        var loaded = ThemeSettings.Load(SettingsPath);

        Assert.Equal(AppTheme.NightVision, loaded.Theme);
        Assert.Equal(0.45, loaded.UiBrightness);
        Assert.Equal(0.3, loaded.ImageBrightness);
    }

    [Fact]
    public void The_theme_is_stored_by_name()
    {
        new ThemeSettings { Theme = AppTheme.Light }.Save(SettingsPath);

        Assert.Contains("\"Light\"", File.ReadAllText(SettingsPath), StringComparison.Ordinal);
    }

    [Fact]
    public void A_corrupt_file_gives_the_defaults()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, "{ this is not json");

        Assert.Equal(new ThemeSettings(), ThemeSettings.Load(SettingsPath));
    }

    [Fact]
    public void Out_of_range_values_are_pulled_into_range()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{ "theme": "NightVision", "uiBrightness": 0, "imageBrightness": 7 }""");

        var loaded = ThemeSettings.Load(SettingsPath);

        Assert.Equal(AppTheme.NightVision, loaded.Theme);
        Assert.Equal(ThemeSettings.MinUiBrightness, loaded.UiBrightness);
        Assert.Equal(1.0, loaded.ImageBrightness);
    }

    [Fact]
    public void An_unknown_theme_value_falls_back_to_dark()
    {
        var unregistered = new AppTheme("Purple", "Purple", ThemeRegistry.Palette("Purple.xaml"), isDark: true);

        Assert.Equal(AppTheme.Dark, new ThemeSettings { Theme = unregistered }.Normalized().Theme);
        Assert.Equal(AppTheme.Dark, new ThemeSettings { Theme = null! }.Normalized().Theme);
    }

    [Fact]
    public void An_unknown_saved_theme_loads_as_dark()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, """{ "theme": "Purple", "uiBrightness": 0.5 }""");

        var loaded = ThemeSettings.Load(SettingsPath);

        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(0.5, loaded.UiBrightness);
    }

    [Theory]
    [InlineData("Light", "Light")]
    [InlineData("dark", "Dark")]
    [InlineData("NightVision", "NightVision")]
    [InlineData("night-vision", "NightVision")]
    [InlineData("Night vision", "NightVision")]
    [InlineData("night", "NightVision")]
    [InlineData("RED", "NightVision")]
    public void Command_line_theme_names_parse(string text, string expectedId)
    {
        Assert.True(ThemeSettings.TryParseTheme(text, out var theme));
        Assert.Equal(expectedId, theme.Id);
    }

    [Fact]
    public void The_registry_lists_the_built_in_themes_in_order_with_dark_as_default()
    {
        Assert.Equal(["Light", "Dark", "NightVision"], ThemeRegistry.All.Take(3).Select(t => t.Id));
        Assert.Same(AppTheme.Dark, ThemeRegistry.Default);
        Assert.True(AppTheme.NightVision.IsNightVision && AppTheme.NightVision.IsDark);
        Assert.False(AppTheme.Light.IsDark);
    }

    [Fact]
    public void A_theme_whose_name_is_taken_is_refused()
    {
        var clash = new AppTheme("Crimson", "Crimson", ThemeRegistry.Palette("Crimson.xaml"), isDark: true, isNightVision: false, "Red");

        Assert.Throws<ArgumentException>(() => ThemeRegistry.Register(clash));
        Assert.DoesNotContain(ThemeRegistry.All, t => t.Id == "Crimson");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("purple")]
    public void Unknown_theme_names_do_not_parse(string? text)
    {
        Assert.False(ThemeSettings.TryParseTheme(text, out _));
    }
}
