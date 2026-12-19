namespace FilesCollector.Core.Presets;

/// <summary>Brings a preset of an older schema version up to <see cref="Preset.CurrentSchemaVersion"/>.</summary>
public static class PresetMigration
{
    /// <summary>
    /// Migrates <paramref name="preset"/> in place; a preset of the current version is left
    /// as it is. Returns true when something was migrated.
    /// </summary>
    /// <remarks>
    /// Version 1 → 2: a preset with a .gitignore file uses it as its own file
    /// (<see cref="GitIgnoreMode.Custom"/>), stored relative to the preset's scan root when
    /// the file lies under the same drive; a preset without one gets the new default,
    /// <see cref="GitIgnoreMode.Auto"/>.
    /// </remarks>
    public static bool MigrateToCurrent(Preset preset)
    {
        ArgumentNullException.ThrowIfNull(preset);
        if (preset.SchemaVersion >= Preset.CurrentSchemaVersion)
        {
            return false;
        }

        preset.ScanOptions ??= new ScanOptions();
        if (preset.SchemaVersion < 2)
        {
            var options = preset.ScanOptions;
            var path = options.GitIgnorePath?.Trim();
            if (string.IsNullOrEmpty(path))
            {
                options.GitIgnoreMode = GitIgnoreMode.Auto;
                options.GitIgnorePath = string.Empty;
            }
            else
            {
                options.GitIgnoreMode = GitIgnoreMode.Custom;
                options.GitIgnorePath = Path.IsPathRooted(path)
                    ? ScanOptions.ToStoredGitIgnorePath(path, preset.ScanRootPath)
                    : path;
            }
        }

        preset.SchemaVersion = Preset.CurrentSchemaVersion;
        return true;
    }

    /// <summary>
    /// The stored settings of the mode, made consistent: only <see cref="GitIgnoreMode.Custom"/>
    /// keeps a path, and Custom without a path means Auto.
    /// </summary>
    public static void NormalizeGitIgnore(ScanOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        var path = options.GitIgnorePath?.Trim() ?? string.Empty;
        if (!Enum.IsDefined(options.GitIgnoreMode) || (options.GitIgnoreMode == GitIgnoreMode.Custom && path.Length == 0))
        {
            options.GitIgnoreMode = GitIgnoreMode.Auto;
        }

        options.GitIgnorePath = options.GitIgnoreMode == GitIgnoreMode.Custom ? path : string.Empty;
    }
}
