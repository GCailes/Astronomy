using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using SkyCam.Core.Recording;

namespace SkyCam.App.ViewModels;

/// <summary>
/// The quiet view: for long unattended recordings the window shows only a large clock and the recording status, and
/// stops decoding frames for the picture (the costliest and riskiest part of Live view). Recording is not affected.
/// </summary>
public sealed partial class MainViewModel
{
    private volatile bool _quiet;
    private RecorderState? _recorderState;

    /// <summary>Only the clock and status are shown, and no picture is made.</summary>
    [ObservableProperty]
    public partial bool IsQuietView { get; set; }

    /// <summary>One line for the quiet view, e.g. "Recording", "Waiting for dark" or "Not recording".</summary>
    [ObservableProperty]
    public partial string RecordingHeadline { get; private set; } = "Not recording";

    partial void OnIsQuietViewChanged(bool value)
    {
        _quiet = value;
        if (value)
        {
            // Let the last picture go: the quiet view holds no images.
            LiveImage = null;
        }
    }

    /// <summary>The quiet view's "Show picture" button, the full view's "Quiet view" button and Ctrl+Shift+Q.</summary>
    [RelayCommand]
    private void ToggleQuietView() => IsQuietView = !IsQuietView;

    /// <summary>Called when recording or the run changes, and with each recorder status update.</summary>
    private void UpdateRecordingHeadline(RecorderState? recorderState = null)
    {
        _recorderState = recorderState ?? (_recorder is null ? null : _recorderState);
        RecordingHeadline = !IsRecording
            ? "Not recording"
            : _recorderState switch
            {
                RecorderState.Recording => "Recording",
                RecorderState.Waiting => "Waiting for dark",
                RecorderState.Idle => "Recording (waiting for frames)",
                RecorderState.DiskFull => "Stopped: the disk is nearly full",
                RecorderState.Faulted => "Stopped: files could not be written",
                RecorderState.Stopped => "Recorder stopped",
                _ when _reconnectCts is not null && State == RunState.Stopped => "Camera lost: reconnecting",
                _ => State switch
                {
                    RunState.Running => "Starting the recorder",
                    RunState.Starting => "Starting the camera",
                    _ => "Will record when the camera starts",
                },
            };
    }

    partial void OnStateChanged(RunState value) => UpdateRecordingHeadline();
}
