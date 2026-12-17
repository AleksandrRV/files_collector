using System.Windows;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App.Services;

/// <summary>Message boxes and the text input dialog, owned by the active window.</summary>
internal sealed class WpfDialogService : IDialogService
{
    public void ShowMessage(string title, string message, DialogSeverity severity = DialogSeverity.Warning)
    {
        Show(message, title, MessageBoxButton.OK, ToImage(severity));
    }

    public bool Confirm(string title, string message, DialogSeverity severity = DialogSeverity.Question)
    {
        return Show(message, title, MessageBoxButton.YesNo, ToImage(severity)) == MessageBoxResult.Yes;
    }

    public UnsavedChangesDecision AskToSaveChanges(string title, string message)
    {
        return Show(message, title, MessageBoxButton.YesNoCancel, MessageBoxImage.Warning) switch
        {
            MessageBoxResult.Yes => UnsavedChangesDecision.Save,
            MessageBoxResult.No => UnsavedChangesDecision.Discard,
            _ => UnsavedChangesDecision.Cancel
        };
    }

    public string? PromptForText(string title, string prompt, string initialValue)
    {
        var dialog = new TextInputDialog(title, prompt, initialValue);
        if (DialogOwner.Find() is { } owner)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true ? dialog.Value : null;
    }

    private static MessageBoxResult Show(string message, string title, MessageBoxButton buttons, MessageBoxImage image)
    {
        return DialogOwner.Find() is { } owner
            ? MessageBox.Show(owner, message, title, buttons, image)
            : MessageBox.Show(message, title, buttons, image);
    }

    private static MessageBoxImage ToImage(DialogSeverity severity)
    {
        return severity switch
        {
            DialogSeverity.Information => MessageBoxImage.Information,
            DialogSeverity.Question => MessageBoxImage.Question,
            DialogSeverity.Error => MessageBoxImage.Error,
            _ => MessageBoxImage.Warning
        };
    }
}
