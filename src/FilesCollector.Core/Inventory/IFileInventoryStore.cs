namespace FilesCollector.Core.Inventory;

public interface IFileInventoryStore
{
    /// <summary>The cached snapshot of the root, or null when there is none (or it is of another schema or root, or damaged).</summary>
    FileInventorySnapshot? Load(string rootPath);

    /// <summary>Writes the snapshot to the cache of its root (replacing the file at once, never half-written). Failures are ignored.</summary>
    void Save(FileInventorySnapshot snapshot);

    /// <summary>
    /// The snapshot with the given paths read again from the disk, without walking the rest:
    /// a file is added, updated or removed; a directory that exists is walked (its previous
    /// entries replaced); a path that no longer exists takes everything under it along.
    /// Paths outside the root, in excluded or version-control directories, or under a link
    /// the snapshot does not follow are skipped. Reading the current state makes it
    /// idempotent: applying a path twice, or after a walk that already saw the change, gives
    /// the same result.
    /// </summary>
    /// <returns>A new snapshot, or <paramref name="snapshot"/> itself when nothing changed (it is never modified).</returns>
    FileInventorySnapshot ApplyChanges(FileInventorySnapshot snapshot, IReadOnlyCollection<string> changedPaths, IReadOnlyCollection<string>? excludedDirectories, CancellationToken cancellationToken);

    /// <summary>
    /// Walks the root; the caller saves the snapshot (see <see cref="Save"/>). With <paramref name="followReparsePoints"/>
    /// directory links are traversed; a link whose target has already been visited is
    /// skipped, so cycles terminate. File links are recorded either way (see
    /// <see cref="FileInventoryEntry.IsReparsePoint"/>).
    /// </summary>
    /// <param name="excludedDirectories">
    /// Directories that are not walked, such as the program and its data directories inside
    /// the root; <see langword="null"/> for none.
    /// </param>
    FileInventorySnapshot Refresh(string rootPath, IReadOnlyCollection<string>? excludedDirectories, bool followReparsePoints, IProgress<InventoryRefreshProgress>? progress, CancellationToken cancellationToken);
}
