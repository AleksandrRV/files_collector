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

    /// <summary>Asks for a line of text, for example a preset name.</summary>
    /// <returns>The text, or <see langword="null"/> when the user cancels.</returns>
    string? PromptForText(string title, string prompt, string initialValue);
}
