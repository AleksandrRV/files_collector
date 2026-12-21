namespace FilesCollector.Core.Inventory;

/// <summary>
/// The folders of an inventory snapshot with their direct children: the tree of the
/// "File tree" tab is read from it, so the tree, the search and the plan share one source.
/// </summary>
/// <remarks>
/// Built once per snapshot (linear in its size) and not changed afterwards, so it can be
/// built on a worker thread and read on the UI thread. The children of a folder are in the
/// order of the tree: folders first, then files, each by name ignoring case (names that
/// differ only in case by ordinal order).
/// </remarks>
public sealed class InventoryTree
{
    private static readonly IComparer<string> NameComparer = Comparer<string>.Create(static (left, right) =>
    {
        var result = StringComparer.OrdinalIgnoreCase.Compare(left, right);
        return result != 0 ? result : string.CompareOrdinal(left, right);
    });

    private readonly Dictionary<string, InventoryFolder> _folders;

    private InventoryTree(FileInventorySnapshot snapshot, Dictionary<string, InventoryFolder> folders)
    {
        Snapshot = snapshot;
        _folders = folders;
        Root = folders[string.Empty];
    }

    /// <summary>The snapshot the tree was built from.</summary>
    public FileInventorySnapshot Snapshot { get; }

    /// <summary>The scan root.</summary>
    public InventoryFolder Root { get; }

    /// <summary>The number of folders, the root included.</summary>
    public int FolderCount => _folders.Count;

    public static InventoryTree Build(FileInventorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        var folders = new Dictionary<string, InventoryFolder>(StringComparer.OrdinalIgnoreCase)
        {
            [string.Empty] = new InventoryFolder(string.Empty, null)
        };

        foreach (var directory in snapshot.Directories)
        {
            if (directory.RelativePath.Length == 0)
            {
                continue;
            }

            if (folders.TryGetValue(directory.RelativePath, out var existing))
            {
                // A parent met first (through a deeper directory) gets its own entry now.
                existing.Entry = directory;
            }
            else
            {
                var folder = new InventoryFolder(directory.RelativePath, directory);
                folders[directory.RelativePath] = folder;
                GetParent(folders, directory.RelativePath).AddFolder(folder);
            }
        }

        foreach (var file in snapshot.Files)
        {
            GetParent(folders, file.RelativePath).AddFile(file);
        }

        foreach (var folder in folders.Values)
        {
            folder.Complete(NameComparer);
        }

        return new InventoryTree(snapshot, folders);
    }

    /// <summary>The folder at <paramref name="relativePath"/> ("" for the root, "/" separated).</summary>
    public bool TryGetFolder(string relativePath, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out InventoryFolder? folder)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return _folders.TryGetValue(relativePath, out folder);
    }

    /// <summary>
    /// The folder holding the entry at <paramref name="relativePath"/>. A parent that is not
    /// among the snapshot's directories (a snapshot built in code) is added as an ordinary,
    /// walked folder, and so are its own missing parents.
    /// </summary>
    private static InventoryFolder GetParent(Dictionary<string, InventoryFolder> folders, string relativePath)
    {
        var slash = relativePath.LastIndexOf('/');
        var parentPath = slash < 0 ? string.Empty : relativePath[..slash];
        if (folders.TryGetValue(parentPath, out var parent))
        {
            return parent;
        }

        parent = new InventoryFolder(parentPath, null);
        folders[parentPath] = parent;
        GetParent(folders, parentPath).AddFolder(parent);
        return parent;
    }
}

/// <summary>A folder of an <see cref="InventoryTree"/> and its direct children.</summary>
public sealed class InventoryFolder
{
    private List<InventoryFolder>? _folders;
    private List<FileInventoryEntry>? _files;

    internal InventoryFolder(string relativePath, DirectoryInventoryEntry? entry)
    {
        RelativePath = relativePath;
        Entry = entry;
    }

    /// <summary>"" for the root.</summary>
    public string RelativePath { get; }

    /// <summary>The last segment of the path ("" for the root).</summary>
    public string Name => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];

    /// <summary>
    /// The directory as the snapshot records it; <see langword="null"/> for the root and for a
    /// folder known only as the parent of files (an ordinary, walked folder).
    /// </summary>
    public DirectoryInventoryEntry? Entry { get; internal set; }

    /// <summary>Whether the folder's content is in the inventory (see <see cref="DirectoryInventoryEntry.IsTraversed"/>).</summary>
    public bool IsTraversed => Entry?.IsTraversed ?? true;

    public IReadOnlyList<InventoryFolder> Folders => (IReadOnlyList<InventoryFolder>?)_folders ?? [];

    public IReadOnlyList<FileInventoryEntry> Files => (IReadOnlyList<FileInventoryEntry>?)_files ?? [];

    /// <summary>Whether the folder has any child.</summary>
    public bool HasChildren => _folders is { Count: > 0 } || _files is { Count: > 0 };

    internal void AddFolder(InventoryFolder folder)
    {
        (_folders ??= []).Add(folder);
    }

    internal void AddFile(FileInventoryEntry file)
    {
        (_files ??= []).Add(file);
    }

    /// <summary>
    /// Puts the children in tree order (usually they already are: the snapshot is in path
    /// order). The children of one folder share its path, so their paths compare like their names.
    /// </summary>
    internal void Complete(IComparer<string> comparer)
    {
        if (_folders is not null && !IsSorted(_folders, static folder => folder.RelativePath, comparer))
        {
            _folders = [.. _folders.OrderBy(folder => folder.RelativePath, comparer)];
        }

        if (_files is not null && !IsSorted(_files, static file => file.RelativePath, comparer))
        {
            _files = [.. _files.OrderBy(file => file.RelativePath, comparer)];
        }
    }

    private static bool IsSorted<T>(List<T> items, Func<T, string> getName, IComparer<string> comparer)
    {
        for (var index = 1; index < items.Count; index++)
        {
            if (comparer.Compare(getName(items[index - 1]), getName(items[index])) > 0)
            {
                return false;
            }
        }

        return true;
    }
}
