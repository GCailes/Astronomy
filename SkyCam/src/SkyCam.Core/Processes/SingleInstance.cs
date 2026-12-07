using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace SkyCam.Core.Processes;

/// <summary>
/// Keeps one copy of a SkyCam app running per Windows user session. The first copy holds a named mutex; a later
/// copy (or the launcher) sets the app's named "activate" event, and the first copy brings its window forward.
/// </summary>
/// <remarks>
/// <para>
/// Typical use: <c>using var instance = SingleInstance.TryAcquire(SkyCamApps.Viewer);</c>; if that returns null,
/// call <see cref="Activate"/> and exit; otherwise call <see cref="ListenForActivation"/> once the window exists.
/// </para>
/// <para>
/// The names live in the session's <c>Local\</c> namespace, so another user signed in on the same PC has their own
/// copy. The mutex goes when the process ends (even in a crash), so a stale lock can't block the next start.
/// </para>
/// </remarks>
[SupportedOSPlatform("windows")]
public sealed class SingleInstance : IDisposable
{
    private const int AsfwAny = -1;

    private readonly Mutex _mutex;
    private readonly EventWaitHandle _activate;
    private RegisteredWaitHandle? _wait;
    private bool _disposed;

    private SingleInstance(Mutex mutex, EventWaitHandle activate)
    {
        _mutex = mutex;
        _activate = activate;
    }

    /// <summary>Claims <paramref name="app"/> for this process, or returns null if another copy already has it.</summary>
    public static SingleInstance? TryAcquire(string app)
    {
        var mutex = new Mutex(initiallyOwned: true, MutexName(app), out var createdNew);
        if (!createdNew)
        {
            mutex.Dispose();
            return null;
        }

        return new SingleInstance(mutex, OpenEvent(app));
    }

    /// <summary>True if a copy of <paramref name="app"/> is running in this session.</summary>
    public static bool IsRunning(string app)
    {
        if (!Mutex.TryOpenExisting(MutexName(app), out var mutex))
        {
            return false;
        }

        mutex.Dispose();
        return true;
    }

    /// <summary>
    /// The first app in <see cref="SkyCamApps.ConflictsWith"/> that is running now, or null. An app checks this after
    /// claiming its own name, so two conflicting apps starting at the same moment can't both get past it.
    /// </summary>
    public static string? RunningConflict(string app) => SkyCamApps.ConflictsWith(app).FirstOrDefault(IsRunning);

    /// <summary>
    /// Asks the running copy of <paramref name="app"/> to bring its window forward. Call from the process the user
    /// just started (it may hand the foreground on; Windows refuses that to a background process).
    /// </summary>
    public static void Activate(string app)
    {
        AllowSetForegroundWindow(AsfwAny);
        using var activate = OpenEvent(app);
        activate.Set();
    }

    /// <summary>
    /// Calls <paramref name="onActivate"/> (on a thread-pool thread) each time another copy or the launcher asks this
    /// one to come forward, including a request made before this was called.
    /// </summary>
    public void ListenForActivation(Action onActivate)
    {
        ArgumentNullException.ThrowIfNull(onActivate);
        ObjectDisposedException.ThrowIf(_disposed, this);
        _wait?.Unregister(null);
        _wait = ThreadPool.RegisterWaitForSingleObject(_activate, (_, _) => onActivate(), null, Timeout.Infinite, executeOnlyOnce: false);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _wait?.Unregister(null);
        try
        {
            _mutex.ReleaseMutex();
        }
        catch (ApplicationException)
        {
            // Released from another thread than the one that took it; closing the handle below frees it anyway.
        }

        _mutex.Dispose();
        _activate.Dispose();
    }

    internal static string MutexName(string app) => $@"Local\SkyCam.{Check(app)}.Instance";

    internal static string EventName(string app) => $@"Local\SkyCam.{Check(app)}.Activate";

    private static EventWaitHandle OpenEvent(string app) => new(false, EventResetMode.AutoReset, EventName(app));

    private static string Check(string app)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(app);
        if (!app.All(char.IsAsciiLetterOrDigit))
        {
            throw new ArgumentException($"App name '{app}' must be letters and digits only.", nameof(app));
        }

        return app;
    }

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool AllowSetForegroundWindow(int processId);
}

/// <summary>The single-instance names of the SkyCam apps (see <see cref="SingleInstance"/>).</summary>
public static class SkyCamApps
{
    public const string Live = "App";
    public const string Viewer = "Viewer";
    public const string Simulator = "Simulator";
    public const string Recorder = "Recorder";
    public const string Launcher = "Launcher";

    /// <summary>The name shown to the user, e.g. "Live view".</summary>
    public static string DisplayName(string app) => app switch
    {
        Live => "Live view",
        _ => app,
    };

    /// <summary>
    /// The apps that must not run at the same time as <paramref name="app"/>: Live view and the Recorder both use the
    /// camera, and only one program can have it.
    /// </summary>
    public static IReadOnlyList<string> ConflictsWith(string app) => app switch
    {
        Live => [Recorder],
        Recorder => [Live],
        _ => [],
    };

    /// <summary>What to tell the user when <paramref name="app"/> can't start because <paramref name="running"/> is.</summary>
    public static string ConflictMessage(string app, string running) =>
        $"{DisplayName(app)} can't start while {InSentence(running)} is running: both use the camera, and only one " +
        $"program can have it at a time. Close {InSentence(running)} first, then try again.";

    // "the Recorder", but "Live view" (a name, not a thing).
    private static string InSentence(string app) => app == Live ? DisplayName(app) : "the " + DisplayName(app);
}
