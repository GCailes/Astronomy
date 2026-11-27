using System.Collections;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace SkyCam.Presentation.Theming;

/// <summary>
/// Switches the SkyCam apps between the themes in <see cref="ThemeRegistry"/> (Light, Dark, Night vision and any
/// added) while they run.
/// </summary>
/// <remarks>
/// <para>
/// <see cref="Initialize"/> merges two dictionaries into the application's resources: the palette for the current
/// theme (<see cref="AppTheme.Palette"/>, such as Themes/Dark.xaml: the Theme.* brushes) and Themes/Controls.xaml (implicit
/// styles that use those brushes through DynamicResource). Switching theme replaces only the palette, so everything
/// restyles at once without a restart. In Night vision the palette's colours are also scaled by
/// <see cref="UiBrightness"/>, which keeps them pure red.
/// </para>
/// <para>
/// <see cref="Attach"/> themes a window: background, text, the title bar (DWM colours in Dark; in Night vision a
/// WPF-drawn caption, because the OS draws its caption buttons white) and the Ctrl+Shift+N / Ctrl+Shift+D hotkeys.
/// The preview image follows through <see cref="ImageDisplay"/>.
/// </para>
/// <para>
/// The choice is shared by all the apps (<see cref="ThemeSettings"/>) and followed while they run: switching theme in
/// one open SkyCam app switches the others too (each watches the settings file). Use from the UI thread only.
/// </para>
/// </remarks>
public sealed class ThemeManager : INotifyPropertyChanged
{
    private const string ControlsUri = "pack://application:,,,/SkyCam.Presentation;component/Themes/Controls.xaml";

    private readonly Dictionary<AppTheme, ResourceDictionary> _palettes = [];
    private readonly ConditionalWeakTable<Window, NightCaption> _captions = [];
    private Application? _app;
    private ResourceDictionary? _palette;
    private string? _settingsPath;
    private ThemeSettings _saved = new();
    private bool _brightnessChanged;
    private AppTheme _theme = ThemeRegistry.Default;
    private AppTheme _dayTheme = ThemeRegistry.Default;
    private double _uiBrightness = 1.0;
    private double _imageBrightness = 1.0;
    private BitmapSource? _nightIcon;
    private FileSystemWatcher? _watcher;
    private DispatcherTimer? _reload;
    private DispatcherTimer? _poll;

    private ThemeManager()
    {
    }

    public static ThemeManager Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>Raised after the theme or a brightness changed and the new palette is in place.</summary>
    public event EventHandler? ThemeChanged;

    /// <summary>The themes offered in the drop-down (<see cref="ThemeRegistry.All"/>).</summary>
    public IReadOnlyList<AppTheme> Choices => ThemeRegistry.All;

    /// <summary>The current theme; setting it restyles every window and is remembered for next time.</summary>
    public AppTheme Theme
    {
        get => _theme;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            if (value == _theme)
            {
                return;
            }

            SetTheme(value);
            _saved = _saved with { Theme = value };
            Save();
        }
    }

    public bool IsNightVision => _theme.IsNightVision;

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
                Trace.TraceWarning($"Unknown theme '{themeOverride}'; use one of {string.Join(", ", ThemeRegistry.All.Select(t => t.Id))}.");
            }
        }

        _dayTheme = _theme.IsNightVision ? (_saved.Theme.IsNightVision ? ThemeRegistry.Default : _saved.Theme) : _theme;
        app.Resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri(ControlsUri) });
        ApplyPalette();
        ApplyImageDisplay();
        FollowSharedChanges(app);
        app.Exit += (_, _) =>
        {
            _watcher?.Dispose();
            _watcher = null;
            _poll?.Stop();
            if (_brightnessChanged)
            {
                Save();
            }
        };
    }

    /// <summary>
    /// Watches the shared settings file, so a theme chosen in another SkyCam app is applied here too. Brightness is
    /// saved only when an app exits, so only the theme itself is followed.
    /// </summary>
    private void FollowSharedChanges(Application app)
    {
        var path = Path.GetFullPath(_settingsPath ?? ThemeSettings.DefaultPath);
        try
        {
            var folder = Path.GetDirectoryName(path)!;
            Directory.CreateDirectory(folder);
            _reload = new DispatcherTimer(TimeSpan.FromMilliseconds(250), DispatcherPriority.Background, (_, _) => ReloadShared(path), app.Dispatcher);
            _reload.Stop();
            _watcher = new FileSystemWatcher(folder, Path.GetFileName(path))
            {
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size | NotifyFilters.CreationTime,
            };
            void Changed(object sender, FileSystemEventArgs e) => app.Dispatcher.BeginInvoke(RestartReload);
            _watcher.Changed += Changed;
            _watcher.Created += Changed;
            _watcher.Renamed += Changed;
            _watcher.EnableRaisingEvents = true;

            // Backstop: change notifications were seen to go missing for this file now and then, so also look at its
            // time stamp every couple of seconds (one cheap metadata read).
            var lastWrite = File.GetLastWriteTimeUtc(path);
            _poll = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background, (_, _) =>
            {
                var now = File.GetLastWriteTimeUtc(path);
                if (now != lastWrite)
                {
                    lastWrite = now;
                    RestartReload();
                }
            }, app.Dispatcher);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException)
        {
            Trace.TraceWarning($"Not following theme changes from other SkyCam apps: {ex.Message}");
            _watcher?.Dispose();
            _watcher = null;
        }
    }

    // Writes come in bursts, and a read can catch a half-written file: wait for a quiet moment, then read once.
    private void RestartReload()
    {
        _reload?.Stop();
        _reload?.Start();
    }

    private void ReloadShared(string path)
    {
        _reload?.Stop();
        if (!ThemeSettings.TryLoad(path, out var shared) || shared.Theme == _saved.Theme)
        {
            return; // half-written (another event follows), our own save, or only a brightness changed
        }

        _saved = _saved with { Theme = shared.Theme };
        if (shared.Theme != _theme)
        {
            SetTheme(shared.Theme);
        }
    }

    /// <summary>Night vision on, or back to the previous theme (Ctrl+Shift+N).</summary>
    public void ToggleNightVision() =>
        Theme = IsNightVision ? _dayTheme : ThemeRegistry.All.FirstOrDefault(t => t.IsNightVision) ?? _theme;

    /// <summary>Dark, or Light if already Dark (Ctrl+Shift+D).</summary>
    public void ToggleDark() => Theme = _theme == ThemeRegistry.Dark ? ThemeRegistry.Light : ThemeRegistry.Dark;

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
        if (!value.IsNightVision)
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
        if (_theme.IsNightVision && _uiBrightness < 1.0)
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
            palette = new ResourceDictionary { Source = theme.Palette };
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
