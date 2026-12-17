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
    /// Path of the .gitignore file whose rules hide matching files and folders from
    /// the tree, the report and every statistic. An empty value disables the option.
    /// </summary>
    public string GitIgnorePath { get; set; } = string.Empty;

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
