using FilesCollector.Presentation.Localization;

namespace FilesCollector.Presentation.Services;

/// <param name="Description">The name shown in the file type list, for example "JSON preset (*.json)".</param>
/// <param name="Patterns">Wildcard patterns, for example "*.json".</param>
public sealed record FileTypeFilter(string Description, IReadOnlyList<string> Patterns)
{
    public static FileTypeFilter AllFiles => new(UiText.AllFilesFilter, ["*.*"]);
}

/// <summary>The system dialogs for choosing folders and files; called on the UI thread.</summary>
public interface IFilePickerService
{
    /// <returns>The chosen folder, or <see langword="null"/> when the user cancels.</returns>
    string? PickFolder(string title, string? initialDirectory);

    /// <returns>The chosen existing file, or <see langword="null"/> when the user cancels.</returns>
    string? PickFileToOpen(string title, IReadOnlyList<FileTypeFilter> filters, string? initialDirectory = null, string? initialFileName = null);

    /// <returns>The chosen path, or <see langword="null"/> when the user cancels.</returns>
    string? PickFileToSave(string title, IReadOnlyList<FileTypeFilter> filters, string suggestedFileName);
}
