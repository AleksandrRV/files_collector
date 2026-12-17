using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

public sealed class CollectionPlanner
{
    private static readonly HashSet<string> BinaryExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".7z", ".bmp", ".dll", ".exe", ".gif", ".ico", ".jar", ".jpeg", ".jpg", ".pdf", ".png", ".zip"
    };

    private readonly IFileSystem _fileSystem;

    public CollectionPlanner(IFileSystem fileSystem)
    {
        _fileSystem = fileSystem;
    }

    /// <summary>
    /// Builds the plan from the cached inventory. When <paramref name="gitIgnore"/> is
    /// provided, matching files are dropped from the plan entirely, so they appear
    /// neither in the report nor in any statistics.
    /// </summary>
    /// <param name="defaultMode">Mode of files without a path or extension rule (the preset's default mode).</param>
    /// <param name="contentProbe">
    /// Cached content classification. A file planned as <c>Full</c> or <c>Signatures</c>
    /// whose content is known to be binary becomes <c>Listed</c> with reason
    /// <c>binary_file</c>, exactly as the report writer will render it.
    /// </param>
    [System.Diagnostics.CodeAnalysis.SuppressMessage(
        "Performance",
        "CA1822:Mark members as static",
        Justification = "Part of the planner service API; callers use an injected instance.")]
    public CollectionPlan CreatePlan(
        FileInventorySnapshot inventory,
        RuleSet ruleSet,
        IReadOnlyList<ExtensionRule> extensionRules,
        ScanOptions scanOptions,
        GitIgnoreFilter? gitIgnore = null,
        CollectionMode defaultMode = CollectionMode.Full,
        IFileContentProbe? contentProbe = null)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(ruleSet);
        ArgumentNullException.ThrowIfNull(extensionRules);
        ArgumentNullException.ThrowIfNull(scanOptions);

        var items = new List<CollectionPlanItem>(inventory.Files.Count);
        // Extension statistics are recalculated when a .gitignore filter is active,
        // because the cached inventory counts also cover the ignored files.
        var extensionCounts = gitIgnore is null
            ? null
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in inventory.Files)
        {
            if (gitIgnore is not null && gitIgnore.IsIgnored(file.RelativePath, isDirectory: false))
            {
                continue;
            }

            items.Add(BuildItem(
                file.FullPath,
                file.RelativePath,
                file.Extension,
                file.SizeBytes,
                file.IsAccessible,
                file.IsHidden,
                file.IsSystem,
                file.IsReparsePoint,
                ruleSet,
                extensionRules,
                scanOptions,
                defaultMode,
                contentProbe,
                extensionCounts));
        }

        return new CollectionPlan(
            items.OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray(),
            extensionCounts ?? inventory.ExtensionCounts);
    }

    /// <summary>
    /// Builds the plan by walking the file system. When <paramref name="gitIgnore"/> is
    /// provided, ignored directories are not traversed and ignored files are dropped
    /// from the plan entirely.
    /// </summary>
    public CollectionPlan CreatePlan(
        string rootPath,
        IReadOnlyCollection<string>? excludedDirectories,
        RuleSet ruleSet,
        IReadOnlyList<ExtensionRule> extensionRules,
        ScanOptions scanOptions,
        GitIgnoreFilter? gitIgnore = null,
        CollectionMode defaultMode = CollectionMode.Full,
        IFileContentProbe? contentProbe = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(ruleSet);
        ArgumentNullException.ThrowIfNull(extensionRules);
        ArgumentNullException.ThrowIfNull(scanOptions);

        var items = new List<CollectionPlanItem>();
        var extensionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var normalizedRootPath = Path.GetFullPath(rootPath);
        var visitedDirectories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var context = new PlanContext(ruleSet, extensionRules, scanOptions, gitIgnore, defaultMode, contentProbe);
        VisitDirectory(normalizedRootPath, normalizedRootPath, excludedDirectories, false, false, context, items, extensionCounts, visitedDirectories);
        return new CollectionPlan(items.OrderBy(item => item.RelativePath, StringComparer.OrdinalIgnoreCase).ToArray(), extensionCounts);
    }

    private void VisitDirectory(
        string rootPath,
        string directoryPath,
        IReadOnlyCollection<string>? excludedDirectories,
        bool isInsideHidden,
        bool isInsideSystem,
        PlanContext context,
        List<CollectionPlanItem> items,
        Dictionary<string, int> extensionCounts,
        HashSet<string> visitedDirectories)
    {
        if (!visitedDirectories.Add(Path.GetFullPath(directoryPath)))
        {
            return;
        }

        var result = _fileSystem.GetChildren(directoryPath, excludedDirectories);
        foreach (var entry in result.Entries)
        {
            var relativePath = RuleSet.NormalizeRelativePath(Path.GetRelativePath(rootPath, entry.FullPath));
            if (context.GitIgnore is not null && context.GitIgnore.IsIgnored(relativePath, entry.Kind == EntryKind.Directory))
            {
                continue;
            }

            // Hidden/System attributes of a directory are inherited by everything inside it.
            var isHidden = isInsideHidden || entry.IsHidden;
            var isSystem = isInsideSystem || entry.IsSystem;
            ProcessEntry(entry, relativePath, isHidden, isSystem, context, items, extensionCounts);

            if (entry.Kind == EntryKind.Directory &&
                entry.IsAccessible &&
                (context.ScanOptions.FollowReparsePoints || !entry.IsReparsePoint) &&
                !SystemExclusions.IsVcsMetadataName(entry.Name))
            {
                VisitDirectory(rootPath, entry.FullPath, excludedDirectories, isHidden, isSystem, context, items, extensionCounts, visitedDirectories);
            }
        }
    }

    private static void ProcessEntry(
        FileSystemEntry entry,
        string relativePath,
        bool isHidden,
        bool isSystem,
        PlanContext context,
        List<CollectionPlanItem> items,
        Dictionary<string, int> extensionCounts)
    {
        if (entry.Kind != EntryKind.File)
        {
            return;
        }

        var extension = FileExtensions.FromFileName(entry.Name);
        items.Add(BuildItem(
            entry.FullPath,
            relativePath,
            extension,
            entry.SizeBytes,
            entry.IsAccessible,
            isHidden,
            isSystem,
            entry.IsReparsePoint,
            context.RuleSet,
            context.ExtensionRules,
            context.ScanOptions,
            context.DefaultMode,
            context.ContentProbe,
            extensionCounts));
    }

    private static CollectionPlanItem BuildItem(
        string fullPath,
        string relativePath,
        string extension,
        long? sizeBytes,
        bool isAccessible,
        bool isHidden,
        bool isSystem,
        bool isReparsePoint,
        RuleSet ruleSet,
        IReadOnlyList<ExtensionRule> extensionRules,
        ScanOptions scanOptions,
        CollectionMode defaultMode,
        IFileContentProbe? contentProbe,
        Dictionary<string, int>? extensionCountsToUpdate)
    {
        if (extensionCountsToUpdate is not null)
        {
            extensionCountsToUpdate[extension] = extensionCountsToUpdate.TryGetValue(extension, out var count) ? count + 1 : 1;
        }

        // Version-control metadata is a system exclusion: it wins over every user rule and
        // is never re-included by size or binary handling below.
        var resolution = ruleSet.Resolve(relativePath, PathRuleKind.File, SystemExclusions.IsVcsMetadataPath(relativePath), defaultMode);
        var extensionRule = extensionRules.LastOrDefault(rule => string.Equals(FileExtensions.Normalize(rule.Extension), extension, StringComparison.OrdinalIgnoreCase));
        var explicitFileRule = resolution.Source == RuleSource.Local;
        var mode = resolution.Mode;
        string? reason = null;

        // Every exclusion is decided first. Only a file that stays in the report can be
        // listed because of its own state (unavailable, a link, too large, binary): an
        // excluded folder, pattern or attribute must keep the name out of the report too.
        if (resolution.Source == RuleSource.System)
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.VcsMetadata;
        }
        else if (GlobMatcher.IsMatch(relativePath, scanOptions.ExcludePatterns))
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.ExcludedPattern;
        }
        else if (scanOptions.IncludePatterns.Count > 0 && !GlobMatcher.IsMatch(relativePath, scanOptions.IncludePatterns))
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.NotIncludedPattern;
        }
        else if (isHidden && !scanOptions.IncludeHidden)
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.HiddenFile;
        }
        else if (isSystem && !scanOptions.IncludeSystem)
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.SystemFile;
        }
        else if (!IsExtensionAllowed(extensionRule, scanOptions) && !explicitFileRule)
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.ExtensionDisabled;
        }
        else if (resolution.Source == RuleSource.Global && extensionRule is { Enabled: true })
        {
            mode = extensionRule.Mode;
        }

        if (mode != CollectionMode.Excluded)
        {
            if (!isAccessible)
            {
                mode = CollectionMode.Listed;
                reason = ReasonCodes.FileUnavailable;
            }
            else if (isReparsePoint && !scanOptions.FollowReparsePoints)
            {
                // The content of a file link belongs to its target, which may lie outside the root.
                mode = CollectionMode.Listed;
                reason = ReasonCodes.FileLink;
            }
            else if (sizeBytes is > 0 && sizeBytes > scanOptions.MaxFileSizeBytes)
            {
                mode = CollectionMode.Listed;
                reason = ReasonCodes.SizeLimit;
            }
            else if (BinaryExtensions.Contains(extension))
            {
                mode = scanOptions.BinaryFileMode;
                reason = ReasonCodes.BinaryExtension;
            }
        }

        // The writer lists binary content instead of rendering it; when the content is
        // already known, the plan says so too, so counts and estimates match the report.
        if (mode is CollectionMode.Full or CollectionMode.Signatures &&
            contentProbe?.TryGetCachedIsBinary(fullPath, sizeBytes) == true)
        {
            mode = CollectionMode.Listed;
            reason = ReasonCodes.BinaryFile;
        }

        return new CollectionPlanItem(fullPath, relativePath, mode, sizeBytes, reason);
    }

    private sealed record PlanContext(
        RuleSet RuleSet,
        IReadOnlyList<ExtensionRule> ExtensionRules,
        ScanOptions ScanOptions,
        GitIgnoreFilter? GitIgnore,
        CollectionMode DefaultMode,
        IFileContentProbe? ContentProbe);

    private static bool IsExtensionAllowed(ExtensionRule? extensionRule, ScanOptions scanOptions)
    {
        if (extensionRule is not null)
        {
            return extensionRule.Enabled;
        }

        return scanOptions.IncludeAllExtensions;
    }

}
