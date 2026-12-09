namespace SkyCam.App.ViewModels;

/// <summary>
/// Reconnecting after the camera drops out while recording (a loose cable, a USB reset, a re-plug into another port),
/// as the separate Recorder app used to: the camera is looked for again every few seconds, by id and then by name,
/// and recording resumes in a new session once it is back. Stop, turning Record off or closing the window ends it.
/// </summary>
public sealed partial class MainViewModel
{
    /// <summary>The wait before the first attempt and between attempts.</summary>
    public static readonly TimeSpan ReconnectFirstDelay = TimeSpan.FromSeconds(5);

    public static readonly TimeSpan ReconnectDelay = TimeSpan.FromSeconds(10);

    private CancellationTokenSource? _reconnectCts;

    /// <summary>True while waiting for the camera to come back.</summary>
    public bool IsReconnecting => _reconnectCts is not null;

    /// <summary>Starts reconnecting if this run should carry on: a camera, recording, and not closing.</summary>
    internal void ReconnectIfRecording(string reason)
    {
        if (Kind != SourceKind.Camera || !IsRecording || _disposeTask is not null || _reconnectCts is not null)
        {
            return;
        }

        var cts = new CancellationTokenSource();
        _reconnectCts = cts;
        UpdateRecordingHeadline();
        _ = ReconnectLoopAsync(reason, cts);
    }

    /// <summary>Stops reconnecting (Stop, Record off, or closing).</summary>
    private void CancelReconnect()
    {
        if (_reconnectCts is { } cts)
        {
            _reconnectCts = null;
            cts.Cancel();
            UpdateRecordingHeadline();
        }
    }

    /// <summary>Runs on the UI thread, so the camera list and the run are only touched there.</summary>
    private async Task ReconnectLoopAsync(string reason, CancellationTokenSource cts)
    {
        var token = cts.Token;
        var delay = ReconnectFirstDelay;
        var attempts = 0;
        try
        {
            while (!token.IsCancellationRequested)
            {
                Status = $"{reason}. Reconnecting in {delay.TotalSeconds:0} s…";
                await Task.Delay(delay, _time, token).ConfigureAwait(true);
                delay = ReconnectDelay;
                attempts++;

                if (State != RunState.Stopped)
                {
                    // Started again by hand meanwhile: nothing left to do once it runs.
                    if (State == RunState.Running)
                    {
                        return;
                    }

                    continue;
                }

                await RefreshCamerasAsync().ConfigureAwait(true);
                token.ThrowIfCancellationRequested();
                if (SelectedCamera?.Device is null)
                {
                    reason = $"{SelectedCamera?.Title ?? "The camera"} is not connected (attempt {attempts})";
                    continue;
                }

                await StartAsync().ConfigureAwait(true);
                if (State == RunState.Running)
                {
                    Status = $"Reconnected to {SourceName} after {attempts} attempt{(attempts == 1 ? "" : "s")}";
                    return;
                }

                reason = $"{Status} (attempt {attempts})";
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        finally
        {
            if (ReferenceEquals(_reconnectCts, cts))
            {
                _reconnectCts = null;
                UpdateRecordingHeadline();
            }

            cts.Dispose();
        }
    }
}
