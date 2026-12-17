namespace FilesCollector.Core.FileSystem;

public interface IFileSystem
{
    /// <param name="directoryPath">The directory to list.</param>
    /// <param name="excludedDirectories">Entries with these full paths are left out; <see langword="null"/> for none.</param>
    DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories);
}
