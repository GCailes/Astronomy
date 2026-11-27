using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using SkyCam.Dialogs.Messages;

namespace SkyCam.Dialogs.Files;

/// <summary>
/// The themed file browser window used by <see cref="ThemedOpenFileDialog"/>, <see cref="ThemedSaveFileDialog"/> and
/// <see cref="ThemedFolderDialog"/>. Shows places on the left and the folder's contents on the right; the name box,
/// type filter and OK button follow the Windows dialogs. All logic is in <see cref="FileBrowserModel"/>.
/// </summary>
internal partial class FileBrowserWindow : Window
{
    private readonly FileBrowserModel _model;
    private readonly string? _startFolder;
    private bool _syncingPlaces;

    public FileBrowserWindow(FileBrowserModel model, string title, string? startFolder, IEnumerable<Place> places)
    {
        _model = model;
        _startFolder = startFolder;
        InitializeComponent();
        DataContext = model;
        Title = title;
        PlacesList.ItemsSource = places.ToList();

        var folderMode = model.Mode == FileBrowserMode.Folder;
        OkButton.Content = model.Mode switch
        {
            FileBrowserMode.Save => "_Save",
            FileBrowserMode.Folder => "_Select folder",
            _ => "_Open",
        };
        NameLabel.Content = folderMode ? "_Folder:" : "File _name:";
        AutomationProperties_SetName(NameBox, folderMode ? "Folder" : "File name");
        FilterBox.Visibility = model.Filters.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EntriesGrid.SelectionMode = model.Multiselect ? DataGridSelectionMode.Extended : DataGridSelectionMode.Single;
        EntriesGrid.Columns[0].SortDirection = ListSortDirection.Ascending;

        model.PropertyChanged += OnModelChanged;
        InputBindings.Add(new KeyBinding(new RelayCommand(_model.GoBack), Key.Left, ModifierKeys.Alt));
        InputBindings.Add(new KeyBinding(new RelayCommand(_model.GoForward), Key.Right, ModifierKeys.Alt));
        InputBindings.Add(new KeyBinding(new RelayCommand(_model.GoUp), Key.Up, ModifierKeys.Alt));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => _model.Refresh()), Key.F5, ModifierKeys.None));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => FocusAll(AddressBox)), Key.L, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => FocusAll(AddressBox)), Key.D, ModifierKeys.Alt));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => FocusAll(SearchBox)), Key.F, ModifierKeys.Control));
        InputBindings.Add(new KeyBinding(new RelayCommand(() => FocusAll(SearchBox)), Key.E, ModifierKeys.Control));

        DialogHost.Prepare(this);
        Loaded += OnLoaded;
        Closed += (_, _) => model.PropertyChanged -= OnModelChanged;
    }

    /// <summary>The chosen paths once the window closed with OK.</summary>
    public IReadOnlyList<string> Result { get; private set; } = [];

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        _model.Navigate(_startFolder);
        UpdateStatus();
        if (_model.Mode == FileBrowserMode.Folder)
        {
            EntriesGrid.Focus();
        }
        else
        {
            NameBox.Focus();
            var stem = Path.GetFileNameWithoutExtension(_model.FileNameText);
            NameBox.Select(0, _model.Mode == FileBrowserMode.Save ? stem.Length : NameBox.Text.Length);
        }
    }

    private void OnModelChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(FileBrowserModel.Entries):
                ScrollToTop();
                UpdateStatus();
                break;
            case nameof(FileBrowserModel.Message) or nameof(FileBrowserModel.IsLoading):
                UpdateStatus();
                break;
            case nameof(FileBrowserModel.CurrentFolder):
                SyncPlaces();
                break;
        }
    }

    private void UpdateStatus()
    {
        var count = _model.Entries.Count;
        if (_model.Message is { } message)
        {
            StatusText.Text = message;
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.Error");
        }
        else
        {
            StatusText.Text = _model.IsLoading ? "Loadingâ€¦" : count == 1 ? "1 item" : $"{count:N0} items";
            StatusText.SetResourceReference(TextBlock.ForegroundProperty, "Theme.SecondaryText");
        }

        EmptyText.Text = _model.SearchText.Length > 0 ? "No items match your search." : "This folder is empty.";
        EmptyText.Visibility = count == 0 && !_model.IsLoading && _model.Message is null ? Visibility.Visible : Visibility.Collapsed;
    }

    /// <summary>Highlights the place that matches the current folder, if any.</summary>
    private void SyncPlaces()
    {
        _syncingPlaces = true;
        try
        {
            PlacesList.SelectedItem = PlacesList.Items.OfType<Place>()
                .FirstOrDefault(p => string.Equals(p.Path?.TrimEnd('\\'), _model.CurrentFolder?.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            _syncingPlaces = false;
        }
    }

    private void ScrollToTop()
    {
        if (EntriesGrid.Items.Count > 0)
        {
            EntriesGrid.ScrollIntoView(EntriesGrid.Items[0]);
        }
    }

    private void OnSorting(object sender, DataGridSortingEventArgs e)
    {
        // Our own comparer keeps folders above files and sorts names naturally, which the DataGrid's own sort cannot.
        e.Handled = true;
        var column = e.Column.SortMemberPath switch
        {
            nameof(FileEntry.Modified) => FileColumn.Modified,
            nameof(FileEntry.TypeText) => FileColumn.Type,
            nameof(FileEntry.Size) => FileColumn.Size,
            _ => FileColumn.Name,
        };
        var direction = e.Column.SortDirection == ListSortDirection.Ascending ? ListSortDirection.Descending : ListSortDirection.Ascending;
        foreach (var c in EntriesGrid.Columns)
        {
            c.SortDirection = null;
        }

        e.Column.SortDirection = direction;
        _model.Sort = new FileEntryComparer(column, direction);
    }

    private IReadOnlyList<FileEntry> SelectedEntries() => EntriesGrid.SelectedItems.OfType<FileEntry>().ToList();

    private void OnEntrySelectionChanged(object sender, SelectionChangedEventArgs e) => _model.OnSelectionChanged(SelectedEntries());

    private void OnEntryDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || ItemUnder(e.OriginalSource as DependencyObject) is not { } entry)
        {
            return;
        }

        e.Handled = true;
        if (entry.IsContainer)
        {
            _model.Navigate(entry.FullPath);
        }
        else
        {
            Finish(_model.Accept([entry]));
        }
    }

    private void OnGridKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Enter:
                e.Handled = true;
                var selected = SelectedEntries();
                if (selected is [{ IsContainer: true } folder])
                {
                    _model.Navigate(folder.FullPath);
                }
                else
                {
                    Finish(_model.Accept(selected));
                }

                break;
            case Key.Back:
                e.Handled = true;
                _model.GoUp();
                break;
        }
    }

    private void OnOk(object sender, RoutedEventArgs e) => Finish(_model.Accept(SelectedEntries()));

    private void Finish(AcceptOutcome outcome)
    {
        switch (outcome.Kind)
        {
            case AcceptKind.Accept:
                Result = outcome.Paths;
                DialogResult = true;
                break;
            case AcceptKind.ConfirmOverwrite:
                if (ThemedMessageBox.Show(this, outcome.Message ?? string.Empty, "Confirm Save As", MessageBoxButton.YesNo, MessageBoxImage.Warning, MessageBoxResult.No) == MessageBoxResult.Yes)
                {
                    Result = outcome.Paths;
                    DialogResult = true;
                }

                break;
            case AcceptKind.Navigated:
                EntriesGrid.Focus();
                break;
            case AcceptKind.Error:
                FocusAll(NameBox);
                break;
        }
    }

    private void OnAddressKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Enter)
        {
            e.Handled = true;
            var text = AddressBox.Text.Trim().Trim('"');
            var target = text.Length == 0 || string.Equals(text, FileBrowserModel.ThisPcName, StringComparison.OrdinalIgnoreCase)
                ? null
                : Environment.ExpandEnvironmentVariables(text);
            if (target is not null && target.Length == 2 && target[1] == ':')
            {
                target += Path.DirectorySeparatorChar;
            }

            if (_model.Navigate(target))
            {
                EntriesGrid.Focus();
            }
        }
        else if (e.Key == Key.Escape)
        {
            e.Handled = true;
            AddressBox.Text = _model.AddressText;
            EntriesGrid.Focus();
        }
    }

    private void OnAddressLostFocus(object sender, KeyboardFocusChangedEventArgs e) => AddressBox.Text = _model.AddressText;

    private void OnPlaceSelected(object sender, SelectionChangedEventArgs e)
    {
        if (!_syncingPlaces && PlacesList.SelectedItem is Place place)
        {
            _model.Navigate(place.Path);
        }
    }

    private void OnBack(object sender, RoutedEventArgs e) => _model.GoBack();

    private void OnForward(object sender, RoutedEventArgs e) => _model.GoForward();

    private void OnUp(object sender, RoutedEventArgs e) => _model.GoUp();

    private void OnRefresh(object sender, RoutedEventArgs e) => _model.Refresh();

    private async void OnNewFolder(object sender, RoutedEventArgs e)
    {
        if (_model.CurrentFolder is not { } parent)
        {
            return;
        }

        var name = ThemedInputBox.Show(this, "Name of the new folder:", "New folder", UniqueName(parent, "New folder"), ValidateFolderName);
        if (string.IsNullOrWhiteSpace(name))
        {
            return;
        }

        var path = Path.Combine(parent, name.Trim());
        try
        {
            Directory.CreateDirectory(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            _model.Message = $"Couldn't create \"{name}\": {ex.Message}";
            return;
        }

        await _model.Refresh();
        if (_model.Entries.FirstOrDefault(x => string.Equals(x.FullPath, path, StringComparison.OrdinalIgnoreCase)) is { } created)
        {
            EntriesGrid.SelectedItem = created;
            EntriesGrid.ScrollIntoView(created);
            EntriesGrid.Focus();
        }
    }

    private static string? ValidateFolderName(string name)
    {
        name = name.Trim();
        if (name.Length == 0)
        {
            return "Type a name.";
        }

        return name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || name is "." or ".."
            ? "A folder name can't contain any of these characters: \\ / : * ? \" < > |"
            : null;
    }

    private static string UniqueName(string parent, string stem)
    {
        var name = stem;
        for (var i = 2; Directory.Exists(Path.Combine(parent, name)) || File.Exists(Path.Combine(parent, name)); i++)
        {
            name = $"{stem} ({i})";
        }

        return name;
    }

    private static FileEntry? ItemUnder(DependencyObject? element)
    {
        for (; element is not null; element = element is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetParent(element) : LogicalTreeHelper.GetParent(element))
        {
            if (element is DataGridRow row)
            {
                return row.Item as FileEntry;
            }

            if (element is System.Windows.Controls.Primitives.DataGridColumnHeader or System.Windows.Controls.Primitives.ScrollBar)
            {
                return null;
            }
        }

        return null;
    }

    private static void FocusAll(TextBox box)
    {
        box.Focus();
        box.SelectAll();
    }

    private static void AutomationProperties_SetName(DependencyObject element, string name) =>
        System.Windows.Automation.AutomationProperties.SetName(element, name);

    private sealed class RelayCommand(Action execute) : ICommand
    {
        public event EventHandler? CanExecuteChanged
        {
            add { }
            remove { }
        }

        public bool CanExecute(object? parameter) => true;

        public void Execute(object? parameter) => execute();
    }
}
