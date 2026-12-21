using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Localization;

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
    public static string Advice => CoreText.ScanRootAdvice;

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
                CoreText.ScanRootWholeDriveReadingTakesLongTime(normalized));
        }

        if (!string.IsNullOrWhiteSpace(downloadsDirectory) && FilePaths.AreSame(normalized, downloadsDirectory))
        {
            return new ScanRootWarning(
                ScanRootRisk.Downloads,
                CoreText.ScanRootYourDownloadsFolderHoldsUnrelatedFiles(normalized));
        }

        if (!string.IsNullOrWhiteSpace(homeDirectory) && FilePaths.IsSameOrInside(homeDirectory, normalized))
        {
            var isHome = FilePaths.AreSame(normalized, homeDirectory);
            return new ScanRootWarning(
                ScanRootRisk.UserProfile,
                isHome
                    ? CoreText.ScanRootYourUserFolderHoldsDocumentsDownloads(normalized)
                    : CoreText.ScanRootContainsYourUserFolderDocumentsDownloads(normalized, FilePaths.Normalize(homeDirectory)));
        }

        return null;
    }
}
