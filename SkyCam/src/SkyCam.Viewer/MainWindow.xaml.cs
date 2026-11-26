using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using SkyCam.Presentation.Theming;
using SkyCam.Viewer.ViewModels;

namespace SkyCam.Viewer;

public partial class MainWindow : Window
{
    private readonly MainViewModel _viewModel;
    private readonly ViewerOptions _options;

    public MainWindow(MainViewModel viewModel, ViewerOptions options)
    {
        InitializeComponent();
        ThemeManager.Instance.Attach(this);
        _viewModel = viewModel;
        _options = options;
        DataContext = viewModel;
        Loaded += OnLoaded;
        PreviewKeyDown += OnPreviewKeyDown;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e) => await _viewModel.InitializeAsync(_options);

    private async void OnTreeSelectionChanged(object sender, RoutedPropertyChangedEventArgs<object> e) =>
        await _viewModel.SelectNodeAsync(e.NewValue);

    private void OnFit(object sender, RoutedEventArgs e) => Viewport.Fit();

    private void OnActualSize(object sender, RoutedEventArgs e) => Viewport.ActualSize();

    private void OnZoomIn(object sender, RoutedEventArgs e) => Viewport.ZoomBy(1.25);

    private void OnZoomOut(object sender, RoutedEventArgs e) => Viewport.ZoomBy(0.8);

    /// <summary>Space, arrows, Home and End drive playback, except while typing or in a list.</summary>
    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.FocusedElement is TextBox or ComboBox or ComboBoxItem or TreeViewItem or TreeView or Selector)
        {
            return;
        }

        ICommand? command = e.Key switch
        {
            Key.Space => _viewModel.PlayPauseCommand,
            Key.Left => _viewModel.StepBackCommand,
            Key.Right => _viewModel.StepForwardCommand,
            Key.Home => _viewModel.FirstCommand,
            Key.End => _viewModel.LastCommand,
            _ => null,
        };

        if (command?.CanExecute(null) == true)
        {
            command.Execute(null);
            e.Handled = true;
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        _viewModel.SaveSettings();
        _viewModel.Dispose();
    }
}
