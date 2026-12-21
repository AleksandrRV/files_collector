using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Localization;

namespace FilesCollector.Core.Prefixes;

public static class PrefixPresetNameValidator
{
    public static string? Validate(string? name, IEnumerable<PrefixPresetListItem> existingPresets, Guid? currentId = null)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            return CoreText.PrefixPresetNameRequired;
        }

        var trimmedName = name.Trim();
        if (FileNames.ContainsInvalidCharacters(trimmedName))
        {
            return CoreText.PrefixPresetNameInvalidCharacters;
        }

        if (existingPresets.Any(preset => preset.Id != currentId && string.Equals(preset.Name, trimmedName, StringComparison.OrdinalIgnoreCase)))
        {
            return CoreText.PrefixPresetNameTaken;
        }

        return null;
    }
}
