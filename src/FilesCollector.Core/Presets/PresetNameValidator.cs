using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Localization;

namespace FilesCollector.Core.Presets;

public static class PresetNameValidator
{
    public static string? Validate(string? name, IEnumerable<PresetListItem> existingPresets, Guid? currentId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return CoreText.PresetNameRequired;
        }

        var trimmedName = name.Trim();
        if (FileNames.ContainsInvalidCharacters(trimmedName))
        {
            return CoreText.PresetNameInvalidCharacters;
        }

        if (existingPresets.Any(preset => preset.Id != currentId && string.Equals(preset.Name, trimmedName, StringComparison.OrdinalIgnoreCase)))
        {
            return CoreText.PresetNameTaken;
        }

        return null;
    }
}
