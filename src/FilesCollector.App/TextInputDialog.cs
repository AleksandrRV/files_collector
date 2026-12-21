using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using FilesCollector.Presentation.Localization;

namespace FilesCollector.App;

/// <summary>
/// Asks for a line of text, for example a preset name. With a check, the reason a text cannot
/// be used shows under the box as it is typed, and OK stays disabled until the text can be used.
/// </summary>
public sealed class TextInputDialog : Window
{
    private readonly TextBox _textBox;
    private readonly TextBlock _errorText;
    private readonly Button _confirmButton;
    private readonly Func<string, string?>? _validate;

    public TextInputDialog(string title, string prompt, string initialValue, Func<string, string?>? validate = null)
    {
        _validate = validate;
        Title = title;
        Width = 440;
        SizeToContent = SizeToContent.Height;
        MinWidth = 360;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        ShowInTaskbar = false;
        // The UI tests find the dialog by this id (the title is translated).
        AutomationProperties.SetAutomationId(this, "TextInputDialog");
        SetResourceReference(BackgroundProperty, "AppBackgroundBrush");

        var promptText = new TextBlock { Text = prompt, TextWrapping = TextWrapping.Wrap };
        promptText.SetResourceReference(TextBlock.ForegroundProperty, "TextPrimaryBrush");

        _textBox = new TextBox
        {
            Text = initialValue,
            MinWidth = 300,
            Margin = new Thickness(0, 8, 0, 4)
        };
        AutomationProperties.SetName(_textBox, prompt);
        _textBox.TextChanged += (_, _) => Validate();

        _errorText = new TextBlock
        {
            Margin = new Thickness(0, 0, 0, 8),
            MinHeight = 18,
            TextWrapping = TextWrapping.Wrap
        };
        _errorText.SetResourceReference(TextBlock.ForegroundProperty, "DangerBrush");
        AutomationProperties.SetLiveSetting(_errorText, AutomationLiveSetting.Polite);

        _confirmButton = new Button
        {
            Content = UiText.DialogOk,
            MinWidth = 84,
            IsDefault = true
        };
        _confirmButton.Click += OnConfirmClick;

        var cancelButton = new Button
        {
            Content = UiText.Cancel,
            MinWidth = 84,
            Margin = new Thickness(8, 0, 0, 0),
            IsCancel = true
        };

        var buttons = new StackPanel
        {
            HorizontalAlignment = HorizontalAlignment.Right,
            Orientation = Orientation.Horizontal
        };
        buttons.Children.Add(_confirmButton);
        buttons.Children.Add(cancelButton);

        var panel = new StackPanel
        {
            Margin = new Thickness(16)
        };
        panel.Children.Add(promptText);
        panel.Children.Add(_textBox);
        panel.Children.Add(_errorText);
        panel.Children.Add(buttons);
        Content = panel;

        Loaded += (_, _) =>
        {
            _textBox.Focus();
            _textBox.SelectAll();
        };
        Validate();
    }

    public string Value => _textBox.Text;

    /// <summary>Shows why the text cannot be used; an empty box is not called an error until something was typed.</summary>
    private bool Validate()
    {
        var error = _validate?.Invoke(_textBox.Text);
        _confirmButton.IsEnabled = error is null;
        _errorText.Text = error is not null && (_textBox.Text.Length > 0 || IsLoaded) ? error : string.Empty;
        _textBox.ToolTip = string.IsNullOrEmpty(_errorText.Text) ? null : _errorText.Text;
        return error is null;
    }

    private void OnConfirmClick(object sender, RoutedEventArgs e)
    {
        if (Validate())
        {
            DialogResult = true;
        }
    }
}
