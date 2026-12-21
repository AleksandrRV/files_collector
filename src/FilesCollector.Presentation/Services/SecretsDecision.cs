namespace FilesCollector.Presentation.Services;

/// <summary>The answer to "These files may hold secrets" before an export.</summary>
public enum SecretsDecision
{
    /// <summary>The files are left out of this export (and, in the main window, get an "Excluded" rule).</summary>
    ExcludeAndContinue,

    /// <summary>The export includes the files anyway.</summary>
    Continue,

    /// <summary>Nothing is exported (also when the dialog is closed).</summary>
    Cancel
}
