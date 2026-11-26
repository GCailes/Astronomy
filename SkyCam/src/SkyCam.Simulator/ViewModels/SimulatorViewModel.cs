using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkyCam.Core;
using SkyCam.Presentation;
using SkyCam.Simulation;
using SkyCam.Simulation.Astronomy;
using SkyCam.Simulation.Camera;
using SkyCam.Simulation.GroundTruth;
using SkyCam.Simulation.Link;
using SkyCam.Simulation.Objects;
using SkyCam.Simulation.Scenarios;
using SkyCam.Simulator.Services;

namespace SkyCam.Simulator.ViewModels;

/// <summary>How the simulator decides what happens in the sky.</summary>
public enum SimMode
{
    /// <summary>A plain night sky; you inject objects and adjust sliders.</summary>
    Manual,

    /// <summary>A scenario's timeline runs on its own.</summary>
    Autonomous,

    /// <summary>A scenario runs and you can inject and adjust on top of it.</summary>
    Mixed,
}

/// <summary>One line of the ground-truth list.</summary>
public sealed record GroundTruthRow(string Id, string Type, string? Label, string Start, double DurationSeconds, double PeakMagnitude, double SpeedDegPerSec, int TrackPoints);

/// <summary>Start-up options from the command line.</summary>
public sealed record SimulatorOptions
{
    public string Channel { get; init; } = LinkProtocol.DefaultChannel;

    public string? Scenario { get; init; }

    public SimMode? Mode { get; init; }

    public ulong? Seed { get; init; }

    public double? Speed { get; init; }

    public bool AutoStart { get; init; }

    /// <summary>Light, Dark or NightVision for this run (the saved choice is used otherwise).</summary>
    public string? Theme { get; init; }

    /// <summary>Parses <c>--Name value</c> pairs (case-insensitive).</summary>
    public static SimulatorOptions Parse(IReadOnlyList<string> args)
    {
        var options = new SimulatorOptions();
        for (var i = 0; i + 1 < args.Count; i += 2)
        {
            var name = args[i].TrimStart('-', '/');
            var value = args[i + 1];
            options = name.ToUpperInvariant() switch
            {
                "CHANNEL" => options with { Channel = value },
                "SCENARIO" => options with { Scenario = value },
                "MODE" => options with { Mode = Enum.Parse<SimMode>(value, ignoreCase: true) },
                "SEED" => options with { Seed = ulong.Parse(value, CultureInfo.InvariantCulture) },
                "SPEED" => options with { Speed = double.Parse(value, CultureInfo.InvariantCulture) },
                "AUTOSTART" => options with { AutoStart = bool.Parse(value) },
                "THEME" => options with { Theme = value },
                _ => options,
            };
        }

        return options;
    }
}

/// <summary>
/// The Simulator's main view model: runs the scene engine, shows a preview, serves frames over the link, takes
/// manual injections and lists the ground truth.
/// </summary>
public sealed partial class SimulatorViewModel : ObservableObject, IAsyncDisposable
{
    private const int MaxGroundTruthRows = 500;
    private static readonly TimeSpan PreviewInterval = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan StatsInterval = TimeSpan.FromMilliseconds(500);

    private readonly IFileDialogService _dialogs;
    private readonly IFramePreviewRenderer _preview;
    private readonly TimeProvider _time;
    private readonly SynchronizationContext _ui;
    private readonly SimulatorLinkServer? _server;

    private SimulationEngine? _engine;
    private InProcessSimSource? _source;
    private CancellationTokenSource? _pumpCts;
    private Task? _pump;
    private SkyOptions _baseSky = new();
    private int _previewPending;
    private long _injections;
    private Task? _disposeTask;

    public SimulatorViewModel(IFileDialogService dialogs, IFramePreviewRenderer preview, TimeProvider time, SimulatorOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        _dialogs = dialogs;
        _preview = preview;
        _time = time;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        Channel = options.Channel;
        StartTimeText = DefaultStartTime(time).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture);

