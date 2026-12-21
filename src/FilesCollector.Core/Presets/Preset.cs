using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Presets;

public sealed class Preset
{
    /// <summary>
    /// Version 2: the .gitignore mode (<see cref="ScanOptions.GitIgnoreMode"/>), and the
    /// chosen file stored relative to the scan root. Older presets are migrated on reading
    /// (<see cref="PresetMigration"/>).
    /// </summary>
    public const int CurrentSchemaVersion = 2;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public Guid Id { get; set; }

    public string Name { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }

    public CollectionMode GlobalMode { get; set; } = CollectionMode.Full;

    public List<ExtensionRule> ExtensionRules { get; set; } = [];

    public List<PathRule> PathRules { get; set; } = [];

    public ScanOptions ScanOptions { get; set; } = new();

    public string ScanRootPath { get; set; } = string.Empty;

    /// <summary>
    /// Whether the preset remembers its scan root (decision 8). On (the default, also for
    /// presets saved before the option existed): selecting the preset opens its folder. Off:
    /// the preset keeps whatever folder is open and stores none.
    /// </summary>
    public bool RememberScanRoot { get; set; } = true;

    public Guid? PrefixPresetId { get; set; }
}
