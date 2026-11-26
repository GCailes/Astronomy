using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace SkyCam.Presentation.Theming;

/// <summary>A theme as listed in the theme selector.</summary>
public sealed record ThemeChoice(AppTheme Value, string Name);

/// <summary>
/// Switches the SkyCam apps between Light, Dark and Night vision while they run.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Initialize"/> merges two dictionaries into the application's resources: the palette for the current
/// theme (Themes/Light.xaml, Dark.xaml or NightVision.xaml: the Theme.* brushes) and Themes/Controls.xaml (implicit
/// styles that use those brushes through DynamicResource). Switching theme replaces only the palette, so everything
/// restyles at once without a restart. In Night vision the palette's colours are also scaled by
/// <see cref="UiBrightness"/>, which keeps them pure red.
/// </para>
/// <para>
/// <see cref="Attach"/> themes a window: background, text, the title bar (DWM colours in Dark; in Night vision a
/// WPF-drawn caption, because the OS draws its caption buttons white) and the Ctrl+Shift+N / Ctrl+Shift+D hotkeys.
/// The preview image follows through <see cref="ImageDisplay"/>.
/// </para>
/// <para>The choice is shared by all three apps (<see cref="ThemeSettings"/>). Use from the UI thread only.</para>
/// </remarks>
public sealed class ThemeManager : INotifyPropertyChanged
{
    private const string PaletteBase = "pack://application:,,,/SkyCam.Presentation;component/Themes/";

    private readonly Dictionary<AppTheme, ResourceDictionary> _palettes = [];
    private readonly ConditionalWeakTable<Window, NightCaption> _captions = [];
    private Application? _app;
    private ResourceDictionary? _palette;
    private string? _settingsPath;
    private ThemeSettings _saved = new();
    private bool _brightnessChanged;
    private AppTheme _theme = AppTheme.Dark;
    private AppTheme _dayTheme = AppTheme.Dark;
    private double _uiBrightness = 1.0;
    private double _imageBrightness = 1.0;
    private BitmapSource? _nightIcon;

    private ThemeManager()
    {
    }

    public static ThemeManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the theme or a brightness changed and the new palette is in place.</summary>
    public event EventHandler? ThemeChanged;

    public IReadOnlyList<ThemeChoice> Choices { get; } =
    [
        new(AppTheme.Light, "Light"),
        new(AppTheme.Dark, "Dark"),
        new(AppTheme.NightVision, "Night vision"),
    ];

    /// <summary>The current theme; setting it restyles every window and is remembered for next time.</summary>
    public AppTheme Theme
    {
        get => _theme;
        set
        {
            if (value == _theme)
            {
                return;
            }

            SetTheme(value);
            _saved = _saved with { Theme = value };
            Save();
        }
    }

    public bool IsNightVision => _theme == AppTheme.NightVision;

