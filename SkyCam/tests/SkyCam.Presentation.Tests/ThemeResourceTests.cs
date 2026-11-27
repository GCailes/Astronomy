using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Media;
using System.Xml.Linq;
using SkyCam.Presentation.Theming;

namespace SkyCam.Presentation.Tests;

/// <summary>Checks on the theme XAML files themselves (read from the source tree as XML).</summary>
public sealed partial class ThemeResourceTests
{
    private static readonly XNamespace Xaml = "http://schemas.microsoft.com/winfx/2006/xaml";
    private static readonly string Repo = FindRepo();
    private static readonly string Themes = Path.Combine(Repo, "src", "SkyCam.Presentation", "Themes");
    private static readonly string[] AppProjects = ["SkyCam.Presentation", "SkyCam.Dialogs", "SkyCam.App", "SkyCam.Viewer", "SkyCam.Simulator"];

    /// <summary>The palette file of every registered theme, as file names in Themes/.</summary>
    private static readonly string[] Palettes = ThemeRegistry.All.Select(t => Path.GetFileName(t.Palette.AbsolutePath)).ToArray();

    [Fact]
    public void Night_vision_themes_have_no_colour_with_green_or_blue()
    {
        var nightThemes = ThemeRegistry.All.Where(t => t.IsNightVision).ToList();

        Assert.NotEmpty(nightThemes);
        foreach (var theme in nightThemes)
        {
            var colours = ColoursIn(Path.Combine(Themes, Path.GetFileName(theme.Palette.AbsolutePath))).ToList();
            Assert.True(colours.Count > 50, $"Expected {theme.Id}'s colours, found {colours.Count}.");
            Assert.All(colours, c => Assert.True(c.Colour.G == 0 && c.Colour.B == 0, $"{theme.Id}: {c.Text} has green or blue."));
        }
    }

    [Fact]
    public void Every_palette_file_is_a_registered_theme_and_every_theme_has_its_file()
    {
        var files = Directory.EnumerateFiles(Themes, "*.xaml").Select(f => Path.GetFileName(f)).Where(f => f != "Controls.xaml").Order().ToList();

        Assert.Equal(files, Palettes.Order().ToList());
    }

    [Fact]
    public void Controls_xaml_has_no_literal_colours()
    {
        // Everything in the control styles must come from the palette, or night vision could leak colour.
        var literals = ColoursIn(Path.Combine(Themes, "Controls.xaml"))
            .Where(c => c.Text is not ("Transparent" or "#00000000"))
            .Select(c => c.Text)
            .ToList();

        Assert.Empty(literals);
    }

    [Fact]
    public void Every_palette_defines_the_same_theme_keys()
    {
        var light = ThemeKeys(Path.Combine(Themes, "Light.xaml"));

        Assert.NotEmpty(light);
        foreach (var palette in Palettes[1..])
        {
            Assert.Equal(light, ThemeKeys(Path.Combine(Themes, palette)));
        }
    }

    [Fact]
    public void Every_theme_resource_used_by_the_controls_and_apps_exists_in_every_palette()
    {
        var used = XamlFiles()
            .SelectMany(f => DynamicResourceRegex().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value)))
            .Concat(CodeFiles().SelectMany(f => SetResourceReferenceRegex().Matches(File.ReadAllText(f)).Select(m => (File: Path.GetFileName(f), Key: m.Groups[1].Value))))
            .ToList();

        Assert.NotEmpty(used);
        foreach (var palette in Palettes)
        {
            var keys = ThemeKeys(Path.Combine(Themes, palette));
            Assert.All(used, u => Assert.True(keys.Contains(u.Key), $"{u.File} uses {u.Key}, which {palette} lacks."));
        }
    }

    [Fact]
    public void Style_keys_do_not_shadow_palette_keys()
    {
        // A style named like a brush makes {DynamicResource Theme.X} resolve to the style and crash at render time.
        var styleKeys = Keys(Path.Combine(Themes, "Controls.xaml"));
        var paletteKeys = ThemeKeys(Path.Combine(Themes, "Dark.xaml"));

        Assert.Empty(styleKeys.Intersect(paletteKeys));
    }

    [Fact]
    public void App_windows_have_no_hard_coded_colours()
    {
        var offenders = XamlFiles()
            .Where(f => !f.StartsWith(Themes, StringComparison.OrdinalIgnoreCase))
            .SelectMany(f => ColoursIn(f).Where(c => c.Text != "Transparent").Select(c => $"{Path.GetFileName(f)}: {c.Text}"))
            .ToList();

        Assert.Empty(offenders);
    }

    [Fact]
    public void Dimming_keeps_pure_red_pure()
    {
        var dimmed = ThemeManager.Scale(Color.FromArgb(0x90, 0xC0, 0, 0), 0.37);

        Assert.Equal(0x90, dimmed.A);
        Assert.Equal(Math.Round(0xC0 * 0.37), dimmed.R);
        Assert.Equal(0, dimmed.G);
        Assert.Equal(0, dimmed.B);
    }

    /// <summary>Every attribute value or element text in the file that parses as a WPF colour.</summary>
    private static IEnumerable<(string Text, Color Colour)> ColoursIn(string path)
    {
        var doc = XDocument.Load(path);
        var values = doc.Descendants().SelectMany(e => e.Attributes().Select(a => a.Value))
            .Concat(doc.Descendants().Where(e => !e.HasElements).Select(e => e.Value));
        foreach (var value in values.Select(v => v.Trim()).Where(v => v.Length > 0 && !v.StartsWith('{')))
        {
            if (TryParseColour(value, out var colour))
            {
                yield return (value, colour);
            }
        }
    }

    private static bool TryParseColour(string text, out Color colour)
    {
        colour = default;
        if (!text.StartsWith('#') && typeof(Colors).GetProperty(text) is null)
        {
            return false; // only hex values and named colours, so words like "Auto" are not tried
        }

        try
        {
            colour = (Color)ColorConverter.ConvertFromString(text);
            return true;
        }
        catch (FormatException)
        {
            return false;
        }
    }

    private static HashSet<string> Keys(string path) =>
        XDocument.Load(path).Descendants().Select(e => (string?)e.Attribute(Xaml + "Key")).OfType<string>().ToHashSet();

    private static HashSet<string> ThemeKeys(string path) =>
        Keys(path).Where(k => k.StartsWith("Theme.", StringComparison.Ordinal)).ToHashSet();

    private static IEnumerable<string> XamlFiles() =>
        AppProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(Repo, "src", p), "*.xaml", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .Where(f => !Palettes.Contains(Path.GetFileName(f)));

    private static IEnumerable<string> CodeFiles() =>
        AppProjects
            .SelectMany(p => Directory.EnumerateFiles(Path.Combine(Repo, "src", p), "*.cs", SearchOption.AllDirectories))
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase));

    private static string FindRepo()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "SkyCam.slnx")))
            {
                return dir.FullName;
            }
        }

        throw new DirectoryNotFoundException("Could not find the repository root (SkyCam.slnx).");
    }

    [GeneratedRegex(@"\{DynamicResource\s+(Theme\.[A-Za-z]+)\}")]
    private static partial Regex DynamicResourceRegex();

    [GeneratedRegex(@"SetResourceReference\([^,]+,\s*""(Theme\.[A-Za-z]+)""")]
    private static partial Regex SetResourceReferenceRegex();
}
