using System.Security.Cryptography;
using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Inventory;

namespace FilesCollector.Infrastructure.Inventory;

/// <summary>
/// The inventory of a scan root: walks it, updates it at single paths
/// (<see cref="ApplyChanges"/>) and keeps it in a compact cache (<see cref="InventoryCacheFormat"/>)
/// under the program data directory.
/// </summary>
public sealed class JsonFileInventoryStore : IFileInventoryStore
{
    /// <summary>Safety net for link chains that the visited-target check cannot see.</summary>
    private const int MaxDirectoryDepth = 256;

    private readonly IAppPaths _appPaths;
    private readonly IFileSystem _fileSystem;

    public JsonFileInventoryStore(IAppPaths appPaths, IFileSystem fileSystem)
    {
        _appPaths = appPaths;
        _fileSystem = fileSystem;
    }

    public FileInventorySnapshot? Load(string rootPath)
    {
        try
        {
            var path = GetCachePath(rootPath);
            if (!File.Exists(path))
            {
                return null;
            }

            var snapshot = InventoryCacheFormat.Read(File.ReadAllBytes(path));
            if (snapshot is null || !string.Equals(Path.GetFullPath(snapshot.RootPath), Path.GetFullPath(rootPath), StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            // Saved in path order; a cache edited by hand may not be.
            snapshot.SortByPath();
            return snapshot;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    public void Save(FileInventorySnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        try
        {
            Directory.CreateDirectory(_appPaths.CacheDirectory);
            var path = GetCachePath(snapshot.RootPath);
            var temporaryPath = $"{path}.{Environment.ProcessId}.tmp";
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 64 * 1024))
            {
                InventoryCacheFormat.Write(stream, snapshot);
            }

            File.Move(temporaryPath, path, true);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
        }
    }

    public FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken)
    {
        var normalizedRoot = Path.GetFullPath(rootPath);
        var walk = new Walk(normalizedRoot, excludedDirectories, followReparsePoints, progress, cancellationToken);
        walk.VisitedTargets.Add(GetCanonicalPath(normalizedRoot));
        VisitDirectory(walk, normalizedRoot, false, false, 0);
        var snapshot = new FileInventorySnapshot
        {
            RootPath = normalizedRoot,
            CreatedAt = DateTimeOffset.Now,
            FollowsReparsePoints = followReparsePoints,
            Files = walk.Files,
            Directories = walk.DirectoryEntries
        };
        snapshot.ExtensionCounts = CountExtensions(snapshot.Files);
        // Sorted once here (in the background) instead of on every recalculation of the plan.
        snapshot.SortByPath();
        return snapshot;
    }

    public FileInventorySnapshot ApplyChanges(FileInventorySnapshot snapshot, IReadOnlyCollection<string> changedPaths, IReadOnlyCollection<string>? excludedDirectories, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        ArgumentNullException.ThrowIfNull(changedPaths);
        var rootPath = FilePaths.Normalize(snapshot.RootPath);
        var walk = new Walk(rootPath, excludedDirectories, snapshot.FollowsReparsePoints, null, cancellationToken);
        walk.VisitedTargets.Add(GetCanonicalPath(rootPath));

        // Shorter paths first: a directory that is walked covers the changes under it.
        var relativePaths = changedPaths
            .Select(path => ToRelativePath(rootPath, path))
            .OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(path => path.Length)
            .ToList();
        var removedPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var walkedDirectories = new List<string>();
        var ancestors = new Dictionary<string, AncestorState>(StringComparer.OrdinalIgnoreCase);
        HashSet<string>? knownDirectories = null;
        foreach (var relativePath in relativePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (walkedDirectories.Any(directory => IsSameOrUnder(relativePath, directory)))
            {
                continue;
            }

            var parent = GetParentState(walk, relativePath, ancestors);

            // The folders above the path that the inventory does not know yet (a new folder
            // reported only by the file created in it, even if that file is gone again, or a
            // new link that is not followed) are recorded as a walk records them.
            knownDirectories ??= new HashSet<string>(snapshot.Directories.Select(directory => directory.RelativePath), StringComparer.OrdinalIgnoreCase);
            RecordNewAncestors(walk, relativePath, ancestors, knownDirectories);
            if (parent.IsSkipped)
            {
                // Under a link that is not followed, a version-control or excluded directory:
                // not part of the inventory.
                continue;
            }

            // The previous entries at this path (a file, or everything under a directory) go;
            // what exists now comes back.
            removedPaths.Add(relativePath);
            if (parent.IsMissing)
            {
                continue;
            }

            var fullPath = Path.Join(rootPath, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var entry = _fileSystem.GetEntry(fullPath);
            if (entry is null || IsExcluded(entry.FullPath, excludedDirectories))
            {
                continue;
            }

            var isHidden = parent.IsHidden || entry.IsHidden;
            var isSystem = parent.IsSystem || entry.IsSystem;
            if (entry.Kind == EntryKind.File)
            {
                walk.Files.Add(CreateEntry(relativePath, entry, isHidden, isSystem));
            }
            else
            {
                walkedDirectories.Add(relativePath);
                VisitChildDirectory(walk, relativePath, entry, isHidden, isSystem, parent.Depth);
            }
        }

        if (removedPaths.Count == 0 && walk.DirectoryEntries.Count == 0)
        {
            // Only skipped paths, above which no new folder appeared.
            return snapshot;
        }

        var keptFiles = snapshot.Files.Where(file => !IsRemoved(file.RelativePath, removedPaths)).ToList();
        var addedFiles = Deduplicate(walk.Files, file => file.RelativePath);
        var keptDirectories = snapshot.Directories.Where(directory => !IsRemoved(directory.RelativePath, removedPaths)).ToList();
        var addedDirectories = Deduplicate(walk.DirectoryEntries, directory => directory.RelativePath);
        if (keptFiles.Count + addedFiles.Count == snapshot.Files.Count &&
            keptDirectories.Count + addedDirectories.Count == snapshot.Directories.Count &&
            SameEntries(snapshot.Files, file => file.RelativePath, removedPaths, addedFiles) &&
            SameEntries(snapshot.Directories, directory => directory.RelativePath, removedPaths, addedDirectories))
        {
            return snapshot;
        }

        var files = Merge(keptFiles, addedFiles, file => file.RelativePath);
        return new FileInventorySnapshot
        {
            SchemaVersion = snapshot.SchemaVersion,
            RootPath = snapshot.RootPath,
            CreatedAt = DateTimeOffset.Now,
            FollowsReparsePoints = snapshot.FollowsReparsePoints,
            Files = files,
            Directories = Merge(keptDirectories, addedDirectories, directory => directory.RelativePath),
            ExtensionCounts = CountExtensions(files)
        };
    }

    /// <summary>The entries in path order, one per path (the last one found wins).</summary>
    private static List<T> Deduplicate<T>(List<T> entries, Func<T, string> getPath)
    {
        return entries
            .GroupBy(getPath, StringComparer.OrdinalIgnoreCase)
            .Select(group => group.Last())
            .OrderBy(getPath, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>Records the directories above <paramref name="relativePath"/> that are not in the inventory yet (their state is in <paramref name="ancestors"/>).</summary>
    private static void RecordNewAncestors(Walk walk, string relativePath, Dictionary<string, AncestorState> ancestors, HashSet<string> knownDirectories)
    {
        for (var slash = relativePath.IndexOf('/'); slash > 0; slash = relativePath.IndexOf('/', slash + 1))
        {
            var directory = relativePath[..slash];
            if (ancestors.TryGetValue(directory, out var state) && state.Record is { } record && knownDirectories.Add(directory))
            {
                walk.DirectoryEntries.Add(record);
            }
        }
    }

    /// <summary>The path relative to the root with "/" separators; null for the root itself, a path outside it or one that cannot be parsed.</summary>
    private static string? ToRelativePath(string rootPath, string path)
    {
        string fullPath;
        try
        {
            fullPath = FilePaths.Normalize(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        if (!FilePaths.IsSameOrInside(fullPath, rootPath) || FilePaths.AreSame(fullPath, rootPath))
        {
            return null;
        }

        return Path.GetRelativePath(rootPath, fullPath).Replace(Path.DirectorySeparatorChar, '/');
    }

    private static bool IsSameOrUnder(string relativePath, string directory)
    {
        return relativePath.Length >= directory.Length &&
            relativePath.StartsWith(directory, StringComparison.OrdinalIgnoreCase) &&
            (relativePath.Length == directory.Length || relativePath[directory.Length] == '/');
    }

    /// <summary>Whether the entry at <paramref name="relativePath"/> is at a removed path or under one.</summary>
    private static bool IsRemoved(string relativePath, HashSet<string> removedPaths)
    {
        if (removedPaths.Contains(relativePath))
        {
            return true;
        }

        for (var slash = relativePath.IndexOf('/'); slash > 0; slash = relativePath.IndexOf('/', slash + 1))
        {
            if (removedPaths.Contains(relativePath[..slash]))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the entries that were removed are exactly the ones added again (a write that changed nothing the inventory records).</summary>
    private static bool SameEntries<T>(List<T> entries, Func<T, string> getPath, HashSet<string> removedPaths, List<T> added)
        where T : class
    {
        var index = 0;
        foreach (var entry in entries)
        {
            if (!IsRemoved(getPath(entry), removedPaths))
            {
                continue;
            }

            if (index >= added.Count || !EqualityComparer<T>.Default.Equals(entry, added[index]))
            {
                return false;
            }

            index++;
        }

        return index == added.Count;
    }

    /// <summary>Two lists in path order merged into one (stable: kept entries first among equals).</summary>
    private static List<T> Merge<T>(List<T> kept, List<T> added, Func<T, string> getPath)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        var merged = new List<T>(kept.Count + added.Count);
        int left = 0, right = 0;
        while (left < kept.Count && right < added.Count)
        {
            merged.Add(comparer.Compare(getPath(kept[left]), getPath(added[right])) <= 0 ? kept[left++] : added[right++]);
        }

        merged.AddRange(kept.Skip(left));
        merged.AddRange(added.Skip(right));
        return merged;
    }

    /// <summary>
    /// The state of the directories above a changed path, from the root down: whether one is
    /// missing (the path is gone), whether the path is skipped (under a link that is not
    /// followed, a version-control or excluded directory, or too deep), and the hidden and
    /// system attributes inherited from them.
    /// </summary>
    private AncestorState GetParentState(Walk walk, string relativePath, Dictionary<string, AncestorState> cache)
    {
        var state = new AncestorState(false, false, false, false, 0, null);
        // Inside a version-control directory: skipped without reading the disk. The entry
        // itself may still be a file named ".git" (a submodule), which a walk lists too.
        var segments = relativePath.Split('/');
        if (segments.Take(segments.Length - 1).Any(SystemExclusions.IsVcsMetadataName))
        {
            return state with { IsSkipped = true };
        }

        var directory = string.Empty;
        for (var index = 0; index < segments.Length - 1; index++)
        {
            directory = index == 0 ? segments[0] : directory + "/" + segments[index];
            if (cache.TryGetValue(directory, out var known))
            {
                state = known;
            }
            else
            {
                var fullPath = Path.Join(walk.RootPath, directory.Replace('/', Path.DirectorySeparatorChar));
                var entry = _fileSystem.GetEntry(fullPath);
                if (entry is null || entry.Kind != EntryKind.Directory)
                {
                    state = state with { IsMissing = true, Record = null };
                }
                else if (IsExcluded(entry.FullPath, walk.ExcludedDirectories))
                {
                    // A walk does not record excluded directories at all.
                    state = state with { IsSkipped = true, Record = null };
                }
                else
                {
                    var isHidden = state.IsHidden || entry.IsHidden;
                    var isSystem = state.IsSystem || entry.IsSystem;
                    var isTraversed = ShouldTraverse(walk, entry, state.Depth, isRevisit: true);
                    var record = new DirectoryInventoryEntry(directory, isHidden, isSystem, entry.IsAccessible, entry.AccessError, entry.IsReparsePoint, isTraversed);
                    state = isTraversed
                        ? new AncestorState(false, false, isHidden, isSystem, state.Depth + 1, record)
                        : state with { IsSkipped = true, Record = record };
                }

                cache[directory] = state;
            }

            if (state.IsMissing || state.IsSkipped)
            {
                return state;
            }
        }

        return state;
    }

    /// <param name="Record">The directory as a walk records it; <see langword="null"/> for the root, a missing or an excluded directory.</param>
    private sealed record AncestorState(bool IsMissing, bool IsSkipped, bool IsHidden, bool IsSystem, int Depth, DirectoryInventoryEntry? Record);

    /// <summary>
    /// Walks one directory. <paramref name="isInsideHidden"/> and
    /// <paramref name="isInsideSystem"/> carry the attributes of the ancestors: Windows
    /// does not propagate the Hidden/System attributes to the entries inside a directory
    /// (Git for Windows, for example, marks only the <c>.git</c> folder itself as hidden),
    /// so the flags are inherited explicitly. Version-control metadata directories are
    /// never traversed; see <see cref="SystemExclusions"/>.
    /// </summary>
    /// <returns>Why the directory could not be listed; <see langword="null"/> when it was.</returns>
    private string? VisitDirectory(Walk walk, string directoryPath, bool isInsideHidden, bool isInsideSystem, int depth)
    {
        walk.CancellationToken.ThrowIfCancellationRequested();
        walk.DirectoryCount++;
        var result = _fileSystem.GetChildren(directoryPath, walk.ExcludedDirectories);
        foreach (var entry in result.Entries)
        {
            walk.CancellationToken.ThrowIfCancellationRequested();
            var isHidden = isInsideHidden || entry.IsHidden;
            var isSystem = isInsideSystem || entry.IsSystem;
            var relativePath = Path.GetRelativePath(walk.RootPath, entry.FullPath).Replace(Path.DirectorySeparatorChar, '/');
            if (entry.Kind == EntryKind.File)
            {
                walk.Files.Add(CreateEntry(relativePath, entry, isHidden, isSystem));
                if (walk.Files.Count % 200 == 0)
                {
                    walk.Progress?.Report(new InventoryRefreshProgress(walk.Files.Count, walk.DirectoryCount, relativePath));
                }
            }
            else
            {
                VisitChildDirectory(walk, relativePath, entry, isHidden, isSystem, depth);
            }
        }

        return result.IsSuccessful ? null : result.ErrorMessage ?? "The directory could not be read.";
    }

    /// <summary>Records a directory found in its parent (at <paramref name="parentDepth"/>) and walks it when it is to be walked.</summary>
    private void VisitChildDirectory(Walk walk, string relativePath, FileSystemEntry entry, bool isHidden, bool isSystem, int parentDepth)
    {
        var isTraversed = ShouldTraverse(walk, entry, parentDepth);
        var isAccessible = entry.IsAccessible;
        var accessError = entry.AccessError;
        if (isTraversed && VisitDirectory(walk, entry.FullPath, isHidden, isSystem, parentDepth + 1) is { } error)
        {
            isAccessible = false;
            accessError = error;
            isTraversed = false;
        }

        walk.DirectoryEntries.Add(new DirectoryInventoryEntry(relativePath, isHidden, isSystem, isAccessible, accessError, entry.IsReparsePoint, isTraversed));
    }

    private static FileInventoryEntry CreateEntry(string relativePath, FileSystemEntry entry, bool isHidden, bool isSystem)
    {
        return new FileInventoryEntry(
            entry.FullPath,
            relativePath,
            FileExtensions.FromFileName(entry.Name),
            entry.SizeBytes,
            isHidden,
            isSystem,
            entry.IsAccessible,
            entry.AccessError,
            entry.IsReparsePoint);
    }

    /// <param name="isRevisit">
    /// The directory is an ancestor of a changed path, already walked before: a link is
    /// followed if links are followed at all (its target is not counted as visited again).
    /// </param>
    private static bool ShouldTraverse(Walk walk, FileSystemEntry entry, int depth, bool isRevisit = false)
    {
        if (!entry.IsAccessible || SystemExclusions.IsVcsMetadataName(entry.Name) || depth >= MaxDirectoryDepth)
        {
            return false;
        }

        if (!entry.IsReparsePoint)
        {
            return true;
        }

        // A link is followed only when enabled, and each link target at most once. A
        // junction that points back to one of its ancestors is therefore walked once more
        // at most (its target is then known) and the cycle ends; the depth limit is a
        // further safety net.
        return walk.FollowReparsePoints && (isRevisit || walk.VisitedTargets.Add(GetCanonicalPath(entry.FullPath)));
    }

    /// <summary>Final target of a link, or the path itself for an ordinary directory.</summary>
    private static string GetCanonicalPath(string directoryPath)
    {
        try
        {
            var target = new DirectoryInfo(directoryPath).ResolveLinkTarget(returnFinalTarget: true);
            return FilePaths.Normalize(target?.FullName ?? directoryPath);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return FilePaths.Normalize(directoryPath);
        }
    }

    private static bool IsExcluded(string fullPath, IReadOnlyCollection<string>? excludedDirectories)
    {
        return excludedDirectories is not null && excludedDirectories.Any(directory => !string.IsNullOrWhiteSpace(directory) && FilePaths.IsSameOrInside(fullPath, directory));
    }

    private static Dictionary<string, int> CountExtensions(List<FileInventoryEntry> files)
    {
        var counts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in files)
        {
            counts[file.Extension] = counts.TryGetValue(file.Extension, out var count) ? count + 1 : 1;
        }

        return counts;
    }

    private sealed class Walk(
        string rootPath,
        IReadOnlyCollection<string>? excludedDirectories,
        bool followReparsePoints,
        IProgress<InventoryRefreshProgress>? progress,
        CancellationToken cancellationToken)
    {
        public string RootPath { get; } = rootPath;

        public IReadOnlyCollection<string>? ExcludedDirectories { get; } = excludedDirectories;

        public bool FollowReparsePoints { get; } = followReparsePoints;

        public IProgress<InventoryRefreshProgress>? Progress { get; } = progress;

        public CancellationToken CancellationToken { get; } = cancellationToken;

        public HashSet<string> VisitedTargets { get; } = new(StringComparer.OrdinalIgnoreCase);

        public List<FileInventoryEntry> Files { get; } = [];

        public List<DirectoryInventoryEntry> DirectoryEntries { get; } = [];

        /// <summary>The directories listed so far (for the progress).</summary>
        public int DirectoryCount { get; set; }
    }

    private string GetCachePath(string rootPath)
    {
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(rootPath)))).ToLowerInvariant();
        return Path.Combine(_appPaths.CacheDirectory, $"inventory-{hash}.json");
    }
}
