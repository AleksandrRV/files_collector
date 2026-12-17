namespace FilesCollector.Core;

public interface IScanRootProvider
{
    string GetDefaultRoot();

    /// <summary>
    /// True for the program directory, the program data directory and any folder inside
    /// them. Such a folder cannot be a scan root: it holds earlier reports, the inventory
    /// cache, logs and, in the portable mode, presets.
    /// </summary>
    bool IsProgramDirectory(string path);

    /// <summary>
    /// The program directories inside <paramref name="rootPath"/>; they are left out of the
    /// tree, the inventory and the report.
    /// </summary>
    IReadOnlyList<string> GetExcludedDirectories(string rootPath);
}
