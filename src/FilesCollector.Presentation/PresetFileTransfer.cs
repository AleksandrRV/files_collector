using System.Diagnostics.CodeAnalysis;
using System.Security;
using System.Text;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Presets;
using FilesCollector.Presentation.Localization;
using FilesCollector.Presentation.Services;

namespace FilesCollector.Presentation;

/// <summary>Reading and writing preset files (<c>*.preset.json</c>) for import and export, and naming imported presets.</summary>
internal static class PresetFileTransfer
{
    /// <summary>Larger files are refused before they are read.</summary>
    public const long MaxImportFileBytes = 16L * 1024 * 1024;

    /// <summary>Choices of the open and save dialogs, named in the current interface language.</summary>
    public static IReadOnlyList<FileTypeFilter> FileFilters =>
    [
        new(UiText.PresetFileFilter, ["*.json"]),
        FileTypeFilter.AllFiles
    ];

    /// <summary>Writes <paramref name="preset"/> as UTF-8 without a byte order mark.</summary>
    /// <exception cref="IOException">The file could not be written.</exception>
    /// <exception cref="UnauthorizedAccessException">Access to the file was denied.</exception>
    public static void Export(Preset preset, string filePath)
    {
        File.WriteAllText(filePath, PresetExportData.FromPreset(preset).Serialize(), new UTF8Encoding(false));
    }

    /// <summary>
    /// Reads and validates a preset file. On failure <paramref name="error"/> says why, in
    /// words for the user (a validation error lists every problem with its JSON path), and
    /// <paramref name="readException"/> holds the exception when the file could not be read.
    /// </summary>
    public static bool TryRead(
        string filePath,
        [NotNullWhen(true)] out PresetExportData? data,
        [NotNullWhen(false)] out string? error,
        out Exception? readException)
    {
        data = null;
        error = null;
        readException = null;
        try
        {
            var fileInfo = new FileInfo(filePath);
            if (fileInfo.Length > MaxImportFileBytes)
            {
                error = UiText.FilePresetFilesLargerThanNot(DisplayFormat.Size(fileInfo.Length), DisplayFormat.Size(MaxImportFileBytes));
                return false;
            }

            data = PresetExportData.Deserialize(File.ReadAllText(filePath));
            return true;
        }
        catch (InvalidDataException exception)
        {
            error = exception.Message;
            return false;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or SecurityException)
        {
            error = UiText.FileCouldNotRead(exception.Message);
            readException = exception;
            return false;
        }
    }

    /// <summary>
    /// Returns a valid name for an imported preset that no preset in
    /// <paramref name="existingPresets"/> uses. The imported name is sanitized first: a name
    /// that can never pass validation (for example one with "?" or "/") would otherwise make
    /// the numbering loop run forever.
    /// </summary>
    public static string CreateUniqueName(string baseName, IReadOnlyCollection<PresetListItem> existingPresets)
    {
        var trimmed = string.IsNullOrWhiteSpace(baseName) ? UiText.ImportedPreset : FileNames.Sanitize(baseName, "preset");
        if (trimmed.Length > PresetImportValidator.MaxNameLength)
        {
            trimmed = trimmed[..PresetImportValidator.MaxNameLength].TrimEnd();
        }

        if (PresetNameValidator.Validate(trimmed, existingPresets) is null)
        {
            return trimmed;
        }

        for (var index = 2; index <= 10_000; index++)
        {
            var candidate = $"{trimmed} ({index})";
            if (PresetNameValidator.Validate(candidate, existingPresets) is null)
            {
                return candidate;
            }
        }

        return $"{trimmed} ({Guid.NewGuid():N})";
    }
}
