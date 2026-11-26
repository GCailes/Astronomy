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
        Assert.Equal(AppTheme.Dark, new ThemeSettings { Theme = (AppTheme)42 }.Normalized().Theme);
    }

    [Theory]
    [InlineData("Light", AppTheme.Light)]
    [InlineData("dark", AppTheme.Dark)]
    [InlineData("NightVision", AppTheme.NightVision)]
    [InlineData("night-vision", AppTheme.NightVision)]
    [InlineData("Night vision", AppTheme.NightVision)]
    [InlineData("night", AppTheme.NightVision)]
    [InlineData("RED", AppTheme.NightVision)]
    public void Command_line_theme_names_parse(string text, AppTheme expected)
    {
        Assert.True(ThemeSettings.TryParseTheme(text, out var theme));
        Assert.Equal(expected, theme);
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
