using System.Diagnostics;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using ScopeCam.Core;
using SkyCam.Core;
using SkyCam.Core.Devices;
using SkyCam.Dialogs.Files;

namespace ScopeCam.App.ViewModels;

/// <summary>
/// The window: both cameras, which of them the picture area shows, the shared Record switch and the camera list.
/// </summary>
public sealed partial class MainViewModel : ObservableObject, IAsyncDisposable
{
    private readonly ICameraDeviceEnumerator _enumerator;
    private readonly string? _settingsPath;
    private readonly SynchronizationContext _ui;
    private ScopeSettings _settings;
    private IReadOnlyList<CameraDevice> _devices = [];
    private Task? _listing;
    private bool _relistRequested;

    public MainViewModel(ICameraDeviceEnumerator enumerator, SynchronizationContext ui, string? settingsPath = null)
    {
        _enumerator = enumerator;
        _settingsPath = settingsPath;
        _ui = ui;
        _settings = ScopeSettingsFile.Load(settingsPath);
        Finder = new CameraPaneViewModel(ScopeCamera.Finder, ui) { RecordThis = _settings.RecordFinder, ShowCrosshair = _settings.FinderCrosshair };
        Eyepiece = new CameraPaneViewModel(ScopeCamera.Eyepiece, ui) { RecordThis = _settings.RecordEyepiece, ShowCrosshair = _settings.EyepieceCrosshair };
        Layout = _settings.Layout;
        SplitRatio = _settings.SplitRatio;
        ClockUtc = _settings.ClockUtc;
        ShowControls = _settings.ShowToolbar;
        Finder.RestoreDisplay(_settings.FinderDisplay);
        Eyepiece.RestoreDisplay(_settings.EyepieceDisplay);
        RecordRoot = _settings.RecordRoot ?? ScopeSettings.DefaultRecordRoot;
        UpdateClock(DateTimeOffset.Now);
        foreach (var pane in Panes)
        {
            pane.CameraPicked += OnCameraPicked;
            pane.ModePicked += OnModePicked;
            pane.PropertyChanged += (s, e) =>
            {
                var p = (CameraPaneViewModel)s!;
                if (e.PropertyName is nameof(CameraPaneViewModel.RecordThis))
                {
                    Save(_settings.WithRecord(p.Camera, p.RecordThis));
                }
                else if (e.PropertyName is nameof(CameraPaneViewModel.ShowCrosshair))
                {
                    Save(_settings.WithCrosshair(p.Camera, p.ShowCrosshair));
                }
                else if (e.PropertyName is nameof(CameraPaneViewModel.Rotation) or nameof(CameraPaneViewModel.NightVisionTint))
                {
                    Save(_settings.WithDisplay(p.Camera, p.Display));
                }
                else if (e.PropertyName is nameof(CameraPaneViewModel.State))
                {
                    OnPropertyChanged(nameof(AnyRunning));
                    StartBothCommand.NotifyCanExecuteChanged();
                    StopBothCommand.NotifyCanExecuteChanged();
                }
            };
        }
    }

    public CameraPaneViewModel Finder { get; }

    public CameraPaneViewModel Eyepiece { get; }

    public IReadOnlyList<CameraPaneViewModel> Panes => [Finder, Eyepiece];

    public CameraPaneViewModel PaneFor(ScopeCamera camera) => camera == ScopeCamera.Finder ? Finder : Eyepiece;

    /// <summary>What the picture area shows: both side by side, or one camera filling it.</summary>
    [ObservableProperty]
    public partial ViewLayout Layout { get; set; }

    /// <summary>The side panel with the settings; hidden to give the pictures the whole window.</summary>
    [ObservableProperty]
    public partial bool ShowControls { get; set; } = true;

    [ObservableProperty]
    public partial bool IsFullScreen { get; set; }

    [ObservableProperty]
    public partial bool IsRecording { get; set; }

    [ObservableProperty]
    public partial string RecordRoot { get; set; }

    [ObservableProperty]
    public partial bool IsListing { get; private set; }

    public bool AnyRunning => Panes.Any(p => !p.IsStopped);

    /// <summary>The finder's share of the width when both are shown (moved with the splitter).</summary>
    [ObservableProperty]
    public partial double SplitRatio { get; set; } = 0.5;

    /// <summary>The toolbar clock shows UTC (else local time).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ClockLabel))]
    public partial bool ClockUtc { get; set; }

    /// <summary>E.g. <c>21:47:05</c>.</summary>
    [ObservableProperty]
    public partial string ClockText { get; private set; } = string.Empty;

