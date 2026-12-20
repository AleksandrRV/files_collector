using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Presets;

public sealed class ScanOptions
{
    public bool IncludeAllExtensions { get; set; } = true;

    public bool IncludeHidden { get; set; }

    public bool IncludeSystem { get; set; }

    public bool FollowReparsePoints { get; set; }

    public long MaxFileSizeBytes { get; set; } = 5 * 1024 * 1024;

    public CollectionMode BinaryFileMode { get; set; } = CollectionMode.Listed;

    public List<string> IncludePatterns { get; set; } = [];

    public List<string> ExcludePatterns { get; set; } = [];

    public bool RedactRootPath { get; set; }

    public bool IncludeFileMetadataBlocks { get; set; } = true;

    /// <summary>
    /// Whether the signatures of a file show its private members too. Off by default: they
    /// show what other code can use (see <see cref="Signatures.SignatureOptions"/>).
    /// </summary>
    public bool SignaturesIncludePrivateMembers { get; set; }

    /// <summary>
    /// Shortest period of the background inventory refresh. Changes are detected by the file
    /// system watcher, so the periodic refresh is only a safety net and must stay rare.
    /// </summary>
    public const int MinimumInventoryRefreshMinutes = 5;

    /// <summary>
    /// Period of the background inventory refresh in minutes; 0 (the default) disables it.
    /// Values from 1 to 4 act as <see cref="MinimumInventoryRefreshMinutes"/>.
    /// </summary>
    public int InventoryRefreshMinutes { get; set; }

    /// <summary>
    /// Which ignore files hide matching files and folders from the tree, the report and
    /// every statistic: found automatically (the default), one chosen file, or none.
    /// </summary>
    public GitIgnoreMode GitIgnoreMode { get; set; } = GitIgnoreMode.Auto;

    /// <summary>
    /// For <see cref="GitIgnoreMode.Custom"/>: the chosen file, relative to the scan root
    /// when it lies inside it, otherwise absolute. Empty in the other modes.
    /// </summary>
    public string GitIgnorePath { get; set; } = string.Empty;

    /// <summary>
    /// The full path of the chosen file for <paramref name="rootPath"/>; null when the mode
    /// is not <see cref="GitIgnoreMode.Custom"/> or no file is set.
    /// </summary>
    public string? ResolveCustomGitIgnorePath(string rootPath)
    {
        if (GitIgnoreMode != GitIgnoreMode.Custom || string.IsNullOrWhiteSpace(GitIgnorePath))
        {
            return null;
        }

        var path = GitIgnorePath.Trim();
        return Path.IsPathRooted(path) || string.IsNullOrWhiteSpace(rootPath)
            ? Path.GetFullPath(path)
            : Path.GetFullPath(Path.Combine(rootPath, path));
    }

    /// <summary>
    /// The value stored for a file chosen for <paramref name="rootPath"/>: relative to the
    /// root when the file lies inside it (the preset then works for a copy of the project
    /// elsewhere, and for another root with the same layout), otherwise absolute.
    /// </summary>
    public static string ToStoredGitIgnorePath(string filePath, string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        var fullPath = Path.GetFullPath(filePath);
        if (string.IsNullOrWhiteSpace(rootPath))
        {
            return fullPath;
        }

        var relative = Path.GetRelativePath(Path.GetFullPath(rootPath), fullPath);
        var isOutside = relative == ".." ||
            relative.StartsWith("../", StringComparison.Ordinal) ||
            relative.StartsWith("..\\", StringComparison.Ordinal);
        return Path.IsPathRooted(relative) || relative == "." || isOutside
            ? fullPath
            : relative.Replace('\\', '/');
    }

    /// <summary>
    /// Code page for text files that are not UTF-8 or UTF-16 (see <see cref="LegacyTextEncodings"/>);
    /// <see cref="LegacyTextEncodings.SystemDefault"/> (the default) uses the ANSI code page of Windows.
    /// </summary>
    public int LegacyTextCodePage { get; set; } = LegacyTextEncodings.SystemDefault;

    /// <summary>A copy that shares nothing with this instance (the pattern lists are copied too).</summary>
    public ScanOptions Clone()
    {
        var copy = (ScanOptions)MemberwiseClone();
        copy.IncludePatterns = IncludePatterns.ToList();
        copy.ExcludePatterns = ExcludePatterns.ToList();
        copy.GitIgnorePath = GitIgnorePath ?? string.Empty;
        return copy;
    }

    /// <summary>
    /// The period that <paramref name="minutes"/> stands for: <see langword="null"/> when the
    /// periodic refresh is off, otherwise at least <see cref="MinimumInventoryRefreshMinutes"/>.
    /// </summary>
    public static TimeSpan? ToInventoryRefreshInterval(int minutes)
    {
        return minutes <= 0
            ? null
            : TimeSpan.FromMinutes(Math.Max(MinimumInventoryRefreshMinutes, minutes));
    }
}
