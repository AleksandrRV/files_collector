namespace FilesCollector.Core.Inventory;

public sealed class FileInventorySnapshot
{
    /// <summary>
    /// Version 2: hidden and system attributes of a directory are inherited by its
    /// descendants, and version-control metadata directories are not traversed.
    /// Version 3: files record whether they are reparse points (file links), and the
    /// program data directory is not walked.
    /// Version 4: the compact cache — relative paths only, grouped by directory, without
    /// property names. Caches of older versions are discarded and rebuilt.
    /// </summary>
    public const int CurrentSchemaVersion = 4;

    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    public string RootPath { get; set; } = string.Empty;

    public DateTimeOffset CreatedAt { get; set; }

    /// <summary>
    /// Whether reparse points (symbolic links, junctions) were followed while the snapshot
    /// was built. A snapshot built with a different setting is refreshed.
    /// </summary>
    public bool FollowsReparsePoints { get; set; }

    /// <summary>
    /// The files; the store keeps them in path order (see <see cref="SortFilesByPath"/>), the
    /// order of the plan, so the planner does not have to sort them again.
    /// </summary>
    public List<FileInventoryEntry> Files { get; set; } = [];

    public Dictionary<string, int> ExtensionCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Puts <see cref="Files"/> in path order (case-insensitive). The sort is stable: paths
    /// that differ only in case keep their order. Does nothing when the order is right.
    /// </summary>
    public void SortFilesByPath()
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        for (var index = 1; index < Files.Count; index++)
        {
            if (comparer.Compare(Files[index - 1].RelativePath, Files[index].RelativePath) > 0)
            {
                Files = Files.OrderBy(file => file.RelativePath, comparer).ToList();
                return;
            }
        }
    }
}
