namespace SkyCam.Core;

/// <summary>Helpers for the cancellation contract of <see cref="IFrameSource.StartAsync"/>.</summary>
public static class FrameSourceStart
{
    /// <summary>
    /// Turns a start that reports cancellation by returning false into a task that ends cancelled, without throwing
    /// an <see cref="OperationCanceledException"/> (stopping during a start is routine, not an error). Exceptions
    /// from <paramref name="started"/> pass through.
    /// </summary>
    public static Task CancelledUnlessStarted(this Task<bool> started, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(started);
        return started.ContinueWith(
            t => !t.IsCompletedSuccessfully ? t
                : t.Result ? Task.CompletedTask
                : Task.FromCanceled(ct.IsCancellationRequested ? ct : new CancellationToken(canceled: true)),
            CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,
            TaskScheduler.Default).Unwrap();
    }
}
