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
    public void Live_view_has_its_display_name()
    {
        Assert.Equal("Live view", SkyCamApps.DisplayName(SkyCamApps.Live));
        Assert.Equal("Viewer", SkyCamApps.DisplayName(SkyCamApps.Viewer));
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