        Camera = new CameraProxy();
        Camera.Changed += (_, s) => Post(() => Status = $"Main app set the camera: {s}");
        try
        {
            _server = new SimulatorLinkServer(
                new SimulatorLinkServerOptions { Channel = options.Channel, MaxFrameBytes = CameraProfile.DefaultWebcam.MaxFrameBytes },
                Camera,
                () => Camera.Capabilities);
            _server.ConnectionChanged += (_, _) => Post(UpdateLinkStatus);
            _server.StreamingChanged += (_, _) => Post(UpdateLinkStatus);
            _server.Start();
            UpdateLinkStatus();
        }
        catch (IOException ex)
        {
            _server = null;
            LinkStatus = $"Link unavailable: {ex.Message} Is another Simulator serving channel '{options.Channel}'?";
        }

        if (options.Mode is { } mode)
        {
            Mode = mode;
        }

        if (options.Scenario is { } scenario)
        {
            LoadScenario(Path.GetFullPath(scenario));
            Mode = options.Mode ?? SimMode.Autonomous;
        }

        if (options.Seed is { } seed)
        {
            Seed = seed;
        }

        if (options.Speed is { } speed)
        {
            Speed = speed;
        }
    }

    public CameraProxy Camera { get; }

    public string Channel { get; }

    public IReadOnlyList<double> Speeds { get; } = [1, 2, 5, 10, 30, 60, 300, 0];

    public ObservableCollection<GroundTruthRow> GroundTruth { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualControlsEnabled), nameof(NeedsScenario))]
    public partial SimMode Mode { get; set; } = SimMode.Manual;

    [ObservableProperty]
    public partial string ScenarioPath { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ScenarioName { get; set; } = "(none)";

    [ObservableProperty]
    public partial ulong Seed { get; set; } = 1;

    /// <summary>Simulated start time (UTC) in manual mode. Scenarios bring their own.</summary>
    [ObservableProperty]
    public partial string StartTimeText { get; set; }

    [ObservableProperty]
    public partial double Speed { get; set; } = 1;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ManualControlsEnabled), nameof(CanEditSetup))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand), nameof(StopCommand), nameof(PauseResumeCommand), nameof(StepCommand), nameof(InjectCommand))]
    public partial bool IsRunning { get; set; }

    [ObservableProperty]
    public partial bool IsPaused { get; set; }

    [ObservableProperty]
    public partial double NoiseMultiplier { get; set; } = 1;

    [ObservableProperty]
    public partial double SkyBrightness { get; set; } = 1;

    [ObservableProperty]
    public partial bool PlaceByClick { get; set; }

    [ObservableProperty]
    public partial string? ArmedInjection { get; set; }

    [ObservableProperty]
    public partial string SimTime { get; set; } = "-";

    [ObservableProperty]
    public partial long FramesRendered { get; set; }

    [ObservableProperty]
    public partial double RenderFps { get; set; }

    [ObservableProperty]
    public partial string CameraSettingsText { get; set; } = "-";

    [ObservableProperty]
    public partial string LinkStatus { get; set; } = "-";

    [ObservableProperty]
    public partial string Status { get; set; } = "Stopped";

    [ObservableProperty]
    public partial ImageSource? PreviewImage { get; set; }

    /// <summary>Sliders and inject buttons work in manual and mixed modes.</summary>
    public bool ManualControlsEnabled => Mode != SimMode.Autonomous;

    public bool NeedsScenario => Mode != SimMode.Manual;

    public bool CanEditSetup => !IsRunning;

    public ValueTask DisposeAsync() => new(_disposeTask ??= DisposeCoreAsync());

    [RelayCommand]
    private void BrowseScenario()
    {
        var initial = string.IsNullOrEmpty(ScenarioPath) ? FindScenariosFolder() : Path.GetDirectoryName(ScenarioPath);
        var path = _dialogs.PickFile("Choose a scenario", "Scenarios (*.json)|*.json|All files|*.*", initial);
        if (path is not null)
        {
            LoadScenario(path);
            if (Mode == SimMode.Manual)
            {
                Mode = SimMode.Autonomous;
            }
        }
    }

    [RelayCommand(CanExecute = nameof(CanStart))]
    public async Task StartAsync()
    {
        try
        {
            SimulationEngine engine;
            DateTimeOffset? end = null;
            if (Mode == SimMode.Manual)
            {
                var start = DateTimeOffset.ParseExact(StartTimeText.Trim(), "yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal);
                engine = SimulationEngine.WithCamera(new SceneOptions { Seed = Seed }, CameraProfile.DefaultWebcam, start);
            }
            else
            {
                if (string.IsNullOrWhiteSpace(ScenarioPath))
                {
                    Status = "Load a scenario first (or choose Manual).";
                    return;
                }

                var scenario = Scenario.Load(ScenarioPath) with { Seed = Seed };
                engine = scenario.CreateEngine();
                end = scenario.ResolveTimes().End;
            }

            _baseSky = engine.Scene.Options.Sky;
            _engine = engine;
            ApplySliders();
            Camera.Attach(engine);
            engine.Scene.GroundTruthAdded += OnGroundTruthAdded;

            var source = new InProcessSimSource(
                new InProcessSimOptions { Speed = Speed, EndTimeUtc = end, ChannelCapacity = 2 },
                _time,
                engine,
                ownsEngine: true);
            _source = source;
            if (IsPaused)
            {
                source.Pause();
            }

            await source.StartAsync(CancellationToken.None).ConfigureAwait(true);
            _pumpCts = new CancellationTokenSource();
            var token = _pumpCts.Token;
            _pump = Task.Run(() => PumpAsync(source, token), CancellationToken.None);
            FramesRendered = 0;
            IsRunning = true;
            Status = Mode == SimMode.Manual
                ? $"Running a manual sky from {engine.StartUtc:yyyy-MM-dd HH:mm} UTC"
                : $"Running '{ScenarioName}' ({engine.StartUtc:yyyy-MM-dd HH:mm} → {end:HH:mm} UTC)";
        }
        catch (Exception ex)
        {
            await StopCoreAsync().ConfigureAwait(true);
            Status = $"Could not start: {ex.Message}";
        }
    }

    private bool CanStart() => !IsRunning;

    [RelayCommand(CanExecute = nameof(IsRunning))]
    public async Task StopAsync()
    {
        await StopCoreAsync().ConfigureAwait(true);
        Status = "Stopped";
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void PauseResume()
    {
        if (_source is null)
        {
            return;
        }

        if (IsPaused)
        {
            _source.Resume();
            IsPaused = false;
        }
        else
        {
            _source.Pause();
            IsPaused = true;
        }
    }

    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Step()
    {
        if (_source is null)
        {
            return;
        }

        if (!IsPaused)
        {
            _source.Pause();
            IsPaused = true;
        }

        _source.Step();
    }

    /// <summary>Injects an object of the given type, at random or (when placing by click) after a click on the preview.</summary>
    [RelayCommand(CanExecute = nameof(IsRunning))]
    private void Inject(string type)
    {
        if (PlaceByClick)
        {
            ArmedInjection = type;
            Status = $"Click the preview to place the {type}.";
            return;
        }

        InjectAt(type, null);
    }

    [RelayCommand]
    private void ClearGroundTruth() => GroundTruth.Clear();

    /// <summary>Called by the view when the preview is clicked, with the position as fractions of the image.</summary>
    public void PlaceAt(double fx, double fy)
    {
        if (!PlaceByClick || _engine is not { } engine)
        {
            return;
        }

        if (ArmedInjection is not { } type)
        {
            Status = "Choose what to inject first, then click the preview.";
            return;
        }

        var capture = engine.Capture.Current;
        var projection = engine.Scene.GetProjection(capture.Width, capture.Height);
        var x = fx * capture.Width;
        var y = fy * capture.Height;
        if (!projection.IsInsideCircle(x, y))
        {
            Status = "That point is outside the sky circle.";
            return;
        }

        InjectAt(type, projection.Unproject(x, y));
        ArmedInjection = null;
    }

    partial void OnSpeedChanged(double value)
    {
        if (_source is not null)
        {
            _source.Speed = value;
        }
    }

    partial void OnNoiseMultiplierChanged(double value) => ApplySliders();

    partial void OnSkyBrightnessChanged(double value) => ApplySliders();

    private static DateTimeOffset DefaultStartTime(TimeProvider time)
    {
        // Tonight at 23:00 local time, expressed in UTC.
        var local = time.GetLocalNow();
        var tonight = new DateTimeOffset(local.Year, local.Month, local.Day, 23, 0, 0, local.Offset);
        return tonight.ToUniversalTime();
    }

    private static string? FindScenariosFolder()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir.FullName, "scenarios");
            if (Directory.Exists(candidate))
            {
                return candidate;
            }

            dir = dir.Parent;
        }

        return null;
    }

    private void LoadScenario(string path)
    {
        try
        {
            var scenario = Scenario.Load(path);
            var (start, end) = scenario.ResolveTimes();
            ScenarioPath = path;
            ScenarioName = scenario.Name;
            Seed = scenario.Seed;
            Status = $"Loaded '{scenario.Name}': {start:yyyy-MM-dd HH:mm} → {end:yyyy-MM-dd HH:mm} UTC, seed {scenario.Seed}";
        }
        catch (Exception ex)
        {
            Status = $"Could not load the scenario: {ex.Message}";
        }
    }

    private void InjectAt(string type, Vec3? at)
    {
        if (_engine is not { } engine)
        {
            Status = "Start the simulation first.";
            return;
        }

        var random = new SimRandom(SimRandom.Mix(Seed, 0x1A7EC7UL + (ulong)Interlocked.Increment(ref _injections)));
        var start = engine.SimTimeUtc;
        var minAltitude = 90 - (engine.Scene.Options.Optics.FieldOfViewDeg / 2);
        SimObject obj = type switch
        {
            SimObjectTypes.Fireball => SimObjectFactory.Fireball(random, start, at, label: "manual"),
            SimObjectTypes.Aircraft => SimObjectFactory.Aircraft(random, start, minAltitude, at, "manual"),
            SimObjectTypes.Satellite => SimObjectFactory.Satellite(random, start, minAltitude, at, "manual"),
            _ => SimObjectFactory.Meteor(random, start, new MeteorSpec { BrightestMagnitude = -3, FaintestMagnitude = 1.5 }, at, label: "manual"),
        };

        var record = engine.Inject(obj);
        Status = $"Injected {record.Id} (peak magnitude {record.PeakMagnitude:0.0})";
    }

    private void ApplySliders()
    {
        if (_engine is not { } engine || Mode == SimMode.Autonomous)
        {
            return;
        }

        var options = engine.Scene.Options;
        engine.Scene.Options = options with
        {
            Sky = _baseSky with { BrightnessMultiplier = _baseSky.BrightnessMultiplier * SkyBrightness },
            Sensor = options.Sensor with { NoiseMultiplier = NoiseMultiplier },
        };
    }

    private void OnGroundTruthAdded(object? sender, GroundTruthRecord record)
    {
        _server?.PublishGroundTruth(record);
        var row = new GroundTruthRow(
            record.Id,
            record.Type,
            record.Label,
            record.StartUtc.ToString("HH:mm:ss.f", CultureInfo.InvariantCulture),
            Math.Round((record.EndUtc - record.StartUtc).TotalSeconds, 2),
            record.PeakMagnitude,
            record.Parameters?.GetValueOrDefault("angularSpeedDegPerSec") ?? 0,
            record.Track.Count);
        Post(() =>
        {
            GroundTruth.Insert(0, row);
            while (GroundTruth.Count > MaxGroundTruthRows)
            {
                GroundTruth.RemoveAt(GroundTruth.Count - 1);
            }
        });
    }

    /// <summary>Worker thread: sends every frame over the link, previews a few, and disposes them all.</summary>
    private async Task PumpAsync(InProcessSimSource source, CancellationToken ct)
    {
        long frames = 0;
        long lastPreview = 0;
        long lastStats = 0;
        var arrivals = new Queue<long>();
        string? endMessage = null;
        try
        {
            await foreach (var frame in source.Frames.ReadAllAsync(ct).ConfigureAwait(false))
            {
                using (frame)
                {
                    _server?.PublishFrame(frame);
                    frames++;
                    var now = _time.GetTimestamp();
                    arrivals.Enqueue(now);
                    while (arrivals.Count > 1 && _time.GetElapsedTime(arrivals.Peek(), now) > TimeSpan.FromSeconds(2))
                    {
                        arrivals.Dequeue();
                    }

                    if ((lastPreview == 0 || _time.GetElapsedTime(lastPreview, now) >= PreviewInterval)
                        && Interlocked.CompareExchange(ref _previewPending, 1, 0) == 0)
                    {
                        lastPreview = now;
                        var prepared = _preview.Prepare(frame.Image);
                        Post(() => ShowPreview(prepared));
                    }

                    if (lastStats == 0 || _time.GetElapsedTime(lastStats, now) >= StatsInterval)
                    {
                        lastStats = now;
                        var fps = arrivals.Count > 1 ? (arrivals.Count - 1) / _time.GetElapsedTime(arrivals.Peek(), now).TotalSeconds : 0;
                        var stamp = frame.TimestampUtc.ToString("yyyy-MM-dd HH:mm:ss 'UTC'", CultureInfo.InvariantCulture);
                        var settings = frame.Settings.ToString();
                        var count = frames;
                        Post(() =>
                        {
                            SimTime = stamp;
                            FramesRendered = count;
                            RenderFps = double.IsFinite(fps) ? Math.Round(fps, 1) : 0;
                            CameraSettingsText = settings;
                            UpdateLinkStatus();
                        });
                    }
                }
            }

            endMessage = ct.IsCancellationRequested ? null : "Scenario finished";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            endMessage = $"Simulation error: {ex.Message}";
        }

        if (endMessage is not null)
        {
            Post(() => _ = OnRunEndedAsync(endMessage));
        }
    }

    private async Task OnRunEndedAsync(string message)
    {
        if (_disposeTask is not null)
        {
            return;
        }

        await StopCoreAsync().ConfigureAwait(true);
        Status = message;
    }

    private void ShowPreview(OpenCvSharp.Mat prepared)
    {
        try
        {
            PreviewImage = _preview.Render(prepared);
        }
        finally
        {
            prepared.Dispose();
            Volatile.Write(ref _previewPending, 0);
        }
    }

    private void UpdateLinkStatus()
    {
        if (_server is null)
        {
            return;
        }

        LinkStatus = !_server.IsClientConnected
            ? $"Waiting for SkyCam (channel '{Channel}')"
            : !_server.IsStreaming
                ? "SkyCam connected, not streaming"
                : $"Streaming to SkyCam: {_server.FramesSent} sent, {_server.FramesDropped} dropped";
    }

    private async Task StopCoreAsync()
    {
        var source = _source;
        _source = null;
        if (_pumpCts is not null)
        {
            await _pumpCts.CancelAsync().ConfigureAwait(true);
        }

        if (source is not null)
        {
            await source.StopAsync().ConfigureAwait(true);
        }

        if (_pump is not null)
        {
            await _pump.ConfigureAwait(true);
        }

        _pumpCts?.Dispose();
        _pumpCts = null;
        _pump = null;
        Camera.Attach(null);
        if (_engine is not null)
        {
            _engine.Scene.GroundTruthAdded -= OnGroundTruthAdded;
            _engine = null;
        }

        if (source is not null)
        {
            await source.DisposeAsync().ConfigureAwait(true);
        }

        ArmedInjection = null;
        IsPaused = false;
        IsRunning = false;
    }

    private async Task DisposeCoreAsync()
    {
        await StopCoreAsync().ConfigureAwait(true);
        if (_server is not null)
        {
            await _server.DisposeAsync().ConfigureAwait(true);
        }
    }

    private void Post(Action action) => _ui.Post(_ => action(), null);
}
