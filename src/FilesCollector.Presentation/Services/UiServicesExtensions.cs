namespace FilesCollector.Presentation.Services;

public static class UiServicesExtensions
{
    /// <summary>
    /// Opens a file with its application or a folder in Explorer. A missing path or a shell
    /// failure (for example, no application is associated with ".md") is shown in a message,
    /// never thrown: opening a file must not bring the application down.
    /// </summary>
    public static void OpenInShell(this UiServices ui, string path)
    {
        ArgumentNullException.ThrowIfNull(ui);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (!File.Exists(path) && !Directory.Exists(path))
        {
            ui.Dialogs.ShowMessage("Files Collector", $"The file or folder no longer exists:{Environment.NewLine}{path}");
            return;
        }

        if (!ui.Shell.TryOpen(path, out var error))
        {
            ui.Dialogs.ShowMessage("Files Collector", $"The file could not be opened:{Environment.NewLine}{path}{Environment.NewLine}{Environment.NewLine}{error}");
        }
    }
}
