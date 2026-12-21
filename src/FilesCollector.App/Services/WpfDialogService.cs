using System.Windows;
using FilesCollector.Core.Secrets;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App.Services;

/// <summary>
/// Messages and questions (<see cref="MessageDialog"/>, in the colors of the theme), the text
/// input dialog and the secrets warning, owned by the active window.
/// </summary>
internal sealed class WpfDialogService : IDialogService
{
    public void ShowMessage(string title, string message, DialogSeverity severity = DialogSeverity.Warning)
    {
        MessageDialog.Show(title, message, MessageDialogButtons.Ok, severity);
    }

    public bool Confirm(string title, string message, DialogSeverity severity = DialogSeverity.Question)
    {
        return MessageDialog.Show(title, message, MessageDialogButtons.YesNo, severity) == MessageDialogResult.Primary;
    }

    public UnsavedChangesDecision AskToSaveChanges(string title, string message)
    {
        return MessageDialog.Show(title, message, MessageDialogButtons.SaveDiscardCancel, DialogSeverity.Warning) switch
        {
            MessageDialogResult.Primary => UnsavedChangesDecision.Save,
            MessageDialogResult.Secondary => UnsavedChangesDecision.Discard,
            _ => UnsavedChangesDecision.Cancel
        };
    }

    public string? PromptForText(string title, string prompt, string initialValue, Func<string, string?>? validate = null)
    {
        var dialog = new TextInputDialog(title, prompt, initialValue, validate);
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

    public SecretsDecision AskAboutSecrets(IReadOnlyList<SecretFinding> findings, bool excludeAddsRules)
    {
        var dialog = new SecretsWarningWindow(findings, excludeAddsRules);
        if (DialogOwner.Find() is { } owner)
        {
            dialog.Owner = owner;
        }
        else
        {
            dialog.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        }

        return dialog.ShowDialog() == true ? dialog.Decision : SecretsDecision.Cancel;
    }
}
