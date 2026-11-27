using System.Windows;

namespace SkyCam.Dialogs.Messages;

/// <summary>The themed input box window; use <see cref="ThemedInputBox"/> to show one.</summary>
internal partial class InputWindow : Window
{
    private readonly Func<string, string?>? _validate;

    public InputWindow(string prompt, string caption, string initial, Func<string, string?>? validate)
    {
        _validate = validate;
        InitializeComponent();
        Title = caption;
        PromptLabel.Content = prompt;
        InputBox.Text = initial;
        InputBox.TextChanged += (_, _) => ErrorText.Visibility = Visibility.Collapsed;
        Loaded += (_, _) =>
        {
            InputBox.Focus();
            InputBox.SelectAll();
        };
        DialogHost.Prepare(this);
    }

    public string Value => InputBox.Text;

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (_validate?.Invoke(InputBox.Text) is { } problem)
        {
            ErrorText.Text = problem;
            ErrorText.Visibility = Visibility.Visible;
            InputBox.Focus();
            return;
        }

        DialogResult = true;
    }
}
