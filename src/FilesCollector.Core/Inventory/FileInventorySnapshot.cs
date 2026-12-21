namespace FilesCollector.Core.Inventory;

public sealed class FileInventorySnapshot
{
    /// <summary>
    /// Version 2: hidden and system attributes of a directory are inherited by its
    /// descendants, and version-control metadata directories are not traversed.
    /// Version 3: files record whether they are reparse points (file links), and the
    /// program data directory is not walked.
    /// Version 4: the compact cache — relative paths only, grouped by directory, without
    /// property names.
    /// Version 5: directories are recorded too (<see cref="Directories"/>), including empty
    /// ones and those that are not walked. Caches of older versions are discarded and rebuilt.
    /// </summary>
    public const int CurrentSchemaVersion = 5;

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

    /// <summary>
    /// Every directory under the root, in path order like <see cref="Files"/>: the folders of
    /// the tree, empty ones and those that are not walked (version control, links that are not
    /// followed, unreadable ones) included. A directory that holds files but is missing here
    /// (a snapshot built in code) counts as an ordinary walked directory.
    /// </summary>
    public List<DirectoryInventoryEntry> Directories { get; set; } = [];

    public Dictionary<string, int> ExtensionCounts { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Puts <see cref="Files"/> and <see cref="Directories"/> in path order; see <see cref="SortFilesByPath"/>.</summary>
    public void SortByPath()
    {
        SortFilesByPath();
        var comparer = StringComparer.OrdinalIgnoreCase;
        for (var index = 1; index < Directories.Count; index++)
        {
            if (comparer.Compare(Directories[index - 1].RelativePath, Directories[index].RelativePath) > 0)
            {
                Directories = Directories.OrderBy(directory => directory.RelativePath, comparer).ToList();
                return;
            }
        }
    }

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
