using System.Runtime.Versioning;
using SkyCam.Core.Processes;

namespace SkyCam.Core.Tests;

[SupportedOSPlatform("windows")]
public sealed class SingleInstanceTests
{
    // A fresh name per test, so tests (and any real SkyCam app running) never meet.
    private static string NewName() => "Test" + Guid.NewGuid().ToString("N");

    [Fact]
    public void Only_the_first_claim_succeeds_until_it_is_released()
    {
        var name = NewName();
        Assert.False(SingleInstance.IsRunning(name));

        using (var first = SingleInstance.TryAcquire(name))
        {
            Assert.NotNull(first);
            Assert.True(SingleInstance.IsRunning(name));
            Assert.Null(RunOnOtherThread(() => SingleInstance.TryAcquire(name)));
        }

        Assert.False(SingleInstance.IsRunning(name));
        using var again = SingleInstance.TryAcquire(name);
        Assert.NotNull(again);
    }

    [Fact]
    public void Activate_reaches_the_running_copy_even_if_sent_before_it_listens()
    {
        var name = NewName();
        using var instance = SingleInstance.TryAcquire(name)!;
        using var activated = new ManualResetEventSlim();

        SingleInstance.Activate(name);
        instance.ListenForActivation(activated.Set);

        Assert.True(activated.Wait(TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public void Live_view_and_the_recorder_exclude_each_other_and_nothing_else()
    {
        Assert.Equal([SkyCamApps.Recorder], SkyCamApps.ConflictsWith(SkyCamApps.Live));
        Assert.Equal([SkyCamApps.Live], SkyCamApps.ConflictsWith(SkyCamApps.Recorder));
        Assert.Empty(SkyCamApps.ConflictsWith(SkyCamApps.Viewer));
        Assert.Empty(SkyCamApps.ConflictsWith(SkyCamApps.Simulator));
        Assert.Empty(SkyCamApps.ConflictsWith(SkyCamApps.Launcher));
        Assert.Contains("Live view can't start while the Recorder is running", SkyCamApps.ConflictMessage(SkyCamApps.Live, SkyCamApps.Recorder), StringComparison.Ordinal);
        Assert.Contains("Recorder can't start while Live view is running", SkyCamApps.ConflictMessage(SkyCamApps.Recorder, SkyCamApps.Live), StringComparison.Ordinal);
    }

    [Fact]
    public void Names_must_be_letters_and_digits() =>
        Assert.Throws<ArgumentException>(() => SingleInstance.TryAcquire(@"Bad\Name"));

    // A mutex is re-entrant on its owning thread, so a second "process" is simulated on another thread.
    private static T RunOnOtherThread<T>(Func<T> func)
    {
        T result = default!;
        var thread = new Thread(() => result = func());
        thread.Start();
        thread.Join();
        return result;
    }
}