    public string ClockLabel => ClockUtc ? "UTC" : "LOCAL";

    partial void OnLayoutChanged(ViewLayout value) => Save(_settings with { Layout = value });

    partial void OnSplitRatioChanged(double value) => Save(_settings with { SplitRatio = ScopeSettings.ClampSplit(value) });

    partial void OnClockUtcChanged(bool value)
    {
        Save(_settings with { ClockUtc = value });
        UpdateClock(DateTimeOffset.Now);
    }

    /// <summary>Called a few times a second by the window; the text changes once a second.</summary>
    public void UpdateClock(DateTimeOffset now)
    {
        var shown = ClockUtc ? now.ToUniversalTime() : now.ToLocalTime();
        ClockText = shown.ToString("HH:mm:ss", System.Globalization.CultureInfo.InvariantCulture);
    }

    /// <summary>Click on the clock: UTC or local time.</summary>
    [RelayCommand]
    private void ToggleClock() => ClockUtc = !ClockUtc;

    partial void OnRecordRootChanged(string value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            Save(_settings with { RecordRoot = value.Trim().Trim('"') });
        }
    }

    partial void OnIsRecordingChanged(bool value)
    {
        string? root = null;
        if (value)
        {
            if (string.IsNullOrWhiteSpace(RecordRoot))
            {
                RecordRoot = ScopeSettings.DefaultRecordRoot;
            }

            root = RecordRoot.Trim().Trim('"');
        }

        foreach (var pane in Panes)
        {
            _ = pane.SetRecordingAsync(root, _settings.MinFreeGb);
        }
    }

    [RelayCommand]
    private void ShowLayout(ViewLayout layout) => Layout = layout;

    /// <summary>Double-click on a picture: that camera alone, or back to both.</summary>
    [RelayCommand]
    private void ToggleAlone(ScopeCamera camera) => Layout = ScopeCameras.ToggleAlone(Layout, camera);

    [RelayCommand]
    private void ToggleControls()
    {
        ShowControls = !ShowControls;
        if (!IsFullScreen)
        {
            Save(_settings with { ShowToolbar = ShowControls });
        }
    }

    [RelayCommand]
    private void ToggleRecording() => IsRecording = !IsRecording;

    private bool CanStartBoth() => Panes.Any(p => p.IsStopped);

    /// <summary>Starts whichever cameras are stopped and have a camera chosen.</summary>
    [RelayCommand(CanExecute = nameof(CanStartBoth))]
    private async Task StartBothAsync()
    {
        if (_listing is { } listing)
        {
            await listing.ConfigureAwait(true);
        }

        foreach (var pane in Panes.Where(p => p.IsStopped && p.SelectedCamera is not null))
        {
            pane.Start();
        }
    }

    private bool CanStopBoth() => AnyRunning;

    [RelayCommand(CanExecute = nameof(CanStopBoth))]
    private Task StopBothAsync() => Task.WhenAll(Panes.Select(p => p.StopAsync()));

    [RelayCommand]
    private void BrowseRecordRoot()
    {
        var dialog = new ThemedFolderDialog { Title = "Choose the recordings folder" };
        if (Directory.Exists(RecordRoot))
        {
            dialog.InitialDirectory = RecordRoot;
        }

        if (dialog.ShowDialog() == true)
        {
            RecordRoot = dialog.FolderName;
        }
    }

    /// <summary>
    /// Lists the cameras again (at start, on ⟳, and when Windows says a device came or went). Each camera keeps its
    /// choice: the remembered one, found by device id or name, or a note that it isn't connected.
    /// </summary>
    [RelayCommand]
    public Task RefreshCamerasAsync()
    {
        if (_listing is not null)
        {
            _relistRequested = true;
            return _listing;
        }

        return _listing = ListAsync();
    }

    private async Task ListAsync()
    {
        IsListing = true;
        try
        {
            do
            {
                _relistRequested = false;
                IReadOnlyList<CameraDevice> fresh;
                try
                {
                    fresh = await Task.Run(_enumerator.List).ConfigureAwait(true);
                }
                catch (Exception ex)
                {
                    Trace.TraceError($"Could not list cameras: {ex}");
                    foreach (var pane in Panes)
                    {
                        pane.CameraMessage = $"Could not list the cameras: {ex.Message}";
                    }

                    return;
                }

                // A camera that is streaming may list no resolutions: keep the ones read before.
                _devices = CameraDeviceCatalog.KeepKnownModes(fresh, _devices);
                ApplyAssignment();
            }
            while (_relistRequested);
        }
        finally
        {
            IsListing = false;
            _listing = null;
        }
    }

    private void ApplyAssignment()
    {
        var assignment = CameraAssignment.Resolve(_devices, _settings.Finder, _settings.Eyepiece);
        foreach (var pane in Panes)
        {
            var device = assignment.For(pane.Camera);
            var remembered = _settings.SelectionFor(pane.Camera);
            var message = device is null
                ? remembered is not null
                    ? $"{remembered.Describe()} is not connected. Plug it in (the list refreshes by itself) or choose another camera."
                    : _devices.Count == 0 ? "No cameras are connected." : "Choose a camera."
                : string.Empty;
            pane.SetCameras(_devices, device, device is null ? null : _settings.ModeFor(CameraModeList.PreferenceKey(device)), message);
        }

        // Remember what was picked by default, so the cameras keep their roles when more are plugged in.
        var updated = _settings;
        foreach (var pane in Panes)
        {
            if (_settings.SelectionFor(pane.Camera) is null && pane.SelectedCamera is { } d)
            {
                updated = updated.WithSelection(pane.Camera, CameraSelection.From(d));
            }
        }

        Save(updated);
    }

    /// <summary>
    /// The user chose a camera for one role. If the other role had that camera, the two swap (when the other one is
    /// stopped), so the finder and eyepiece are never the same camera.
    /// </summary>
    private void OnCameraPicked(object? sender, EventArgs e)
    {
        var pane = (CameraPaneViewModel)sender!;
        var other = PaneFor(ScopeCameras.Other(pane.Camera));
        var picked = pane.SelectedCamera;
        var updated = _settings.WithSelection(pane.Camera, picked is null ? null : CameraSelection.From(picked));

        if (CameraAssignment.Same(picked, other.SelectedCamera))
        {
            if (!other.IsStopped)
            {
                // The other camera is using it: put this one back.
                // Posted, so the drop-down has finished its own change first.
                var previous = _settings.SelectionFor(pane.Camera);
                var message = $"{picked!.DisplayName} is the {other.Title.ToLowerInvariant()} camera, which is running. Stop it first to swap them.";
                _ui.Post(_ => pane.SetCameras(_devices, CameraDeviceCatalog.Match(_devices, previous), PreviousMode(previous), message), null);
                return;
            }

            var mine = _settings.SelectionFor(pane.Camera);
            var swapped = CameraDeviceCatalog.Match(_devices, mine);
            updated = updated.WithSelection(other.Camera, swapped is null ? null : CameraSelection.From(swapped));
            other.SetCameras(_devices, swapped, PreviousMode(mine), swapped is null ? "Choose a camera." : string.Empty);
        }

        Save(updated);
        pane.ShowModes(picked, picked is null ? null : _settings.ModeFor(CameraModeList.PreferenceKey(picked)));

        CameraMode? PreviousMode(CameraSelection? selection) =>
            CameraDeviceCatalog.Match(_devices, selection) is { } d ? _settings.ModeFor(CameraModeList.PreferenceKey(d)) : null;
    }

    private void OnModePicked(object? sender, EventArgs e)
    {
        var pane = (CameraPaneViewModel)sender!;
        if (pane.SelectedCamera is { } device && pane.SelectedMode is { } mode)
        {
            Save(_settings.WithMode(CameraModeList.PreferenceKey(device), mode.ToMode()));
        }
    }

    /// <summary>The window placement and toolbar to restore next time.</summary>
    public WindowPlacement? SavedWindow => _settings.Window;

    /// <summary>
    /// Remembers what changes too often to save each time (zoom and pan), and the window, when the app closes.
    /// <paramref name="showToolbar"/> is the toolbar as it is outside full screen.
    /// </summary>
    public void SaveDisplayState(WindowPlacement? window, bool showToolbar)
    {
        Save(_settings
            .WithDisplay(ScopeCamera.Finder, Finder.Display)
            .WithDisplay(ScopeCamera.Eyepiece, Eyepiece.Display) with
        {
            Window = window ?? _settings.Window,
            ShowToolbar = showToolbar,
        });
    }

    private void Save(ScopeSettings settings)
    {
        if (settings == _settings)
        {
            return;
        }

        _settings = settings;
        ScopeSettingsFile.Save(settings, _settingsPath);
    }

    /// <summary>Stops both cameras (and their recorders), releasing them.</summary>
    public async ValueTask DisposeAsync()
    {
        await Task.WhenAll(Panes.Select(p => p.DisposeAsync().AsTask())).ConfigureAwait(true);
    }
}
