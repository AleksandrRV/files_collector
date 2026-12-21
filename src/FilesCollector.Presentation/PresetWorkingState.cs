using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;

namespace FilesCollector.Presentation;

/// <summary>
/// Everything that "unsaved changes" compares: a snapshot of the working preset, its path
/// rules, the scan root and the prefix. The name is not part of it (a rename is saved at
/// once and does not make the preset dirty).
/// </summary>
internal sealed record PresetWorkingState(
    CollectionMode GlobalMode,
    bool RememberScanRoot,
    string ScanRootPath,
    Guid? PrefixPresetId,
    IReadOnlyList<ExtensionRule> ExtensionRules,
    IReadOnlyList<PathRule> PathRules,
    bool IncludeAllExtensions,
    bool IncludeHidden,
    bool IncludeSystem,
    bool FollowReparsePoints,
    long MaxFileSizeBytes,
    CollectionMode BinaryFileMode,
    bool RedactRootPath,
    bool IncludeFileMetadataBlocks,
    bool SignaturesIncludePrivateMembers,
    int InventoryRefreshMinutes,
    GitIgnoreMode GitIgnoreMode,
    string GitIgnorePath,
    int LegacyTextCodePage,
    IReadOnlyList<string> IncludePatterns,
    IReadOnlyList<string> ExcludePatterns)
{
    public static PresetWorkingState Capture(Preset preset, RuleSet rules, string scanRoot, Guid? prefixPresetId)
    {
        var options = preset.ScanOptions;
        // A preset that does not remember its folder does not change with it either.
        return new PresetWorkingState(
            preset.GlobalMode,
            preset.RememberScanRoot,
            preset.RememberScanRoot ? scanRoot : string.Empty,
            prefixPresetId,
            preset.ExtensionRules.ToArray(),
            rules.Rules.ToArray(),
            options.IncludeAllExtensions,
            options.IncludeHidden,
            options.IncludeSystem,
            options.FollowReparsePoints,
            options.MaxFileSizeBytes,
            options.BinaryFileMode,
            options.RedactRootPath,
            options.IncludeFileMetadataBlocks,
            options.SignaturesIncludePrivateMembers,
            options.InventoryRefreshMinutes,
            options.GitIgnoreMode,
            options.GitIgnoreMode == GitIgnoreMode.Custom ? options.GitIgnorePath ?? string.Empty : string.Empty,
            options.LegacyTextCodePage,
            options.IncludePatterns.ToArray(),
            options.ExcludePatterns.ToArray());
    }

    /// <summary>
    /// Value comparison: lists item by item, paths without regard to case. (The compiler's
    /// record equality would compare the lists by reference.)
    /// </summary>
    public bool IsEquivalentTo(PresetWorkingState other)
    {
        ArgumentNullException.ThrowIfNull(other);
        return GlobalMode == other.GlobalMode &&
            RememberScanRoot == other.RememberScanRoot &&
            string.Equals(ScanRootPath, other.ScanRootPath, StringComparison.OrdinalIgnoreCase) &&
            PrefixPresetId == other.PrefixPresetId &&
            IncludeAllExtensions == other.IncludeAllExtensions &&
            IncludeHidden == other.IncludeHidden &&
            IncludeSystem == other.IncludeSystem &&
            FollowReparsePoints == other.FollowReparsePoints &&
            MaxFileSizeBytes == other.MaxFileSizeBytes &&
            BinaryFileMode == other.BinaryFileMode &&
            RedactRootPath == other.RedactRootPath &&
            IncludeFileMetadataBlocks == other.IncludeFileMetadataBlocks &&
            SignaturesIncludePrivateMembers == other.SignaturesIncludePrivateMembers &&
            InventoryRefreshMinutes == other.InventoryRefreshMinutes &&
            GitIgnoreMode == other.GitIgnoreMode &&
            string.Equals(GitIgnorePath, other.GitIgnorePath, StringComparison.OrdinalIgnoreCase) &&
            LegacyTextCodePage == other.LegacyTextCodePage &&
            ExtensionRules.SequenceEqual(other.ExtensionRules) &&
            PathRules.SequenceEqual(other.PathRules) &&
            IncludePatterns.SequenceEqual(other.IncludePatterns) &&
            ExcludePatterns.SequenceEqual(other.ExcludePatterns);
    }
}
