using System.ComponentModel;
using System.Windows;
using SkyCam.App.ViewModels;

namespace SkyCam.App;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly AppOptions _options;
    private bool _closingHandled;

    public MainWindow(MainViewModel viewModel, AppOptions options)
    {
        InitializeComponent();
        _viewModel = viewModel;
        _options = options;
        DataContext = viewModel;
        viewModel.ApplyStartupOptions(options);
        Loaded += OnLoaded;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (_options.AutoStart)
        {
            await _viewModel.StartAsync();
        }
    }

    protected override async void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_closingHandled)
        {
            return;
        }

        // Stop the source cleanly (releases the camera) before the window goes.
        e.Cancel = true;
        _closingHandled = true;
        await _viewModel.DisposeAsync();
        Close();
    }
}
