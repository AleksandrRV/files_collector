namespace FilesCollector.Core.FileSystem;

public interface IFileSystem
{
    /// <param name="directoryPath">The directory to list.</param>
    /// <param name="excludedDirectories">Entries with these full paths are left out; <see langword="null"/> for none.</param>
    DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories);

    /// <summary>
    /// The entry of one file or directory, or null when nothing exists at the path. The
    /// default lists the parent directory; implementations read the entry directly.
    /// </summary>
    FileSystemEntry? GetEntry(string path)
    {
        var parent = Path.GetDirectoryName(path);
        if (string.IsNullOrEmpty(parent))
        {
            return null;
        }

        // The exact name first: a case-sensitive folder may hold names that differ only in case.
        var name = Path.GetFileName(path);
        var entries = GetChildren(parent, null).Entries;
        return entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.Ordinal))
            ?? entries.FirstOrDefault(entry => string.Equals(entry.Name, name, StringComparison.OrdinalIgnoreCase));
    }
}
