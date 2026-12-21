namespace FilesCollector.Core.Inventory;

/// <summary>A directory of the inventory (the scan root itself is not one).</summary>
/// <param name="RelativePath">Path relative to the scan root, "/" separated.</param>
/// <param name="IsHidden">Hidden, or inside a hidden directory (as for files, the attribute is inherited).</param>
/// <param name="IsSystem">System, or inside a system directory.</param>
/// <param name="IsAccessible">False when the directory or its listing could not be read.</param>
/// <param name="AccessError">Why it could not be read; <see langword="null"/> when it could.</param>
/// <param name="IsReparsePoint">A symbolic link or junction.</param>
/// <param name="IsTraversed">
/// Whether its content is in the inventory. A directory is not walked when it is version-control
/// metadata, a link that is not followed (or whose target was already walked), unreadable, or too deep.
/// </param>
public sealed record DirectoryInventoryEntry(
    string RelativePath,
    bool IsHidden,
    bool IsSystem,
    bool IsAccessible,
    string? AccessError,
    bool IsReparsePoint,
    bool IsTraversed)
{
    /// <summary>The last segment of the path.</summary>
    public string Name => RelativePath[(RelativePath.LastIndexOf('/') + 1)..];
}