    /// <summary>Night vision: brightness of the controls and text (0.2 to 1).</summary>
    public double UiBrightness
    {
        get => _uiBrightness;
        set
        {
            value = Math.Clamp(value, ThemeSettings.MinUiBrightness, 1.0);
            if (value.Equals(_uiBrightness))
            {
                return;
            }

            _uiBrightness = value;
            _saved = _saved with { UiBrightness = value };
            _brightnessChanged = true;
            OnPropertyChanged(nameof(UiBrightness));
            if (IsNightVision)
            {
                ApplyPalette();
                ApplyToWindows();
            }

            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>Night vision: brightness of the sky image (0.05 to 1).</summary>
    public double ImageBrightness
    {
        get => _imageBrightness;
        set
        {
            value = Math.Clamp(value, ThemeSettings.MinImageBrightness, 1.0);
            if (value.Equals(_imageBrightness))
            {
                return;
            }

            _imageBrightness = value;
            _saved = _saved with { ImageBrightness = value };
            _brightnessChanged = true;
            OnPropertyChanged(nameof(ImageBrightness));
            ApplyImageDisplay();
            ThemeChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Loads the saved theme (default Dark), applies <paramref name="themeOverride"/> from the command line for this
    /// run only (not saved), and installs the theme dictionaries. Call before the first window is created.
    /// </summary>
    public void Initialize(Application app, string? themeOverride = null, string? settingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        _app = app;
        _settingsPath = settingsPath;
        _saved = ThemeSettings.Load(settingsPath);
        _theme = _saved.Theme;
        _uiBrightness = _saved.UiBrightness;
        _imageBrightness = _saved.ImageBrightness;
        if (!string.IsNullOrWhiteSpace(themeOverride))
        {
            if (ThemeSettings.TryParseTheme(themeOverride, out var forced))
            {
                _theme = forced;
            }
            else
            {
                Trace.TraceWarning($"Unknown theme '{themeOverride}'; use Light, Dark or NightVision.");
            }
        }

        _dayTheme = _theme == AppTheme.NightVision ? (_saved.Theme == AppTheme.NightVision ? AppTheme.Dark : _saved.Theme) : _theme;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(PaletteBase + "Controls.xaml") });
        ApplyPalette();
        ApplyImageDisplay();
        app.Exit += (_, _) =>
        {
            if (_brightnessChanged)
            {
                Save();
            }
        };
    }

    /// <summary>Night vision on, or back to the previous theme (Ctrl+Shift+N).</summary>
    public void ToggleNightVision() => Theme = IsNightVision ? _dayTheme : AppTheme.NightVision;

    /// <summary>Dark, or Light if already Dark (Ctrl+Shift+D).</summary>
    public void ToggleDark() => Theme = _theme == AppTheme.Dark ? AppTheme.Light : AppTheme.Dark;

    /// <summary>
    /// Themes <paramref name="window"/>: background, text colour and rendering, title bar, and the theme hotkeys.
    /// Call once, after InitializeComponent.
    /// </summary>
    public void Attach(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);
        window.SetResourceReference(Control.BackgroundProperty, "Theme.WindowBackground");
        window.SetResourceReference(Control.ForegroundProperty, "Theme.Text");
        window.SetResourceReference(TextOptions.TextRenderingModeProperty, "Theme.TextRenderingMode");
        window.InputBindings.Add(new KeyBinding(new DelegateCommand(ToggleNightVision), Key.N, ModifierKeys.Control | ModifierKeys.Shift));
        window.InputBindings.Add(new KeyBinding(new DelegateCommand(ToggleDark), Key.D, ModifierKeys.Control | ModifierKeys.Shift));
        _captions.Add(window, NightCaption.Install(window));
        window.SourceInitialized += (_, _) => ApplyToWindow(window);
        ApplyToWindow(window);
    }

    private void SetTheme(AppTheme value)
    {
        if (value != AppTheme.NightVision)
        {
            _dayTheme = value;
        }

        _theme = value;
        ApplyPalette();
        ApplyImageDisplay();
        ApplyToWindows();
        OnPropertyChanged(nameof(Theme));
        OnPropertyChanged(nameof(IsNightVision));
        ThemeChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ApplyPalette()
    {
        if (_app is null)
        {
            return;
        }

        var palette = LoadPalette(_theme);
        if (_theme == AppTheme.NightVision && _uiBrightness < 1.0)
        {
            palette = Dimmed(palette, _uiBrightness);
        }

        var merged = _app.Resources.MergedDictionaries;
        var index = _palette is null ? -1 : merged.IndexOf(_palette);
        if (index >= 0)
        {
            merged[index] = palette;
        }
        else
        {
            merged.Insert(0, palette);
        }

        _palette = palette;
    }

    private ResourceDictionary LoadPalette(AppTheme theme)
    {
        if (!_palettes.TryGetValue(theme, out var palette))
        {
            var name = theme switch
            {
                AppTheme.Light => "Light.xaml",
                AppTheme.NightVision => "NightVision.xaml",
                _ => "Dark.xaml",
            };
            palette = new ResourceDictionary { Source = new Uri(PaletteBase + name) };
            _palettes[theme] = palette;
        }

        return palette;
    }

    /// <summary>A copy of <paramref name="palette"/> with every brush's colour scaled (alpha kept).</summary>
    private static ResourceDictionary Dimmed(ResourceDictionary palette, double factor)
    {
        var dimmed = new ResourceDictionary();
        foreach (DictionaryEntry entry in palette)
        {
            dimmed[entry.Key] = entry.Value is SolidColorBrush brush ? Freeze(new SolidColorBrush(Scale(brush.Color, factor))) : entry.Value;
        }

        return dimmed;
    }

    /// <summary>Scales a colour's R, G and B by <paramref name="factor"/> (so a pure red stays pure red).</summary>
    public static Color Scale(Color color, double factor) => Color.FromArgb(
        color.A,
        (byte)Math.Round(color.R * factor),
        (byte)Math.Round(color.G * factor),
        (byte)Math.Round(color.B * factor));

    private void ApplyImageDisplay() =>
        ImageDisplay.Set(IsNightVision ? ImageTint.Red : ImageTint.Natural, IsNightVision ? _imageBrightness : 1.0);

    private void ApplyToWindows()
    {
        if (_app is null)
        {
            return;
        }

        foreach (Window window in _app.Windows)
        {
            ApplyToWindow(window);
        }
    }

    private void ApplyToWindow(Window window)
    {
        window.Icon = IsNightVision ? NightIcon() : null;
        if (_captions.TryGetValue(window, out var caption))
        {
            caption.Activate(IsNightVision);
        }

        TitleBar.Apply(window, _theme, BrushColor(window, "Theme.WindowBackground"), BrushColor(window, "Theme.Text"), BrushColor(window, "Theme.PanelBorder"));
    }

    private static Color BrushColor(FrameworkElement element, string key) =>
        element.TryFindResource(key) is SolidColorBrush brush ? brush.Color : Colors.Black;

    /// <summary>
    /// The default window icon is in colour; in night vision the title bar and taskbar show a red ring instead.
    /// </summary>
    private BitmapSource NightIcon()
    {
        if (_nightIcon is not null)
        {
            return _nightIcon;
        }

        const int size = 32;
        var pixels = new byte[size * size * 4];
        for (var y = 0; y < size; y++)
        {
            for (var x = 0; x < size; x++)
            {
                var r = Math.Sqrt(Math.Pow(x - 15.5, 2) + Math.Pow(y - 15.5, 2));
                var coverage = Math.Clamp(3.0 - Math.Abs(r - 11.0), 0, 1) + (r < 3.5 ? 1 : 0);
                var i = ((y * size) + x) * 4;
                pixels[i + 2] = 0xC0; // red, premultiplied below
                pixels[i + 3] = (byte)(Math.Clamp(coverage, 0, 1) * 255);
                pixels[i + 2] = (byte)(pixels[i + 2] * pixels[i + 3] / 255);
            }
        }

        var icon = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
        icon.Freeze();
        _nightIcon = icon;
        return icon;
    }

    private void Save() => _saved.Save(_settingsPath);

    private static SolidColorBrush Freeze(SolidColorBrush brush)
    {
        brush.Freeze();
        return brush;
    }

    private void OnPropertyChanged(string name) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));

    private sealed class DelegateCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => execute();
    }
}
