using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

public sealed class CollectionPlanner : ICollectionPlanner
{
    /// <summary>Cancellation is checked once per this many files.</summary>
    private const int CancellationCheckInterval = 4096;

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
        IFileContentProbe? contentProbe = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(inventory);
        ArgumentNullException.ThrowIfNull(ruleSet);
        ArgumentNullException.ThrowIfNull(extensionRules);
        ArgumentNullException.ThrowIfNull(scanOptions);

        var context = new PlanContext(ruleSet, extensionRules, scanOptions, gitIgnore, defaultMode, contentProbe);
        var items = new List<CollectionPlanItem>(inventory.Files.Count);
        // Extension statistics are recalculated when a .gitignore filter is active,
        // because the cached inventory counts also cover the ignored files.
        var extensionCounts = gitIgnore is null
            ? null
            : new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var ignoredFolders = gitIgnore is null ? null : new FolderDecisions(gitIgnore);
        var processed = 0;
        foreach (var file in inventory.Files)
        {
            if (++processed % CancellationCheckInterval == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            if (ignoredFolders is not null && ignoredFolders.IsIgnored(file.RelativePath))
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
                context,
                extensionCounts));
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new CollectionPlan(SortByPath(items), extensionCounts ?? inventory.ExtensionCounts);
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
        return new CollectionPlan(SortByPath(items), extensionCounts);
    }

    /// <summary>
    /// Items in path order (case-insensitive). The inventory usually lists files in this
    /// order already; then the list is only checked, not sorted.
    /// </summary>
    private static CollectionPlanItem[] SortByPath(List<CollectionPlanItem> items)
    {
        var comparer = StringComparer.OrdinalIgnoreCase;
        for (var index = 1; index < items.Count; index++)
        {
            if (comparer.Compare(items[index - 1].RelativePath, items[index].RelativePath) > 0)
            {
                // A stable sort, like the OrderBy used before.
                return items.OrderBy(item => item.RelativePath, comparer).ToArray();
            }
        }

        return items.ToArray();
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
            context,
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
        PlanContext context,
        Dictionary<string, int>? extensionCountsToUpdate)
    {
        var scanOptions = context.ScanOptions;
        if (extensionCountsToUpdate is not null)
        {
            extensionCountsToUpdate[extension] = extensionCountsToUpdate.TryGetValue(extension, out var count) ? count + 1 : 1;
        }

        // Version-control metadata is a system exclusion: it wins over every user rule and
        // is never re-included by size or binary handling below.
        var resolution = context.RuleSet.Resolve(relativePath, PathRuleKind.File, SystemExclusions.IsVcsMetadataPath(relativePath), context.DefaultMode);
        var extensionRule = context.ExtensionRules.Count == 0 ? null : context.ExtensionRules.GetValueOrDefault(extension);
        var explicitFileRule = resolution.Source == RuleSource.Local;
        var mode = resolution.Mode;
        string? reason = null;
        // Prepared once for both pattern sets.
        var globPath = context.HasPatterns ? GlobPath.Create(relativePath) : default;

        // Every exclusion is decided first. Only a file that stays in the report can be
        // listed because of its own state (unavailable, a link, too large, binary): an
        // excluded folder, pattern or attribute must keep the name out of the report too.
        if (resolution.Source == RuleSource.System)
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.VcsMetadata;
        }
        else if (!context.ExcludePatterns.IsEmpty && context.ExcludePatterns.IsMatch(globPath))
        {
            mode = CollectionMode.Excluded;
            reason = ReasonCodes.ExcludedPattern;
        }
        else if (scanOptions.IncludePatterns.Count > 0 && !context.IncludePatterns.IsMatch(globPath))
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
            context.ContentProbe?.TryGetCachedIsBinary(fullPath, sizeBytes) == true)
        {
            mode = CollectionMode.Listed;
            reason = ReasonCodes.BinaryFile;
        }

        return new CollectionPlanItem(fullPath, relativePath, mode, sizeBytes, reason);
    }

    /// <summary>
    /// .gitignore decisions for files that come folder by folder: each folder is checked
    /// once, then only the file itself. Gives the same answers as
    /// <see cref="GitIgnoreFilter.IsIgnored"/>.
    /// </summary>
    private sealed class FolderDecisions(GitIgnoreFilter filter)
    {
        private string? _folder;
        private bool _isFolderIgnored;

        public bool IsIgnored(string relativePath)
        {
            var separatorIndex = relativePath.LastIndexOf('/');
            if (separatorIndex <= 0)
            {
                // A file in the root, or a path that is not normalized: the general check.
                return filter.IsIgnored(relativePath, isDirectory: false);
            }

            var folder = relativePath.AsSpan(0, separatorIndex);
            if (_folder is null || !folder.Equals(_folder, StringComparison.Ordinal))
            {
                _folder = folder.ToString();
                _isFolderIgnored = filter.IsIgnored(_folder, isDirectory: true);
            }

            return _isFolderIgnored || filter.IsIgnoredInVisibleFolder(relativePath, isDirectory: false);
        }
    }

    /// <summary>The inputs of one plan, prepared once: compiled patterns and extension rules by extension.</summary>
    private sealed class PlanContext
    {
        public PlanContext(
            RuleSet ruleSet,
            IReadOnlyList<ExtensionRule> extensionRules,
            ScanOptions scanOptions,
            GitIgnoreFilter? gitIgnore,
            CollectionMode defaultMode,
            IFileContentProbe? contentProbe)
        {
            RuleSet = ruleSet;
            ScanOptions = scanOptions;
            GitIgnore = gitIgnore;
            DefaultMode = defaultMode;
            ContentProbe = contentProbe;
            ExcludePatterns = GlobPatternSet.Create(scanOptions.ExcludePatterns);
            IncludePatterns = GlobPatternSet.Create(scanOptions.IncludePatterns);
            // The last rule for an extension wins, as it did with LastOrDefault.
            foreach (var rule in extensionRules)
            {
                ExtensionRules[FileExtensions.Normalize(rule.Extension)] = rule;
            }
        }

        public RuleSet RuleSet { get; }

        public Dictionary<string, ExtensionRule> ExtensionRules { get; } = new(StringComparer.OrdinalIgnoreCase);

        public ScanOptions ScanOptions { get; }

        public GitIgnoreFilter? GitIgnore { get; }

        public CollectionMode DefaultMode { get; }

        public IFileContentProbe? ContentProbe { get; }

        public GlobPatternSet ExcludePatterns { get; }

        /// <summary>Used only when the preset lists include patterns.</summary>
        public GlobPatternSet IncludePatterns { get; }

        public bool HasPatterns => ScanOptions.ExcludePatterns.Count > 0 || ScanOptions.IncludePatterns.Count > 0;
    }

    private static bool IsExtensionAllowed(ExtensionRule? extensionRule, ScanOptions scanOptions)
    {
        if (extensionRule is not null)
        {
            return extensionRule.Enabled;
        }

        return scanOptions.IncludeAllExtensions;
    }

}
