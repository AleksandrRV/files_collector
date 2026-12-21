namespace FilesCollector.Core;

/// <summary>
/// Facts about scan roots. There is no default root: a new installation asks the user for a
/// folder instead of guessing one (the folder above the program, the previous default, may be
/// a whole drive or Downloads).
/// </summary>
public interface IScanRootProvider
{
    /// <summary>The user's home folder, where the folder picker starts when no root is open; empty when unknown.</summary>
    string GetHomeDirectory();

    /// <summary>A warning when <paramref name="path"/> is a risky scan root (see <see cref="ScanRootSafety"/>), otherwise <see langword="null"/>.</summary>
    ScanRootWarning? GetWarning(string path);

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
