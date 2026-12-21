using FilesCollector.Core.Secrets;

namespace FilesCollector.Presentation.Services;

/// <summary>
/// Modal messages and questions. Every method blocks until the user answers and is called
/// on the UI thread.
/// </summary>
public interface IDialogService
{
    void ShowMessage(string title, string message, DialogSeverity severity = DialogSeverity.Warning);

    /// <summary>A yes/no question.</summary>
    /// <returns>True only when the user answers "Yes".</returns>
    bool Confirm(string title, string message, DialogSeverity severity = DialogSeverity.Question);

    /// <summary>A yes/no/cancel question: Yes saves, No discards, Cancel (or closing the dialog) cancels.</summary>
    UnsavedChangesDecision AskToSaveChanges(string title, string message);

    /// <summary>
    /// Shows the files of an export that may hold secrets and asks whether to leave them out,
    /// export them anyway, or cancel the export.
    /// </summary>
    /// <param name="findings">The files and what was found in them (never the secret itself).</param>
    /// <param name="excludeAddsRules">Whether "Exclude and continue" also gives the files an "Excluded" rule (main window exports).</param>
    SecretsDecision AskAboutSecrets(IReadOnlyList<SecretFinding> findings, bool excludeAddsRules);

    /// <summary>Asks for a line of text, for example a preset name.</summary>
    /// <param name="title">The title of the dialog.</param>
    /// <param name="prompt">The text above the box.</param>
    /// <param name="initialValue">The text the box starts with.</param>
    /// <param name="validate">
    /// Why a text cannot be used (<see langword="null"/>: it can). The reason shows in the
    /// dialog as the text is typed, and the dialog cannot be confirmed with such a text.
    /// </param>
    /// <returns>The text, or <see langword="null"/> when the user cancels.</returns>
    string? PromptForText(string title, string prompt, string initialValue, Func<string, string?>? validate = null);
}
