namespace FilesCollector.Core.Inventory;

public interface IFileInventoryStore
{
    FileInventorySnapshot? Load(string rootPath);

    /// <summary>
    /// Walks the root and saves the snapshot. With <paramref name="followReparsePoints"/>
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
