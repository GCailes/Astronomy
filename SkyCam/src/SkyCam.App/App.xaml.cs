using System.Diagnostics;
using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SkyCam.App.Services;
using SkyCam.App.ViewModels;
using SkyCam.Capture.FlashCap.Devices;
using SkyCam.Core.Devices;
using SkyCam.Core.Processes;
using SkyCam.Dialogs.Messages;
using SkyCam.Core.Sources;
using SkyCam.Presentation;
using SkyCam.Presentation.Theming;

namespace SkyCam.App;

/// <summary>Composition root: builds the host and service container, then shows the main window.</summary>
public partial class App : Application
{
    private IHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        CrashLog.Install(this);
        base.OnStartup(e);
        if (!SingleInstanceApp.Claim(this, SkyCamApps.Live))
        {
            Shutdown();
            return;
        }

        var builder = Host.CreateApplicationBuilder(e.Args);
        var options = new AppOptions();
        builder.Configuration.Bind(options);
        ThemeManager.Instance.Initialize(this, options.Theme);

        // Live view and the Recorder both use the camera: refuse to start while the Recorder runs (it is shown instead).
        if (SingleInstance.RunningConflict(SkyCamApps.Live) is { } running)
        {
            ThemedMessageBox.ShowSafely(null, SkyCamApps.ConflictMessage(SkyCamApps.Live, running), "SkyCam", MessageBoxButton.OK, MessageBoxImage.Warning);
            SingleInstance.Activate(running);
            Shutdown();
            return;
        }

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IFrameSourceFactory, FrameSourceFactory>();
        builder.Services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        builder.Services.AddSingleton<IFramePreviewRenderer, FramePreviewRenderer>();
        builder.Services.AddSingleton<ICameraDeviceEnumerator, DirectShowCameraEnumerator>();
        builder.Services.AddSingleton<ICameraSelectionStore, CameraSelectionStore>();
        builder.Services.AddSingleton<IRecorderFactory, ContinuousRecorderFactory>();
        builder.Services.AddSingleton<ILiveSettingsStore>(new LiveSettingsStore());
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainWindow>();

        _host = builder.Build();

        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // The container holds IAsyncDisposable-only services (MainViewModel), which a synchronous
        // Dispose refuses to dispose. MainWindow has normally stopped the view model already, so this
        // completes at once; the timeout only guards an exit that skipped the window's shutdown.
        try
        {
            if (_host is IAsyncDisposable host && !host.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(5)))
            {
                Trace.TraceWarning("Host did not dispose within 5 s; exiting anyway.");
            }
        }
        catch (Exception ex)
        {
            Trace.TraceError($"Error disposing the host on exit: {ex}");
        }

        _host = null;
        base.OnExit(e);
    }
}
