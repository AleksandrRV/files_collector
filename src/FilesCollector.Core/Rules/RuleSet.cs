namespace FilesCollector.Core.Rules;

/// <summary>
/// The path rules of a preset: a mode for a file or for a folder and everything inside it.
/// </summary>
/// <remarks>
/// Not thread-safe: an instance is changed and read by one thread at a time. A background
/// plan calculation gets its own copy (<see cref="Clone"/>). Lookups use an index that is
/// built on the first <see cref="Resolve"/> after a change: resolving a path costs one
/// dictionary lookup, plus a walk up the folders once per folder, instead of a scan over
/// all rules.
/// </remarks>
public sealed class RuleSet
{
    private readonly List<PathRule> _rules = [];
    private Index? _index;

    public IReadOnlyList<PathRule> Rules => _rules;

    /// <summary>A copy with the same rules that shares nothing with this instance.</summary>
    public RuleSet Clone()
    {
        var copy = new RuleSet();
        copy._rules.AddRange(_rules);
        return copy;
    }

    public void Clear()
    {
        _rules.Clear();
        _index = null;
    }

    public void LoadRules(IEnumerable<PathRule> rules)
    {
        ArgumentNullException.ThrowIfNull(rules);

        // Also for an empty list: the index of the previous rules must not answer for none.
        _rules.Clear();
        _index = null;
        foreach (var rule in rules)
        {
            SetRule(rule.RelativePath, rule.Kind, rule.Mode);
        }
    }

    public void SetRule(string relativePath, PathRuleKind kind, CollectionMode mode)
    {
        var normalizedPath = NormalizeRelativePath(relativePath);
        _rules.RemoveAll(rule => rule.Kind == kind && string.Equals(rule.RelativePath, normalizedPath, StringComparison.OrdinalIgnoreCase));
        _rules.Add(new PathRule(normalizedPath, kind, mode));
        _index = null;
    }

    public bool RemoveRule(string relativePath, PathRuleKind kind)
    {
        var normalizedPath = NormalizeRelativePath(relativePath);
        _index = null;
        return _rules.RemoveAll(rule => rule.Kind == kind && string.Equals(rule.RelativePath, normalizedPath, StringComparison.OrdinalIgnoreCase)) > 0;
    }

    /// <summary>
    /// Removes every rule located strictly inside the directory (the directory's own
    /// rule is kept), so all inner files and folders fall back to the inherited mode.
    /// </summary>
    public int RemoveDescendantRules(string directoryRelativePath)
    {
        var normalizedPath = NormalizeRelativePath(directoryRelativePath);
        _index = null;
        return _rules.RemoveAll(rule => IsStrictDescendantOf(rule.RelativePath, normalizedPath));
    }

    /// <summary>The number of rules <see cref="RemoveDescendantRules"/> would remove.</summary>
    public int CountDescendantRules(string directoryRelativePath)
    {
        var normalizedPath = NormalizeRelativePath(directoryRelativePath);
        return _rules.Count(rule => IsStrictDescendantOf(rule.RelativePath, normalizedPath));
    }

