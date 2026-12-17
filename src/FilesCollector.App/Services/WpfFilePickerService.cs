using FilesCollector.Presentation.Services;
using Microsoft.Win32;

namespace FilesCollector.App.Services;

/// <summary>The common folder and file dialogs of Windows.</summary>
internal sealed class WpfFilePickerService : IFilePickerService
{
    public string? PickFolder(string title, string? initialDirectory)
    {
        var dialog = new OpenFolderDialog
        {
            Title = title,
            InitialDirectory = ExistingDirectoryOrEmpty(initialDirectory),
            Multiselect = false
        };

        return Show(dialog) ? dialog.FolderName : null;
    }

    public string? PickFileToOpen(string title, IReadOnlyList<FileTypeFilter> filters, string? initialDirectory = null, string? initialFileName = null)
    {
        var dialog = new OpenFileDialog
        {
            Title = title,
            Filter = ToFilterString(filters),
            FileName = initialFileName ?? string.Empty,
            InitialDirectory = ExistingDirectoryOrEmpty(initialDirectory),
            CheckFileExists = true,
            Multiselect = false
        };

        return Show(dialog) ? dialog.FileName : null;
    }

    public string? PickFileToSave(string title, IReadOnlyList<FileTypeFilter> filters, string suggestedFileName)
    {
        var dialog = new SaveFileDialog
        {
            Title = title,
            Filter = ToFilterString(filters),
            FileName = suggestedFileName,
            OverwritePrompt = true
        };

        return Show(dialog) ? dialog.FileName : null;
    }

    /// <summary>"Description|*.a;*.b|..." as the Win32 dialogs expect it.</summary>
    private static string ToFilterString(IReadOnlyList<FileTypeFilter> filters)
    {
        ArgumentNullException.ThrowIfNull(filters);
        return string.Join('|', filters.Select(filter => $"{filter.Description}|{string.Join(';', filter.Patterns)}"));
    }

    private static string ExistingDirectoryOrEmpty(string? directory)
    {
        // A missing initial directory makes the dialog fall back to an arbitrary folder at best.
        return !string.IsNullOrWhiteSpace(directory) && Directory.Exists(directory) ? directory : string.Empty;
    }

    private static bool Show(CommonDialog dialog)
    {
        var owner = DialogOwner.Find();
        return (owner is null ? dialog.ShowDialog() : dialog.ShowDialog(owner)) == true;
    }
}
