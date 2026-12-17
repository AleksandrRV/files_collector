namespace FilesCollector.Core.Inventory;

/// <param name="IsReparsePoint">
/// The file is a symbolic link or another reparse point. Its content belongs to the link
/// target, which may lie outside the scan root (for example, a key in <c>~\.ssh</c>), so it
/// is read only when the preset follows reparse points.
/// </param>
public sealed record FileInventoryEntry(
    string FullPath,
    string RelativePath,
    string Extension,
    long? SizeBytes,
    bool IsHidden,
    bool IsSystem,
    bool IsAccessible,
    string? AccessError,
    bool IsReparsePoint = false);