    private static bool IsStrictDescendantOf(string candidatePath, string directoryPath)
    {
        if (string.IsNullOrEmpty(directoryPath))
        {
            // The root directory: everything except the root itself is a descendant.
            return !string.IsNullOrEmpty(candidatePath);
        }

        return candidatePath.StartsWith(directoryPath + "/", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Resolves the rule-based mode of a path: system exclusion, then the path's own rule,
    /// then the deepest ancestor directory rule, and finally <paramref name="defaultMode"/>
    /// (the preset's default mode) with source <see cref="RuleSource.Global"/>.
    /// </summary>
    public RuleResolution Resolve(string relativePath, PathRuleKind kind, bool isSystemExcluded = false, CollectionMode defaultMode = CollectionMode.Full)
    {
        if (isSystemExcluded)
        {
            return new RuleResolution(CollectionMode.Excluded, RuleSource.System, null);
        }

        var index = _index ??= new Index(_rules);
        if (index.ByPath.Count == 0)
        {
            return GlobalResolution(defaultMode);
        }

        var normalizedPath = NormalizeRelativePath(relativePath);
        index.ByPath.TryGetValue(normalizedPath, out var rules);
        var localRule = kind == PathRuleKind.Directory ? rules.Directory : rules.File;
        if (localRule is not null)
        {
            return new RuleResolution(localRule.Mode, RuleSource.Local, localRule);
        }

        // The deepest folder rule on the way up: a folder rule with the same path as a file,
        // then the parent folders, and finally a rule for the root ("").
        if (rules.Directory is { } sameFolderRule)
        {
            return new RuleResolution(sameFolderRule.Mode, RuleSource.Inherited, sameFolderRule);
        }

        return index.FindFolderResolution(ParentOf(normalizedPath)) ?? GlobalResolution(defaultMode);
    }

    private static RuleResolution GlobalResolution(CollectionMode defaultMode)
    {
        return (uint)defaultMode < (uint)GlobalResolutions.Length
            ? GlobalResolutions[(int)defaultMode]
            : new RuleResolution(defaultMode, RuleSource.Global, null);
    }

    /// <summary>Resolutions without a rule, shared (they are immutable), by mode.</summary>
    private static readonly RuleResolution[] GlobalResolutions = Enum.GetValues<CollectionMode>()
        .Select(mode => new RuleResolution(mode, RuleSource.Global, null))
        .ToArray();

    private static ReadOnlySpan<char> ParentOf(string normalizedPath)
    {
        var separatorIndex = normalizedPath.LastIndexOf('/');
        return separatorIndex < 0 ? [] : normalizedPath.AsSpan(0, separatorIndex);
    }

    public static string NormalizeRelativePath(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var normalizedPath = relativePath.Replace('\\', '/').Trim('/');
        if (normalizedPath == ".")
        {
            return string.Empty;
        }

        return normalizedPath;
    }

    /// <summary>The file rule and the folder rule of one path.</summary>
    private readonly record struct PathRules(PathRule? File, PathRule? Directory);

    /// <summary>
    /// Rules by path, without regard to case (paths are unique per kind, see
    /// <see cref="SetRule"/>), and the folder rule found for the last folder asked about:
    /// files come folder by folder, so the walk up the folders runs once per folder.
    /// </summary>
    private sealed class Index
    {
        private readonly Dictionary<string, PathRules>.AlternateLookup<ReadOnlySpan<char>> _byPathSpan;
        private string? _lastFolder;
        private RuleResolution? _lastFolderResolution;

        public Index(IEnumerable<PathRule> rules)
        {
            foreach (var rule in rules)
            {
                ByPath.TryGetValue(rule.RelativePath, out var existing);
                ByPath[rule.RelativePath] = rule.Kind == PathRuleKind.Directory
                    ? existing with { Directory = rule }
                    : existing with { File = rule };
            }

            _byPathSpan = ByPath.GetAlternateLookup<ReadOnlySpan<char>>();
        }

        public Dictionary<string, PathRules> ByPath { get; } = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// The inherited resolution from the rule of <paramref name="folder"/> or of the
        /// nearest folder above it; <see langword="null"/> when no folder rule applies.
        /// </summary>
        public RuleResolution? FindFolderResolution(ReadOnlySpan<char> folder)
        {
            if (_lastFolder is not null && folder.Equals(_lastFolder, StringComparison.OrdinalIgnoreCase))
            {
                return _lastFolderResolution;
            }

            PathRule? found = null;
            var candidate = folder;
            while (true)
            {
                if (_byPathSpan.TryGetValue(candidate, out var rules) && rules.Directory is not null)
                {
                    found = rules.Directory;
                    break;
                }

                if (candidate.IsEmpty)
                {
                    break;
                }

                var separatorIndex = candidate.LastIndexOf('/');
                candidate = separatorIndex < 0 ? [] : candidate[..separatorIndex];
            }

            _lastFolder = folder.ToString();
            _lastFolderResolution = found is null ? null : new RuleResolution(found.Mode, RuleSource.Inherited, found);
            return _lastFolderResolution;
        }
    }
}
