using FilesCollector.Core.FileSystem;

namespace FilesCollector.Core;

/// <summary>Why a folder is a risky scan root.</summary>
public enum ScanRootRisk
{
    /// <summary>A whole drive or network share (C:\, \\server\share).</summary>
    DriveRoot,

    /// <summary>The user's home folder or a folder that contains it (C:\Users).</summary>
    UserProfile,

    /// <summary>The Downloads folder: unrelated files from everywhere.</summary>
    Downloads
}

/// <summary>A warning shown before a risky folder becomes the scan root.</summary>
public sealed record ScanRootWarning(ScanRootRisk Risk, string Message);

/// <summary>
/// Recognizes scan roots that are almost never meant: reading them takes long, and the report
/// would gather private files (keys, passwords, documents, downloads) together with the project.
/// </summary>
public static class ScanRootSafety
{
    /// <summary>The advice under every warning and on the first-run panel.</summary>
    public const string Advice = "Choose the folder of one project instead, for example C:\\Projects\\MyApp.";

    /// <param name="path">The folder about to become the scan root.</param>
    /// <param name="homeDirectory">The user's home folder (C:\Users\Name); empty when unknown.</param>
    /// <param name="downloadsDirectory">The user's Downloads folder; empty when unknown.</param>
    /// <returns>The warning, or <see langword="null"/> for an ordinary folder.</returns>
    public static ScanRootWarning? Evaluate(string path, string? homeDirectory, string? downloadsDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        var normalized = FilePaths.Normalize(path);
        var root = Path.GetPathRoot(normalized);
        if (!string.IsNullOrEmpty(root) && string.Equals(Path.TrimEndingDirectorySeparator(root), Path.TrimEndingDirectorySeparator(normalized), FilePaths.Comparison))
        {
            return new ScanRootWarning(
                ScanRootRisk.DriveRoot,
                $"{normalized} is a whole drive. Reading it takes a long time, and a report of it would gather private files (keys, passwords, documents) of every program and user.");
        }

        if (!string.IsNullOrWhiteSpace(downloadsDirectory) && FilePaths.AreSame(normalized, downloadsDirectory))
        {
            return new ScanRootWarning(
                ScanRootRisk.Downloads,
                $"{normalized} is your Downloads folder. It holds unrelated files from everywhere, often installers, archives and private documents.");
        }

        if (!string.IsNullOrWhiteSpace(homeDirectory) && FilePaths.IsSameOrInside(homeDirectory, normalized))
        {
            var isHome = FilePaths.AreSame(normalized, homeDirectory);
            return new ScanRootWarning(
                ScanRootRisk.UserProfile,
                isHome
                    ? $"{normalized} is your user folder. It holds documents, downloads, browser data and keys (for example .ssh), and reading all of it takes a long time."
                    : $"{normalized} contains your user folder ({FilePaths.Normalize(homeDirectory)}) with documents, downloads, browser data and keys, and reading all of it takes a long time.");
        }

        return null;
    }
}
