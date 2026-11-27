using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace SkyCam.Dialogs.Messages;

/// <summary>The themed message box window; use <see cref="ThemedMessageBox"/> to show one.</summary>
internal partial class MessageWindow : Window
{
    private readonly MessageBoxResult _closeResult;

    public MessageWindow(string text, string caption, MessageBoxButton buttons, MessageBoxImage image, MessageBoxResult defaultResult)
    {
        InitializeComponent();
        Title = caption;
        MessageText.Text = text;
        ShowIcon(image);

        var choices = ThemedMessageBox.ButtonsFor(buttons);
        _closeResult = ThemedMessageBox.CloseResultFor(buttons);
        Result = _closeResult;
        var focus = choices.Contains(defaultResult) ? defaultResult : choices[0];
        foreach (var choice in choices)
        {
            var button = new Button
            {
                Content = ThemedMessageBox.LabelFor(choice),
                MinWidth = 88,
                Margin = new Thickness(8, 0, 0, 0),
                IsDefault = choice == focus,
                IsCancel = choice == _closeResult && choices.Contains(_closeResult),
            };
            System.Windows.Automation.AutomationProperties.SetAutomationId(button, choice.ToString());
            button.Click += (_, _) =>
            {
                Result = choice;
                DialogResult = true;
            };
            Buttons.Children.Add(button);
            if (choice == focus)
            {
                Loaded += (_, _) => button.Focus();
            }
        }

        // Ctrl+C copies the whole message when nothing is selected, as the Windows message box does.
        CommandBindings.Add(new CommandBinding(ApplicationCommands.Copy, (_, e) =>
        {
            Clipboard.SetText(MessageText.SelectionLength > 0 ? MessageText.SelectedText : $"{caption}\n\n{text}");
            e.Handled = true;
        }));
        InputBindings.Add(new KeyBinding(ApplicationCommands.Copy, Key.C, ModifierKeys.Control));

        DialogHost.Prepare(this);
    }

    /// <summary>The button pressed; closing the window counts as Cancel (or No / OK when there is no Cancel).</summary>
    public MessageBoxResult Result { get; private set; }

    private void ShowIcon(MessageBoxImage image)
    {
        // MessageBoxImage has aliases (Error = Hand = Stop, Warning = Exclamation, Information = Asterisk).
        var icon = image switch
        {
            MessageBoxImage.Error => ErrorIcon,
            MessageBoxImage.Warning => WarningIcon,
            MessageBoxImage.Question => QuestionIcon,
            MessageBoxImage.Information => InfoIcon,
            _ => null,
        };
        if (icon is null)
        {
            IconBox.Visibility = Visibility.Collapsed;
        }
        else
        {
            icon.Visibility = Visibility.Visible;
        }
    }
}
