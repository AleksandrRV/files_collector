using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using FilesCollector.App.Services;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App;

/// <summary>The buttons of a <see cref="MessageDialog"/>.</summary>
internal enum MessageDialogButtons
{
    /// <summary>OK.</summary>
    Ok,

    /// <summary>Yes and No; Esc and closing mean No.</summary>
    YesNo,

    /// <summary>Save, Don't save and Cancel; Esc and closing mean Cancel.</summary>
    SaveDiscardCancel
}

/// <summary>What the user answered.</summary>
internal enum MessageDialogResult
{
    /// <summary>OK, Yes or Save.</summary>
    Primary,

    /// <summary>No or Don't save.</summary>
    Secondary,

    /// <summary>Cancel, Esc or the close button where they mean "do nothing".</summary>
    Cancel
}

/// <summary>
/// A message box in the colors of the theme (the standard one stays light in the dark theme).
/// Like the standard one, it plays the sound of its kind, Enter presses the main button, Esc
/// the button that does nothing, and Ctrl+C copies the title and the text.
/// </summary>
internal sealed partial class MessageDialog : Window
{
    private readonly string _message;
    private MessageDialogResult _result;
    private Button? _defaultButton;

    private MessageDialog(string title, string message, MessageDialogButtons buttons, DialogSeverity severity)
    {
        InitializeComponent();
        _message = message;
        Title = title;
        MessageText.Text = message;
        AutomationProperties.SetName(this, title);
        var (glyph, brush, name) = severity switch
        {
            DialogSeverity.Information => ("\uE946", "AccentBrush", UiText.Information),
            DialogSeverity.Question => ("\uE9CE", "AccentBrush", UiText.Question),
            DialogSeverity.Error => ("\uEA39", "DangerBrush", UiText.Error),
            _ => ("\uE7BA", "WarningBrush", UiText.Warning)
        };
        IconText.Text = glyph;
        IconText.SetResourceReference(TextBlock.ForegroundProperty, brush);
        AutomationProperties.SetName(IconText, name);

        // The result when the dialog is closed without a button: what Esc means.
        _result = buttons == MessageDialogButtons.YesNo ? MessageDialogResult.Secondary : buttons == MessageDialogButtons.Ok ? MessageDialogResult.Primary : MessageDialogResult.Cancel;
        switch (buttons)
        {
            case MessageDialogButtons.YesNo:
                AddButton(UiText.DialogYes, MessageDialogResult.Primary, isDefault: true, isCancel: false);
                AddButton(UiText.DialogNo, MessageDialogResult.Secondary, isDefault: false, isCancel: true);
                break;
            case MessageDialogButtons.SaveDiscardCancel:
                AddButton(UiText.DialogSave, MessageDialogResult.Primary, isDefault: true, isCancel: false);
                AddButton(UiText.DontSave, MessageDialogResult.Secondary, isDefault: false, isCancel: false);
                AddButton(UiText.Cancel, MessageDialogResult.Cancel, isDefault: false, isCancel: true);
                break;
            default:
                AddButton(UiText.DialogOk, MessageDialogResult.Primary, isDefault: true, isCancel: true);
                break;
        }

        Loaded += (_, _) =>
        {
            _defaultButton?.Focus();
            // A screen reader reads the message when the dialog opens.
            var peer = UIElementAutomationPeer.FromElement(MessageText) ?? UIElementAutomationPeer.CreatePeerForElement(MessageText);
            peer?.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        };
        AutomationProperties.SetLiveSetting(MessageText, AutomationLiveSetting.Assertive);
        _ = NativeMethods.MessageBeep(severity switch
        {
            DialogSeverity.Information => NativeMethods.MbIconInformation,
            DialogSeverity.Question => NativeMethods.MbIconQuestion,
            DialogSeverity.Error => NativeMethods.MbIconError,
            _ => NativeMethods.MbIconWarning
        });
    }

    /// <summary>
    /// Shows the message over the active window. Before the main window is shown, or while the
    /// application shuts down, the standard message box is used: a window opened then would
    /// become the main window, and closing it would end the program.
    /// </summary>
    public static MessageDialogResult Show(string title, string message, MessageDialogButtons buttons, DialogSeverity severity)
    {
        var application = Application.Current;
        var owner = DialogOwner.Find();
        if (application is null || application.Dispatcher.HasShutdownStarted || application.MainWindow is not { IsLoaded: true } || owner is null)
        {
            return ShowStandard(title, message, buttons, severity);
        }

        MessageDialog dialog;
        try
        {
            dialog = new MessageDialog(title, message, buttons, severity) { Owner = owner };
        }
        catch (Exception exception) when (exception is InvalidOperationException or System.Windows.Markup.XamlParseException)
        {
            return ShowStandard(title, message, buttons, severity);
        }

        dialog.ShowDialog();
        return dialog._result;
    }

    private void AddButton(string text, MessageDialogResult result, bool isDefault, bool isCancel)
    {
        var button = new Button
        {
            Content = text,
            MinWidth = 96,
            Margin = new Thickness(ButtonsPanel.Children.Count == 0 ? 0 : 8, 0, 0, 0),
            IsDefault = isDefault,
            IsCancel = isCancel
        };
        if (isDefault)
        {
            button.SetResourceReference(StyleProperty, "AccentButtonStyle");
            _defaultButton = button;
        }

        button.Click += (_, _) =>
        {
            _result = result;
            DialogResult = true;
        };
        ButtonsPanel.Children.Add(button);
    }

    /// <summary>Ctrl+C copies the title and the text, as in the standard message box.</summary>
    private void OnKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.C && Keyboard.Modifiers == ModifierKeys.Control)
        {
            _ = new WpfClipboardService().TrySetText($"{Title}{Environment.NewLine}{Environment.NewLine}{_message}");
            e.Handled = true;
        }
    }

    private static MessageDialogResult ShowStandard(string title, string message, MessageDialogButtons buttons, DialogSeverity severity)
    {
        var image = severity switch
        {
            DialogSeverity.Information => MessageBoxImage.Information,
            DialogSeverity.Question => MessageBoxImage.Question,
            DialogSeverity.Error => MessageBoxImage.Error,
            _ => MessageBoxImage.Warning
        };
        var standardButtons = buttons switch
        {
            MessageDialogButtons.YesNo => MessageBoxButton.YesNo,
            MessageDialogButtons.SaveDiscardCancel => MessageBoxButton.YesNoCancel,
            _ => MessageBoxButton.OK
        };
        var owner = DialogOwner.Find();
        var answer = owner is not null
            ? MessageBox.Show(owner, message, title, standardButtons, image)
            : MessageBox.Show(message, title, standardButtons, image);
        return answer switch
        {
            MessageBoxResult.Yes or MessageBoxResult.OK => MessageDialogResult.Primary,
            MessageBoxResult.No => MessageDialogResult.Secondary,
            _ => buttons == MessageDialogButtons.YesNo ? MessageDialogResult.Secondary : MessageDialogResult.Cancel
        };
    }
}
