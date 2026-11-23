using System.Windows;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using SkyCam.App.Services;
using SkyCam.App.ViewModels;
using SkyCam.Core.Sources;

namespace SkyCam.App;

/// <summary>Composition root: builds the host and service container, then shows the main window.</summary>
public partial class App : Application
{
    private IHost? _host;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var builder = Host.CreateApplicationBuilder(e.Args);
        var options = new AppOptions();
        builder.Configuration.Bind(options);

        builder.Services.AddSingleton(options);
        builder.Services.AddSingleton(TimeProvider.System);
        builder.Services.AddSingleton<IFrameSourceFactory, FrameSourceFactory>();
        builder.Services.AddSingleton<IFileDialogService, WpfFileDialogService>();
        builder.Services.AddSingleton<IFramePreviewRenderer, FramePreviewRenderer>();
        builder.Services.AddSingleton<MainViewModel>();
        builder.Services.AddSingleton<MainWindow>();

        _host = builder.Build();

        var window = _host.Services.GetRequiredService<MainWindow>();
        MainWindow = window;
        window.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _host?.Dispose();
        base.OnExit(e);
    }
}
