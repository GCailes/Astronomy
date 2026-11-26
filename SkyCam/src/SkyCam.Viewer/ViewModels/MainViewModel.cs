using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Windows.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using OpenCvSharp;
using SkyCam.Core.Recording;
using SkyCam.Core.Recordings;
using SkyCam.Core.Storage;
using SkyCam.Presentation;
using SkyCam.Viewer.Controls;
using SkyCam.Viewer.Services;

namespace SkyCam.Viewer.ViewModels;

/// <summary>A playback speed; a null factor means "as fast as frames can be decoded".</summary>
public sealed record SpeedOption(string Label, double? Factor)
{
    public override string ToString() => Label;
}

/// <summary>
/// Browses recordings under a root, plays a session back (play/pause, speed, step, scrub), follows a session live
/// while the recorder writes it, builds max-pixel composites and exports frames. Never opens a camera.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IDisposable
{
    private static readonly object CompositeTag = new();
    private static readonly TimeSpan SettleDelay = TimeSpan.FromMilliseconds(250);

    private readonly IShellService _shell;
    private readonly FrameDecoder _decoder;
    private readonly FramePreviewRenderer _compositeRenderer = new() { MaxWidth = 1920 };
    private readonly DispatcherTimer _playTimer;
    private readonly DispatcherTimer _settleTimer;
    private readonly DispatcherTimer _followTimer;
    private readonly Stopwatch _clock = Stopwatch.StartNew();
    private readonly SynchronizationContext _ui;

    private FrameIndex _index = FrameIndex.Empty;
    private DateTimeOffset _playhead;
    private TimeSpan _lastTick;
    private int _requestedIndex = -1;
    private int _shownIndex = -1;
    private int _shownReduction = 1;
    private bool _suppressSeek;
    private CancellationTokenSource? _openCts;
    private SessionTail? _tail;
    private bool _polling;
    private int _followTicks;
    private bool _disposed;

    public MainViewModel(IShellService shell, ViewerSettings settings)
    {
        _shell = shell;
        _ui = SynchronizationContext.Current ?? new SynchronizationContext();
        Presenter = new ThrottledImagePresenter(new FramePreviewRenderer(), _ui);
        Presenter.Presented += OnPresented;
        Presenter.Failed += (_, ex) => Status = $"Display error: {ex.Message}";
        _decoder = new FrameDecoder(
            (image, frame) => Presenter.Present(image, frame),
            (index, entry, message) => _ui.Post(_ => Status = $"Frame {index + 1} ({entry.FileName}): {message}", null));

        Root = settings.Root;
        Output = settings.Output;
        SelectedSpeed = Speeds.FirstOrDefault(s => s.Label == settings.Speed) ?? Speeds[0];

        _playTimer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(20) };
        _playTimer.Tick += (_, _) => OnPlayTick();
        _settleTimer = new DispatcherTimer { Interval = SettleDelay };
        _settleTimer.Tick += (_, _) => OnSettled();
        _followTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _followTimer.Tick += async (_, _) => await OnFollowTickAsync();
    }

    public ThrottledImagePresenter Presenter { get; }

    public IReadOnlyList<SpeedOption> Speeds { get; } =
    [
        new("1×", 1), new("2×", 2), new("5×", 5), new("10×", 10), new("30×", 30), new("60×", 60),
        new("120×", 120), new("300×", 300), new("600×", 600), new("Max", null),
    ];

    public ObservableCollection<NightNode> Nights { get; } = [];

    [ObservableProperty]
    public partial string Root { get; set; }

    [ObservableProperty]
    public partial string Output { get; set; }

    [ObservableProperty]
    public partial string Status { get; set; } = "Choose a recordings folder.";

    [ObservableProperty]
    public partial bool IsScanning { get; set; }

    [ObservableProperty]
    public partial bool IsLoading { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSession))]
    public partial RecordingSession? Session { get; set; }

    public bool HasSession => Session is not null && FrameCount > 0;

    [ObservableProperty]
    public partial string SessionTitle { get; set; } = "No session open";

    [ObservableProperty]
    public partial string SessionSummary { get; set; } = string.Empty;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSession))]
    public partial int FrameCount { get; set; }

    [ObservableProperty]
    public partial double DurationSeconds { get; set; }

    [ObservableProperty]
    public partial double PositionSeconds { get; set; }

    [ObservableProperty]
    public partial string PositionText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial IReadOnlyList<TimelineSpan> TimelineGaps { get; set; } = [];

    [ObservableProperty]
    public partial bool IsPlaying { get; set; }

    [ObservableProperty]
    public partial SpeedOption SelectedSpeed { get; set; }

    [ObservableProperty]
    public partial int OriginalWidth { get; set; }

    // Frame info panel.
    [ObservableProperty]
    public partial string FrameNumberText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FileName { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TimeLocal { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string TimeUtc { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string FrameBytes { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string ExposureText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GainText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string MeanText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StdDevText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string StatsNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string IntervalText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial string GapNote { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool ShowingComposite { get; set; }

    // Follow live.
    [ObservableProperty]
    public partial bool IsFollowing { get; set; }

    [ObservableProperty]
    public partial bool StickToLatest { get; set; }

    [ObservableProperty]
    public partial string FollowStatus { get; set; } = string.Empty;

    // Composite.
    [ObservableProperty]
    public partial double CompositeStartSeconds { get; set; }

    [ObservableProperty]
    public partial double CompositeEndSeconds { get; set; }

    [ObservableProperty]
    public partial string CompositeRangeText { get; set; } = string.Empty;

    [ObservableProperty]
    public partial bool IsCompositing { get; set; }

    [ObservableProperty]
    public partial double CompositeProgress { get; set; }

    [ObservableProperty]
    public partial string LastSavedPath { get; set; } = string.Empty;

    /// <summary>Applies the command line, then scans the root. Called once the window is up.</summary>
    public async Task InitializeAsync(ViewerOptions options)
    {
        if (options.Output is { } output)
        {
            Output = output;
        }

        if (options.Root is { } root)
        {
            Root = root;
        }

        RecordingSession? toOpen = null;
        if (options.Session is { } sessionPath)
        {
            toOpen = await Task.Run(() => RecordingIndex.OpenPath(sessionPath));
            if (toOpen is null)
            {
                Status = $"Nothing to open at {sessionPath}.";
            }
            else if (options.Root is null && RootOf(sessionPath) is { } inferred)
            {
                Root = inferred;
            }
        }

        await RescanAsync();
        if (toOpen is not null)
        {
            await OpenSessionAsync(toOpen);
        }

        if (options.Follow)
        {
            IsFollowing = true;
        }
    }

    public void SaveSettings() =>
        new ViewerSettings { Root = Root, Output = Output, Speed = SelectedSpeed.Label }.Save();

    // ---------------------------------------------------------------- Browsing

    [RelayCommand]
    private async Task BrowseRootAsync()
    {
        if (_shell.PickFolder("Recordings folder (the root that holds YYYY\\YYYY-MM-DD)", Root) is { } folder)
        {
            Root = folder;
            SaveSettings();
            await RescanAsync();
        }
    }

    [RelayCommand]
    private async Task RescanAsync()
    {
        if (IsScanning)
        {
            return;
        }

        IsScanning = true;
        var root = Root;
        try
        {
            Status = $"Scanning {root} …";
            var timer = Stopwatch.StartNew();
            var nights = await Task.Run(() => RecordingIndex.Scan(root));
            Nights.Clear();
            foreach (var night in nights.Reverse())
            {
                Nights.Add(new NightNode(night));
            }

            Status = nights.Count == 0
                ? Directory.Exists(root) ? $"No recordings found under {root}." : $"{root} doesn't exist."
                : string.Create(
                    CultureInfo.CurrentCulture,
                    $"{nights.Count} night(s), {nights.Sum(n => n.Sessions.Count)} session(s), {nights.Sum(n => n.FrameCount):N0} frames ({timer.Elapsed.TotalSeconds:0.0} s).");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Status = $"Could not scan {root}: {ex.Message}";
        }
        finally
        {
            IsScanning = false;
        }
    }

    [RelayCommand]
    private void BrowseOutput()
    {
        if (_shell.PickFolder("Folder for exports and composites", Output) is { } folder)
        {
            Output = folder;
            SaveSettings();
        }
    }

    [RelayCommand]
    private void OpenOutput()
    {
        try
        {
            _shell.OpenFolder(Output);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            Status = $"Could not open {Output}: {ex.Message}";
        }
    }

    /// <summary>The user picked a node in the browser tree.</summary>
    public async Task SelectNodeAsync(object? node)
    {
        if (node is SessionNode s && !SameSession(s.Session, Session))
        {
            IsFollowing = false;
            await OpenSessionAsync(s.Session);
        }
    }

    public async Task OpenSessionAsync(RecordingSession session)
    {
        _openCts?.Cancel();
        var cts = _openCts = new CancellationTokenSource();
        IsLoading = true;
        IsPlaying = false;
        Status = $"Loading {session.Id} …";
        try
        {
            var index = await Task.Run(() => RecordingIndex.LoadFrames(session, cts.Token), cts.Token);
            if (cts.IsCancellationRequested)
            {
                return;
            }

            Session = session;
            _index = index;
            _decoder.SetFrames(index);
            _tail = null;
            _requestedIndex = -1;
            _shownIndex = -1;
            ShowingComposite = false;
            ClearFrameInfo();
            Presenter.Clear();
            RefreshSessionStats();
            WholeSessionComposite();
            if (index.Count > 0)
            {
                _playhead = index.FirstUtc!.Value;
                ShowIndex(0, 1);
                UpdatePosition();
            }

            Status = string.Create(CultureInfo.CurrentCulture, $"Opened {session.Id}: {index.Count:N0} frames.");
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Could not open {session.Id}: {ex.Message}";
        }
        finally
        {
            if (_openCts == cts)
            {
                IsLoading = false;
            }
        }
    }

    // ---------------------------------------------------------------- Playback

    [RelayCommand]
    private void PlayPause()
    {
        if (_index.Count == 0)
        {
            return;
        }

        if (!IsPlaying && _requestedIndex >= _index.Count - 1 && !IsFollowing)
        {
            // At the end: start again from the beginning.
            _playhead = _index.FirstUtc!.Value;
            ShowIndex(0, 1);
        }

        StickToLatest = false;
        IsPlaying = !IsPlaying;
    }

    [RelayCommand]
    private void StepForward() => Step(1);

    [RelayCommand]
    private void StepBack() => Step(-1);

    [RelayCommand]
    private void First() => GoTo(0);

    [RelayCommand]
    private void Last() => GoTo(_index.Count - 1);

    [RelayCommand]
    private void GoLive()
    {
        if (!IsFollowing)
        {
            IsFollowing = true;
            return;
        }

        StickToLatest = true;
        IsPlaying = false;
        GoTo(_index.Count - 1, keepStick: true);
    }

    partial void OnIsPlayingChanged(bool value)
    {
        if (value)
        {
            _lastTick = _clock.Elapsed;
            _settleTimer.Stop();
            _playTimer.Start();
        }
        else
        {
            _playTimer.Stop();
            if (_shownReduction > 1)
            {
                _settleTimer.Stop();
                _settleTimer.Start();
            }
        }
    }

    partial void OnSelectedSpeedChanged(SpeedOption value) => _lastTick = _clock.Elapsed;

    partial void OnPositionSecondsChanged(double value)
    {
        if (_suppressSeek || _index.Count == 0)
        {
            return;
        }

        // The user moved the slider.
        StickToLatest = false;
        _playhead = _index.FirstUtc!.Value + TimeSpan.FromSeconds(value);
        var index = _index.IndexAt(_playhead);
        ShowIndex(index, index >= _requestedIndex ? 1 : -1);
        UpdatePositionText();
    }

    private void Step(int delta)
    {
        if (_index.Count == 0)
        {
            return;
        }

        IsPlaying = false;
        var from = _requestedIndex < 0 ? 0 : _requestedIndex;
        GoTo(Math.Clamp(from + delta, 0, _index.Count - 1), direction: delta);
    }

    private void GoTo(int index, int direction = 1, bool keepStick = false)
    {
        if (index < 0 || index >= _index.Count)
        {
            return;
        }

        if (!keepStick)
        {
            StickToLatest = false;
        }

        _playhead = _index[index].TimestampUtc;
        ShowIndex(index, direction);
        UpdatePosition();
    }

    private void ShowIndex(int index, int direction)
    {
        if (index < 0 || index >= _index.Count)
        {
            return;
        }

        ShowingComposite = false;
        _requestedIndex = index;
        _settleTimer.Stop();
        _decoder.Request(index, fullResolution: false, direction);
    }

    private void OnPlayTick()
    {
        var now = _clock.Elapsed;
        var elapsed = now - _lastTick;
        _lastTick = now;
        if (_index.Count == 0)
        {
            IsPlaying = false;
            return;
        }

        if (SelectedSpeed.Factor is not { } factor)
        {
            // Max: the next frame as soon as the last one is on screen.
            if (_shownIndex == _requestedIndex || _requestedIndex < 0)
            {
                var next = _requestedIndex + 1;
                if (next >= _index.Count)
                {
                    AtEnd();
                    return;
                }

                _playhead = _index[next].TimestampUtc;
                ShowIndex(next, 1);
            }
        }
        else
        {
            _playhead += elapsed * factor;
            var end = _index.EndUtc!.Value;
            if (_playhead >= end)
            {
                _playhead = end;
                var last = _index.Count - 1;
                if (_requestedIndex != last)
                {
                    ShowIndex(last, 1);
                }

                AtEnd();
            }
            else
            {
                var index = _index.IndexAt(_playhead);
                if (index != _requestedIndex)
                {
                    ShowIndex(index, 1);
                }
            }
        }

        UpdatePosition();
    }

    private void AtEnd()
    {
        if (!IsFollowing)
        {
            IsPlaying = false;
        }

        UpdatePosition();
    }

    private void OnSettled()
    {
        _settleTimer.Stop();
        if (!IsPlaying && !ShowingComposite && _shownIndex >= 0 && _shownIndex == _requestedIndex && _shownReduction > 1)
        {
            _decoder.Request(_shownIndex, fullResolution: true);
        }
    }

    private void OnPresented(object? sender, object? tag)
    {
        if (tag is not DecodedFrame frame || frame.Generation != _decoder.Generation || frame.Index >= _index.Count)
        {
            return;
        }

        if (ShowingComposite)
        {
            return; // a late frame mustn't replace the composite's info
        }

        _shownIndex = frame.Index;
        _shownReduction = frame.Reduction;
        OriginalWidth = frame.FullWidth;
        UpdateFrameInfo(frame);
        if (!IsPlaying && frame.Reduction > 1 && frame.Index == _requestedIndex)
        {
            _settleTimer.Stop();
            _settleTimer.Start();
        }
    }

    private void UpdatePosition()
    {
        if (_index.Count == 0)
        {
            return;
        }

        _suppressSeek = true;
        try
        {
            PositionSeconds = Math.Clamp((_playhead - _index.FirstUtc!.Value).TotalSeconds, 0, DurationSeconds);
        }
        finally
        {
            _suppressSeek = false;
        }

        UpdatePositionText();
    }

    private void UpdatePositionText()
    {
        if (_index.FirstUtc is not { } first)
        {
            PositionText = string.Empty;
            return;
        }

        var gap = _index.GapAt(_playhead);
        PositionText = $"+{Format.Duration(_playhead - first)} of {Format.Duration(_index.Duration)}"
            + (gap is null ? string.Empty : $"   ⚠ in a gap ({gap.Missing.TotalSeconds:0.0} s missing)");
    }

    // ---------------------------------------------------------------- Frame info

    private void UpdateFrameInfo(DecodedFrame frame)
    {
        var e = frame.Entry;
        var bytes = e.Bytes ?? TryLength(e.Path);
        FrameNumberText = string.Create(CultureInfo.CurrentCulture, $"{frame.Index + 1:N0} / {_index.Count:N0}");
        FileName = e.FileName;
        TimeLocal = Format.Local(e.TimestampUtc);
        TimeUtc = Format.Utc(e.TimestampUtc);
        FrameBytes = bytes is { } b ? string.Create(CultureInfo.CurrentCulture, $"{b:N0} bytes ({Format.Bytes(b)})") : "?";
        ExposureText = e.Exposure is null && e.ExposureSeconds is null
            ? e.AutoExposure == true ? "auto" : "unknown"
            : $"{Format.Number(e.Exposure)}{(e.ExposureSeconds is { } s ? string.Create(CultureInfo.CurrentCulture, $"  ({s:0.###} s)") : string.Empty)}{(e.AutoExposure == true ? " auto" : string.Empty)}";
        GainText = Format.Number(e.Gain);
        MeanText = frame.Stats.Mean.ToString("0.00", CultureInfo.CurrentCulture);
        StdDevText = frame.Stats.StdDev.ToString("0.00", CultureInfo.CurrentCulture);
        StatsNote = frame.Reduction > 1
            ? string.Create(CultureInfo.CurrentCulture, $"grey levels, on the {frame.Stats.Width}×{frame.Stats.Height} preview (1/{frame.Reduction}); full size when paused")
            : string.Create(CultureInfo.CurrentCulture, $"grey levels, full size {frame.Stats.Width}×{frame.Stats.Height}; decoded in {frame.DecodeTime.TotalMilliseconds:0} ms");
        IntervalText = frame.Index > 0
            ? string.Create(CultureInfo.CurrentCulture, $"{(e.TimestampUtc - _index[frame.Index - 1].TimestampUtc).TotalSeconds:0.000} s after the previous frame")
            : "first frame";
        var before = _index.Gaps.FirstOrDefault(g => g.AfterIndex == frame.Index - 1);
        var after = _index.Gaps.FirstOrDefault(g => g.AfterIndex == frame.Index);
        GapNote = (before, after) switch
        {
            (not null, _) => string.Create(CultureInfo.CurrentCulture, $"⚠ after a gap: {before.Missing.TotalSeconds:0.000} s missing"),
            (_, not null) => string.Create(CultureInfo.CurrentCulture, $"⚠ followed by a gap: {after.Missing.TotalSeconds:0.000} s missing"),
            _ => string.Empty,
        };
    }

    private void ClearFrameInfo()
    {
        FrameNumberText = FileName = TimeLocal = TimeUtc = FrameBytes = ExposureText = GainText = string.Empty;
        MeanText = StdDevText = StatsNote = IntervalText = GapNote = string.Empty;
    }

    private void RefreshSessionStats()
    {
        FrameCount = _index.Count;
        DurationSeconds = _index.Duration.TotalSeconds;
        var first = _index.FirstUtc ?? default;
        TimelineGaps = _index.Gaps.Select(g => new TimelineSpan((g.StartUtc - first).TotalSeconds, (g.EndUtc - first).TotalSeconds)).ToList();
        if (Session is not { } session)
        {
            return;
        }

        var info = session.Info;
        var state = session.Kind == RecordingSessionKind.Unindexed
            ? "folder without a sidecar"
            : info?.StoppedUtc is null ? "● recording (or ended without closing)" : $"stopped ({info.StopReason})";
        SessionTitle = $"{session.Id}  —  {state}";

        var sb = new StringBuilder();
        var culture = CultureInfo.CurrentCulture;
        var avg = _index.FramesWithKnownBytes > 0 ? _index.TotalBytes / _index.FramesWithKnownBytes : 0;
        sb.AppendLine(string.Create(culture, $"Frames {_index.Count:N0}  ·  {Format.Bytes(_index.TotalBytes)} (avg {Format.Bytes(avg)})  ·  in {string.Join(", ", session.Folders)}"));
        if (_index.FirstUtc is { } f && _index.LastUtc is { } l)
        {
            sb.AppendLine($"Span {Format.Local(f)} → {l.ToLocalTime():HH:mm:ss.fff}  ({Format.Duration(_index.Duration)})");
            sb.AppendLine($"     {Format.Utc(f)} → {l.UtcDateTime:HH:mm:ss.fff} UTC");
        }

        sb.AppendLine(string.Create(
            culture,
            $"Coverage {Format.Percent(_index.Coverage)}  ·  gaps {_index.Gaps.Count} ({_index.GapTotal.TotalSeconds:0.0} s missing, largest {_index.LargestGap.TotalSeconds:0.0} s)  ·  median interval {(_index.MedianInterval is { } m ? m.TotalSeconds.ToString("0.000", culture) + " s" : "?")}"));
        var camera = info?.CameraLatest ?? info?.CameraAtStart;
        if (camera is not null)
        {
            sb.AppendLine($"Camera {camera}");
        }

        if (info is not null)
        {
            sb.Append(string.Create(culture, $"Source {info.Source.Name} ({info.Source.Kind})  ·  {info.Software.Name} {info.Software.Version.Split('+')[0]}  ·  dropped {info.FramesDropped}  ·  write errors {info.WriteErrors}"));
        }

        SessionSummary = sb.ToString().TrimEnd();
    }

    private static long? TryLength(string path)
    {
        try
        {
            return new FileInfo(path).Length;
        }
        catch (IOException)
        {
            return null;
        }
    }

    // ---------------------------------------------------------------- Follow live

    partial void OnIsFollowingChanged(bool value)
    {
        if (value)
        {
            _ = StartFollowingAsync();
        }
        else
        {
            _followTimer.Stop();
            _tail = null;
            StickToLatest = false;
            FollowStatus = string.Empty;
        }
    }

    private async Task StartFollowingAsync()
    {
        FollowStatus = "Looking for the newest session …";
        var root = Root;
        var newest = await Task.Run(() => RecordingIndex.FindNewestSession(root));
        if (!IsFollowing)
        {
            return;
        }

        if (newest is null)
        {
            FollowStatus = "No session under the root yet; waiting …";
            _followTimer.Start();
            return;
        }

        await FollowAsync(newest);
    }

    private async Task FollowAsync(RecordingSession session)
    {
        if (!SameSession(session, Session))
        {
            await OpenSessionAsync(session);
        }

        if (!IsFollowing || Session is null)
        {
            return;
        }

        _tail = new SessionTail(Session, _index.Frames);
        StickToLatest = true;
        IsPlaying = false;
        GoTo(_index.Count - 1, keepStick: true);
        _followTicks = 0;
        _followTimer.Start();
        FollowStatus = $"Following {Session.Id}";
    }

    private async Task OnFollowTickAsync()
    {
        if (_polling || !IsFollowing || _disposed)
        {
            return;
        }

        _polling = true;
        try
        {
            _followTicks++;
            var tail = _tail;
            if (tail is not null)
            {
                var update = await Task.Run(() => tail.Poll());
                if (tail != _tail || !IsFollowing)
                {
                    return;
                }

                ApplyTailUpdate(tail, update);
            }

            // Every few seconds, look for a newer session (the recorder starts one per night or restart).
            if (tail is null || _followTicks % 5 == 0)
            {
                var root = Root;
                var newest = await Task.Run(() => RecordingIndex.FindNewestSession(root));
                if (IsFollowing && newest is not null && !SameSession(newest, Session)
                    && (Session is null || newest.SortTimeUtc > (_index.LastUtc ?? DateTimeOffset.MinValue)))
                {
                    Status = $"Newer session {newest.Id}: switching to it.";
                    await FollowAsync(newest);
                    await RescanAsync();
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            FollowStatus = $"Follow error: {ex.Message} (retrying)";
        }
        finally
        {
            _polling = false;
        }
    }

    private void ApplyTailUpdate(SessionTail tail, TailUpdate update)
    {
        if (update.Sidecar is { } sidecar && Session is { } current)
        {
            if (current.IsOpen && sidecar.StoppedUtc is not null)
            {
                // The recorder closed the session: refresh the browser so it shows the final figures.
                _ = RescanAsync();
            }

            Session = current with
            {
                Info = sidecar,
                FrameCount = sidecar.FramesWritten,
                Bytes = sidecar.BytesWritten,
                LastFrameUtc = sidecar.LastFrameUtc,
                Coverage = sidecar.Coverage,
                Gaps = sidecar.Gaps,
            };
        }

        if (update.NewFrames.Count > 0)
        {
            var appendOnly = _index.LastUtc is not { } last || update.NewFrames[0].TimestampUtc >= last;
            var wasEmpty = _index.Count == 0;
            _index = _index.Append(update.NewFrames);
            _decoder.SetFrames(_index, appendOnly);
            if (!appendOnly)
            {
                _requestedIndex = _shownIndex = -1;
            }

            var keepRangeToEnd = CompositeEndSeconds >= DurationSeconds - 0.001;
            RefreshSessionStats();
            if (keepRangeToEnd || wasEmpty)
            {
                CompositeEndSeconds = DurationSeconds;
                UpdateCompositeRangeText();
            }

            if (StickToLatest || wasEmpty)
            {
                GoTo(_index.Count - 1, keepStick: true);
            }
            else
            {
                UpdatePosition();
            }
        }
        else if (update.Sidecar is not null)
        {
            RefreshSessionStats();
        }

        var held = tail.PendingIncomplete > 0 ? $", {tail.PendingIncomplete} still being written" : string.Empty;
        FollowStatus = string.Create(
            CultureInfo.CurrentCulture,
            $"Following {Session?.Id}: {_index.Count:N0} frames, last {(_index.LastUtc is { } t ? t.ToLocalTime().ToString("HH:mm:ss", CultureInfo.CurrentCulture) : "-")}{held}{(StickToLatest ? string.Empty : "  (paused; ⏭ Live to catch up)")}");
    }

    private static bool SameSession(RecordingSession? a, RecordingSession? b) =>
        a is not null && b is not null && a.Id == b.Id
        && string.Equals(a.SidecarPath ?? a.Folders.FirstOrDefault(), b.SidecarPath ?? b.Folders.FirstOrDefault(), StringComparison.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- Composite

    [RelayCommand]
    private void SetCompositeStart()
    {
        if (CurrentFrameTime() is { } t)
        {
            CompositeStartSeconds = (t - _index.FirstUtc!.Value).TotalSeconds;
            CompositeEndSeconds = Math.Max(CompositeEndSeconds, CompositeStartSeconds);
            UpdateCompositeRangeText();
        }
    }

    [RelayCommand]
    private void SetCompositeEnd()
    {
        if (CurrentFrameTime() is { } t)
        {
            CompositeEndSeconds = (t - _index.FirstUtc!.Value).TotalSeconds;
            CompositeStartSeconds = Math.Min(CompositeStartSeconds, CompositeEndSeconds);
            UpdateCompositeRangeText();
        }
    }

    [RelayCommand]
    private void WholeSessionComposite()
    {
        CompositeStartSeconds = 0;
        CompositeEndSeconds = DurationSeconds;
        UpdateCompositeRangeText();
    }

    [RelayCommand(IncludeCancelCommand = true)]
    private async Task BuildCompositeAsync(CancellationToken ct)
    {
        if (_index.FirstUtc is not { } first || Session is not { } session)
        {
            return;
        }

        var from = first + TimeSpan.FromSeconds(CompositeStartSeconds);
        var to = first + TimeSpan.FromSeconds(CompositeEndSeconds);
        var frames = _index.Range(from, to).ToList();
        if (frames.Count == 0)
        {
            Status = "No frames in the composite range.";
            return;
        }

        IsCompositing = true;
        IsPlaying = false;
        CompositeProgress = 0;
        var count = frames.Count;
        var lastReport = 0L;
        var progress = new Progress<int>(n =>
        {
            // Progress<T> posts every report; only update the bar a few times a second.
            var now = _clock.ElapsedMilliseconds;
            if (n == count || now - lastReport > 100)
            {
                lastReport = now;
                CompositeProgress = 100.0 * n / count;
            }
        });

        var timer = Stopwatch.StartNew();
        Status = string.Create(CultureInfo.CurrentCulture, $"Building a max-pixel composite of {count:N0} frames …");
        try
        {
            using var result = await Task.Run(() => MaxPixelComposite.Build(frames, progress, null, ct), ct);
            if (result.Image is not { } image)
            {
                Status = "No frame could be decoded for the composite.";
                return;
            }

            var name = string.Create(
                CultureInfo.InvariantCulture,
                $"composite_max_{frames[0].TimestampUtc.UtcDateTime:yyyyMMdd_HHmmss}-{frames[^1].TimestampUtc.UtcDateTime:HHmmss}{(session.Kind == RecordingSessionKind.Unindexed ? "_" + SafeName(session.FolderKind) : string.Empty)}.png");
            var path = Path.Combine(Output, name);
            var info = new CompositeInfo
            {
                CreatedUtc = DateTimeOffset.UtcNow,
                SessionId = session.Id,
                SourceFolders = session.Folders,
                FromUtc = from,
                ToUtc = to,
                FirstFrameUtc = frames[0].TimestampUtc,
                LastFrameUtc = frames[^1].TimestampUtc,
                FirstFile = frames[0].FileName,
                LastFile = frames[^1].FileName,
                FramesInRange = count,
                FramesUsed = result.FramesUsed,
                FramesUnreadable = result.FramesUnreadable,
                FramesMismatched = result.FramesMismatched,
                Width = image.Width,
                Height = image.Height,
                Camera = session.Info?.CameraLatest ?? session.Info?.CameraAtStart,
                Software = SoftwareInfo.FromAssembly(typeof(MainViewModel).Assembly),
            };
            await MaxPixelComposite.SaveAsync(image, path, info, ct);
            var prepared = await Task.Run(() => _compositeRenderer.Prepare(image), ct);
            ShowComposite(prepared, image.Width, image.Height, info, path);
            LastSavedPath = path;
            Status = string.Create(
                CultureInfo.CurrentCulture,
                $"Composite of {result.FramesUsed:N0} frames ({result.FramesUnreadable} unreadable, {result.FramesMismatched} other size) in {timer.Elapsed.TotalSeconds:0.0} s, saved to {path}");
        }
        catch (OperationCanceledException)
        {
            Status = "Composite cancelled.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
        {
            Status = $"Composite failed: {ex.Message}";
        }
        finally
        {
            IsCompositing = false;
        }
    }

    private void ShowComposite(Mat prepared, int width, int height, CompositeInfo info, string path)
    {
        ShowingComposite = true;
        _settleTimer.Stop();
        OriginalWidth = width;
        Presenter.Present(prepared, CompositeTag);
        FrameNumberText = string.Create(CultureInfo.CurrentCulture, $"composite of {info.FramesUsed:N0} frames");
        FileName = Path.GetFileName(path);
        TimeLocal = $"{Format.Local(info.FirstFrameUtc!.Value)} → {info.LastFrameUtc!.Value.ToLocalTime():HH:mm:ss.fff}";
        TimeUtc = $"{Format.Utc(info.FirstFrameUtc.Value)} → {info.LastFrameUtc.Value.UtcDateTime:HH:mm:ss.fff}";
        FrameBytes = TryLength(path) is { } b ? Format.Bytes(b) + " PNG" : string.Empty;
        ExposureText = GainText = string.Empty;
        MeanText = StdDevText = string.Empty;
        StatsNote = string.Create(CultureInfo.CurrentCulture, $"{width}×{height}; step or play to go back to the frames");
        IntervalText = GapNote = string.Empty;
    }

    private void UpdateCompositeRangeText()
    {
        if (_index.FirstUtc is not { } first)
        {
            CompositeRangeText = string.Empty;
            return;
        }

        var from = first + TimeSpan.FromSeconds(CompositeStartSeconds);
        var to = first + TimeSpan.FromSeconds(CompositeEndSeconds);
        var (a, b) = _index.RangeIndices(from, to);
        var n = b >= a ? b - a + 1 : 0;
        CompositeRangeText = string.Create(
            CultureInfo.CurrentCulture,
            $"{from.ToLocalTime():HH:mm:ss} → {to.ToLocalTime():HH:mm:ss}  ({Format.Duration(to - from)}, {n:N0} frames)");
    }

    private DateTimeOffset? CurrentFrameTime() =>
        _requestedIndex >= 0 && _requestedIndex < _index.Count ? _index[_requestedIndex].TimestampUtc : null;

    // ---------------------------------------------------------------- Export

    [RelayCommand]
    private async Task ExportJpegAsync()
    {
        if (CurrentFrame() is not { } frame)
        {
            return;
        }

        try
        {
            var dest = Path.Combine(Output, frame.FileName);
            await Task.Run(() =>
            {
                var bytes = SharedFile.TryReadAllBytes(frame.Path) ?? throw new IOException($"Could not read {frame.Path}.");
                Directory.CreateDirectory(Output);
                File.WriteAllBytes(dest, bytes);
            });
            LastSavedPath = dest;
            Status = $"Copied the original file to {dest}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Status = $"Export failed: {ex.Message}";
        }
    }

    [RelayCommand]
    private async Task ExportPngAsync()
    {
        if (CurrentFrame() is not { } frame)
        {
            return;
        }

        try
        {
            var dest = Path.Combine(Output, Path.GetFileNameWithoutExtension(frame.FileName) + ".png");
            await Task.Run(() =>
            {
                var bytes = SharedFile.TryReadAllBytes(frame.Path) ?? throw new IOException($"Could not read {frame.Path}.");
                using var image = FrameImaging.Decode(bytes) ?? throw new IOException($"Could not decode {frame.Path}.");
                Directory.CreateDirectory(Output);
                if (!Cv2.ImWrite(dest, image))
                {
                    throw new IOException($"Could not write {dest}.");
                }
            });
            LastSavedPath = dest;
            Status = $"Saved full-size PNG to {dest}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or OpenCVException)
        {
            Status = $"Export failed: {ex.Message}";
        }
    }

    private FrameEntry? CurrentFrame()
    {
        var i = _shownIndex >= 0 ? _shownIndex : _requestedIndex;
        if (i < 0 || i >= _index.Count)
        {
            Status = "No frame to export.";
            return null;
        }

        return _index[i];
    }

    private static string SafeName(string text) =>
        string.Concat(text.Where(c => c != '(' && c != ')').Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' ? c : '_')).Trim('_');

    /// <summary>The recordings root above a session path (…\YYYY\YYYY-MM-DD\logs\x.json or …\YYYY-MM-DD\continuous).</summary>
    private static string? RootOf(string sessionPath)
    {
        var dir = File.Exists(sessionPath) ? Path.GetDirectoryName(Path.GetFullPath(sessionPath)) : Path.GetFullPath(sessionPath);
        for (var d = dir; d is not null; d = Path.GetDirectoryName(d))
        {
            var name = Path.GetFileName(d);
            if (name.Length == 10 && DateOnly.TryParseExact(name, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
            {
                return Path.GetDirectoryName(Path.GetDirectoryName(d));
            }
        }

        return null;
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _playTimer.Stop();
        _settleTimer.Stop();
        _followTimer.Stop();
        _openCts?.Cancel();
        BuildCompositeCancelCommand.Execute(null);
        _decoder.Dispose();
        Presenter.Dispose();
    }
}
