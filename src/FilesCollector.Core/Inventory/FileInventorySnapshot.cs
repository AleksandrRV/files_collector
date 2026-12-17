namespace FilesCollector.Core.Inventory;

public sealed class FileInventorySnapshot
{
    /// <summary>
    /// Version 2: hidden and system attributes of a directory are inherited by its
    /// descendants, and version-control metadata directories are not traversed.
    /// Version 3: files record whether they are reparse points (file links), and the
    /// program data directory is not walked. Caches of older versions are discarded and rebuilt.
    /// </summary>
    public const int CurrentSchemaVersion = 3;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string RootPath { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Whether reparse points (symbolic links, junctions) were followed while the snapshot
    /// was built. A snapshot built with a different setting is refreshed.
    /// </summary>
    public bool FollowsReparsePoints { get; set; }

    public List<FileInventoryEntry> Files { get; set; } = [];

    public Dictionary<string, int> ExtensionCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);
}
