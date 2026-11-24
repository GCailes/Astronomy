using Microsoft.Extensions.Time.Testing;

namespace SkyCam.Core.Tests;

/// <summary>
/// A <see cref="FakeTimeProvider"/> that lets a test wait until code under test has armed a timer.
/// </summary>
/// <remarks>
/// Code that paces itself reads the clock, works out how long to wait, then creates a timer. If a test advances
/// fake time between those two steps, the timer is scheduled from the already-advanced clock and fires a whole
/// interval late (in practice: never, because the test stops advancing). Waiting for the timer to be armed
/// before calling <see cref="FakeTimeProvider.Advance"/> removes that race.
/// </remarks>
internal sealed class TimerSignallingTimeProvider(DateTimeOffset start) : FakeTimeProvider(start)
{
    private readonly SemaphoreSlim _timersCreated = new(0);

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
    {
        var timer = base.CreateTimer(callback, state, dueTime, period);
        _timersCreated.Release();
        return timer;
    }

    /// <summary>Waits (in real time) until the next timer has been created, or fails after <paramref name="timeout"/>.</summary>
    public async Task WaitForTimerAsync(TimeSpan timeout)
    {
        if (!await _timersCreated.WaitAsync(timeout).ConfigureAwait(false))
        {
            throw new TimeoutException("No timer was created on the fake clock.");
        }
    }
}
