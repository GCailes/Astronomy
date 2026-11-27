using System.Text.Json;
using System.Text.Json.Serialization;

namespace SkyCam.Presentation.Theming;

/// <summary>
/// One look of the SkyCam apps: a palette file (the Theme.* brushes) plus a few facts the theme manager needs.
/// </summary>
/// <remarks>
/// <para>
/// To add a theme: copy a palette in <c>Themes/</c> (every palette defines the same Theme.* keys; a unit test checks
/// that), change its colours, and add one line to <see cref="ThemeRegistry"/>'s built-in list. Another assembly can
/// instead call <see cref="ThemeRegistry.Register"/> with its own palette before <see cref="ThemeManager.Initialize"/>.
/// The controls, dialogs, theme drop-down, saved setting and <c>--Theme</c> option pick it up with no other change.
/// </para>
/// <para>Instances are compared by reference; get them from <see cref="ThemeRegistry"/> or the static properties.</para>
/// </remarks>
[JsonConverter(typeof(AppThemeJsonConverter))]
public sealed class AppTheme
{
    /// <param name="id">Stable name, saved in the settings file and accepted by <c>--Theme</c> (letters and digits).</param>
    /// <param name="name">Shown in the theme drop-down.</param>
    /// <param name="palette">The palette ResourceDictionary, as a pack URI.</param>
    /// <param name="isDark">Dark title bars (Windows dark mode) and coloured window borders.</param>
    /// <param name="isNightVision">
    /// Keeps dark adaptation: Ctrl+Shift+N switches to it, the UI-brightness slider dims it, the sky image is tinted
    /// red, text uses grey-scale anti-aliasing (the palette says so), and the title bar is drawn by WPF so no white
    /// caption buttons show. Its palette must be red only.
    /// </param>
    /// <param name="aliases">Other names accepted on the command line, such as "Night" or "Red".</param>
    public AppTheme(string id, string name, Uri palette, bool isDark, bool isNightVision = false, params string[] aliases)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentNullException.ThrowIfNull(palette);
        Id = id;
        Name = name;
        Palette = palette;
        IsDark = isDark || isNightVision;
        IsNightVision = isNightVision;
        Aliases = aliases ?? [];
    }

    /// <summary>Stock Windows-like light look.</summary>
    public static AppTheme Light => ThemeRegistry.Light;

    /// <summary>Neutral dark greys, light text, one accent; the sky image keeps its colours. The default.</summary>
    public static AppTheme Dark => ThemeRegistry.Dark;

    /// <summary>Red on black only (image included), to keep the observer's dark adaptation.</summary>
    public static AppTheme NightVision => ThemeRegistry.NightVision;

    public string Id { get; }

    public string Name { get; }

    public Uri Palette { get; }

    public bool IsDark { get; }

    public bool IsNightVision { get; }

    public IReadOnlyList<string> Aliases { get; }

    public override string ToString() => Id;
}

/// <summary>
/// The themes the apps offer, in drop-down order. Built in: Light, Dark and Night vision.
/// </summary>
public static class ThemeRegistry
{
    private const string PaletteBase = "pack://application:,,,/SkyCam.Presentation;component/Themes/";

    private static readonly List<AppTheme> Themes = [];

    static ThemeRegistry()
    {
        // Registers the pack:// scheme, which otherwise exists only once a WPF Application is running (not in tests).
        _ = System.IO.Packaging.PackUriHelper.UriSchemePack;

        // One line per built-in theme: id, name, palette file, dark?, night vision?, extra command-line names.
        Light = Add(new AppTheme("Light", "Light", Palette("Light.xaml"), isDark: false));
        Dark = Add(new AppTheme("Dark", "Dark", Palette("Dark.xaml"), isDark: true));
        NightVision = Add(new AppTheme("NightVision", "Night vision", Palette("NightVision.xaml"), isDark: true, isNightVision: true, "Night", "Red"));
    }

    public static AppTheme Light { get; }

    public static AppTheme Dark { get; }

    public static AppTheme NightVision { get; }

    /// <summary>The theme used when none is saved or the saved one is unknown.</summary>
    public static AppTheme Default => Dark;

    /// <summary>Every theme, in the order the drop-down lists them.</summary>
    public static IReadOnlyList<AppTheme> All => Themes;

    /// <summary>
    /// Adds a theme (or replaces one with the same id). Call before <see cref="ThemeManager.Initialize"/> so the
    /// drop-down and the saved setting see it. Throws if a name or alias is already taken by another theme.
    /// </summary>
    public static AppTheme Register(AppTheme theme)
    {
        ArgumentNullException.ThrowIfNull(theme);
        var existing = Themes.FindIndex(t => Same(t.Id, theme.Id));
        foreach (var name in Names(theme))
        {
            if (Themes.Where((t, i) => i != existing).Any(t => Names(t).Any(n => Same(n, name))))
            {
                throw new ArgumentException($"The theme name '{name}' is already used by another theme.", nameof(theme));
            }
        }

        if (existing >= 0)
        {
            Themes[existing] = theme;
        }
        else
        {
            Themes.Add(theme);
        }

        return theme;
    }

    /// <summary>Finds a theme by id, display name or alias; any case, spaces and hyphens ignored.</summary>
    public static bool TryFind(string? text, out AppTheme theme)
    {
        var key = Normalize(text);
        theme = Themes.FirstOrDefault(t => key.Length > 0 && Names(t).Any(n => Normalize(n) == key))!;
        return theme is not null;
    }

    /// <summary>The theme for <paramref name="id"/>, or <see cref="Default"/> if there is none.</summary>
    public static AppTheme FindOrDefault(string? id) => TryFind(id, out var theme) ? theme : Default;

    /// <summary>A pack URI for a palette file in this assembly's Themes folder.</summary>
    public static Uri Palette(string fileName) => new(PaletteBase + fileName);

    private static AppTheme Add(AppTheme theme)
    {
        Themes.Add(theme);
        return theme;
    }

    private static IEnumerable<string> Names(AppTheme theme) => [theme.Id, theme.Name, .. theme.Aliases];

    private static bool Same(string a, string b) => Normalize(a) == Normalize(b);

    private static string Normalize(string? text) =>
        (text ?? string.Empty).Replace("-", string.Empty, StringComparison.Ordinal).Replace(" ", string.Empty, StringComparison.Ordinal).Trim().ToUpperInvariant();
}

/// <summary>Saves a theme by its id ("NightVision"), as the settings file always has.</summary>
internal sealed class AppThemeJsonConverter : JsonConverter<AppTheme>
{
    public override AppTheme Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
        ThemeRegistry.FindOrDefault(reader.TokenType == JsonTokenType.String ? reader.GetString() : null);

    public override void Write(Utf8JsonWriter writer, AppTheme value, JsonSerializerOptions options) => writer.WriteStringValue(value.Id);
}
