using System.Collections.Concurrent;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Ignore;

/// <summary>
/// Evaluates paths against the rules of one or more ignore files: the .gitignore files of
/// the scan root, of its folders and of the folders above it, and <c>.git/info/exclude</c>.
/// </summary>
/// <remarks>
/// <para>Matching follows gitignore(5):</para>
/// <list type="bullet">
/// <item>Patterns are relative to the folder of their file.</item>
/// <item>Within a file the last matching pattern decides; a negation ("!") re-includes.</item>
/// <item>Between files the one closest to the path decides: a .gitignore in a deeper folder
/// before the one in its parent, the scan root's before the folders above it, and every
/// .gitignore before <c>.git/info/exclude</c>.</item>
/// <item>A path inside an ignored folder stays ignored: Git never looks into it, so neither
/// a negation nor a .gitignore inside it can bring it back.</item>
/// <item>".git" itself is always ignored.</item>
/// </list>
/// <para>The scan root itself is never ignored: rules from the folders above it apply to
/// the paths inside it only.</para>
/// </remarks>
public sealed class GitIgnoreFilter
{
    private const string GitMetadataName = ".git";

    /// <summary>Files that apply to every path, highest precedence first: the root, the folders above it, then the exclude files.</summary>
    private readonly RuleSource[] _outerSources;

    /// <summary>Files in folders inside the root, by the folder (relative to the root).</summary>
    private readonly Dictionary<string, RuleSource> _nestedSources;
    private readonly Dictionary<string, RuleSource>.AlternateLookup<ReadOnlySpan<char>> _nestedSourcesBySpan;
    private readonly ConcurrentDictionary<string, bool> _directoryDecisions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool>.AlternateLookup<ReadOnlySpan<char>> _directoryDecisionsBySpan;

    private GitIgnoreFilter(IReadOnlyList<string> sourceFiles, RuleSource[] outerSources, Dictionary<string, RuleSource> nestedSources)
    {
        SourceFiles = sourceFiles;
        _outerSources = outerSources;
        _nestedSources = nestedSources;
        _nestedSourcesBySpan = nestedSources.GetAlternateLookup<ReadOnlySpan<char>>();
        _directoryDecisionsBySpan = _directoryDecisions.GetAlternateLookup<ReadOnlySpan<char>>();
        PatternCount = outerSources.Sum(source => source.Patterns.Length) + nestedSources.Values.Sum(source => source.Patterns.Length);
    }

    /// <summary>Absolute paths of the files the rules were read from.</summary>
    public IReadOnlyList<string> SourceFiles { get; }

    /// <summary>Number of effective patterns of all files, without blank lines and comments.</summary>
    public int PatternCount { get; }

    public bool IsEmpty => PatternCount == 0;

    /// <summary>Reads one .gitignore file and builds a filter for the given scan root.</summary>
    /// <param name="filePath">Absolute or relative path of the .gitignore file.</param>
    /// <param name="rootPath">Scan root the evaluated relative paths belong to.</param>
    public static GitIgnoreFilter Load(string filePath, string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var lines = File.ReadAllLines(filePath);
        return Create(filePath, rootPath, lines);
    }

    /// <summary>
    /// Builds a filter from the lines of one .gitignore file. Its patterns are relative to
    /// the folder of the file; a file outside the scan root and the folders above it applies
    /// from the root.
    /// </summary>
    public static GitIgnoreFilter Create(string filePath, string rootPath, IEnumerable<string> lines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(lines);

        var fullPath = Path.GetFullPath(filePath);
        return Combine(rootPath, [new GitIgnoreRuleFile(fullPath, Path.GetDirectoryName(fullPath) ?? rootPath, lines.ToArray())]);
    }

    /// <summary>Builds one filter from several ignore files (see the remarks of the class for their precedence).</summary>
    public static GitIgnoreFilter Combine(string rootPath, IEnumerable<GitIgnoreRuleFile> files)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(files);

        var fullRoot = Path.GetFullPath(rootPath);
        var rootLevel = new List<RuleSource>();
        var ancestors = new List<(int Depth, RuleSource Source)>();
        var excludes = new List<(int Depth, RuleSource Source)>();
        var nested = new Dictionary<string, RuleSource>(StringComparer.OrdinalIgnoreCase);
        var sourceFiles = new List<string>();

        foreach (var file in files)
        {
            ArgumentNullException.ThrowIfNull(file);
            sourceFiles.Add(Path.GetFullPath(file.FilePath));
            var patterns = file.Patterns as GitIgnorePattern[] ?? file.Patterns.ToArray();
            var location = Locate(fullRoot, Path.GetFullPath(file.BaseDirectory));
            var source = new RuleSource(patterns, location.Prefix);
            if (location.NestedBase is { } nestedBase && !file.IsExcludeFile)
            {
                // Two files for one folder: the later one has the higher precedence.
                nested[nestedBase] = nested.TryGetValue(nestedBase, out var existing)
                    ? new RuleSource([.. existing.Patterns, .. patterns], string.Empty)
                    : source;
            }
            else if (file.IsExcludeFile)
            {
                excludes.Add((location.Depth, source));
            }
            else if (location.Prefix.Length > 0)
            {
                ancestors.Add((location.Depth, source));
            }
            else
            {
                rootLevel.Add(source);
            }
        }

        // Within one level the later file wins, so the list is reversed for "first match decides".
        rootLevel.Reverse();
        var outer = rootLevel
            .Concat(ancestors.OrderBy(item => item.Depth).Select(item => item.Source))
            .Concat(excludes.OrderBy(item => item.Depth).Select(item => item.Source))
            .ToArray();
        return new GitIgnoreFilter(sourceFiles, outer, nested);
    }

    /// <summary>Returns <c>true</c> when the entry is ignored.</summary>
    /// <param name="relativePath">Path relative to the scan root; "/" separated.</param>
    /// <param name="isDirectory">Whether the entry is a directory.</param>
    public bool IsIgnored(string relativePath, bool isDirectory)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var normalizedPath = RuleSet.NormalizeRelativePath(relativePath);
        if (normalizedPath.Length == 0)
        {
            return false;
        }

        // Git never treats its own metadata as part of the work tree: ".git" (the
        // directory, or the file used by submodules and worktrees) is implicitly ignored
        // at any depth, whatever the patterns say.
        if (ContainsGitMetadataSegment(normalizedPath))
        {
            return true;
        }

        if (IsEmpty)
        {
            return false;
        }

        // Walk the ancestors first: Git never looks inside an ignored directory,
        // so a negation pattern cannot re-include a file below it.
        var separatorIndex = normalizedPath.IndexOf('/');
        while (separatorIndex >= 0)
        {
            if (IsDirectoryIgnored(normalizedPath.AsSpan(0, separatorIndex)))
            {
                return true;
            }

            separatorIndex = normalizedPath.IndexOf('/', separatorIndex + 1);
        }

        return isDirectory ? IsDirectoryIgnored(normalizedPath) : Evaluate(normalizedPath, isDirectory: false);
    }

    /// <summary>
    /// Same as <see cref="IsIgnored"/> for an entry whose parent folder is known not to be
    /// ignored (<c>IsIgnored(parent, isDirectory: true)</c> returned <c>false</c>): the walk
    /// over the ancestors is skipped. Callers that visit files folder by folder check each
    /// folder once and then every file in it with this method.
    /// </summary>
    public bool IsIgnoredInVisibleFolder(string relativePath, bool isDirectory)
    {
        ArgumentNullException.ThrowIfNull(relativePath);

        var normalizedPath = RuleSet.NormalizeRelativePath(relativePath);
        if (normalizedPath.Length == 0)
        {
            return false;
        }

        var nameStart = normalizedPath.LastIndexOf('/') + 1;
        if (normalizedPath.AsSpan(nameStart).Equals(GitMetadataName, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (IsEmpty)
        {
            return false;
        }

        return isDirectory ? IsDirectoryIgnored(normalizedPath) : Evaluate(normalizedPath, isDirectory: false);
    }

    private static bool ContainsGitMetadataSegment(string normalizedPath)
    {
        var remaining = normalizedPath.AsSpan();
        while (true)
        {
            var separatorIndex = remaining.IndexOf('/');
            var segment = separatorIndex < 0 ? remaining : remaining[..separatorIndex];
            if (segment.Equals(GitMetadataName, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (separatorIndex < 0)
            {
                return false;
            }

            remaining = remaining[(separatorIndex + 1)..];
        }
    }

    private bool IsDirectoryIgnored(ReadOnlySpan<char> directoryPath)
    {
        // Directory decisions are cached because every file lookup re-evaluates all of
        // its ancestors; the lookup itself allocates nothing.
        if (_directoryDecisionsBySpan.TryGetValue(directoryPath, out var isIgnored))
        {
            return isIgnored;
        }

        var path = directoryPath.ToString();
        return _directoryDecisions.GetOrAdd(path, Evaluate(path, isDirectory: true));
    }

    /// <summary>The decision for the path itself (its ancestors are checked by the caller): the closest file with a matching pattern decides.</summary>
    private bool Evaluate(string path, bool isDirectory)
    {
        if (_nestedSources.Count > 0)
        {
            // The .gitignore of the parent folder first, then the folders above it.
            var parentEnd = path.LastIndexOf('/');
            while (parentEnd > 0)
            {
                if (_nestedSourcesBySpan.TryGetValue(path.AsSpan(0, parentEnd), out var source) &&
                    source.TryMatch(path[(parentEnd + 1)..], isDirectory, out var nestedDecision))
                {
                    return nestedDecision;
                }

                parentEnd = path.LastIndexOf('/', parentEnd - 1);
            }
        }

        foreach (var source in _outerSources)
        {
            var candidate = source.Prefix.Length == 0 ? path : string.Concat(source.Prefix, "/", path);
            if (source.TryMatch(candidate, isDirectory, out var decision))
            {
                return decision;
            }
        }

        return false;
    }

    /// <summary>
    /// Where a file's folder lies relative to the root: inside it (a nested base), the root
    /// itself, above it (the path from the folder down to the root, used as a prefix), or
    /// elsewhere (applied from the root).
    /// </summary>
    private static (string? NestedBase, string Prefix, int Depth) Locate(string fullRoot, string baseDirectory)
    {
        if (FilePaths.AreSame(fullRoot, baseDirectory))
        {
            return (null, string.Empty, 0);
        }

        if (TryGetRelativeInside(fullRoot, baseDirectory, out var inside))
        {
            return (inside, string.Empty, 0);
        }

        if (TryGetRelativeInside(baseDirectory, fullRoot, out var prefix))
        {
            return (null, prefix, prefix.Count(character => character == '/') + 1);
        }

        return (null, string.Empty, 0);
    }

    private static bool TryGetRelativeInside(string parent, string child, out string relativePath)
    {
        relativePath = string.Empty;
        string relative;
        try
        {
            relative = Path.GetRelativePath(parent, child);
        }
        catch (ArgumentException)
        {
            return false;
        }

        if (relative == "." || relative == ".." || relative.StartsWith("../", StringComparison.Ordinal) ||
            relative.StartsWith("..\\", StringComparison.Ordinal) || Path.IsPathRooted(relative))
        {
            return false;
        }

        relativePath = RuleSet.NormalizeRelativePath(relative);
        return relativePath.Length > 0;
    }

    /// <param name="Patterns">The patterns in file order.</param>
    /// <param name="Prefix">For a file above the root: the path from its folder down to the root.</param>
    private sealed record RuleSource(GitIgnorePattern[] Patterns, string Prefix)
    {
        /// <summary>The last matching pattern decides; false when no pattern matches.</summary>
        public bool TryMatch(string candidatePath, bool isDirectory, out bool isIgnored)
        {
            for (var index = Patterns.Length - 1; index >= 0; index--)
            {
                var pattern = Patterns[index];
                if (pattern.IsMatch(candidatePath, isDirectory))
                {
                    isIgnored = !pattern.IsNegated;
                    return true;
                }
            }

            isIgnored = false;
            return false;
        }
    }
}

/// <summary>The lines of one ignore file and the folder its patterns are relative to.</summary>
/// <remarks>The lines are parsed once, when a filter first needs them; the same file can go into several filters.</remarks>
public sealed class GitIgnoreRuleFile
{
    private GitIgnorePattern[]? _patterns;

    /// <param name="filePath">The file, for diagnostics.</param>
    /// <param name="baseDirectory">The folder the patterns are relative to: the folder of a .gitignore, the work tree for <c>info/exclude</c>.</param>
    /// <param name="lines">The lines of the file.</param>
    /// <param name="isExcludeFile">An exclude file (<c>.git/info/exclude</c>): lower precedence than every .gitignore.</param>
    public GitIgnoreRuleFile(string filePath, string baseDirectory, IReadOnlyList<string> lines, bool isExcludeFile = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(baseDirectory);
        ArgumentNullException.ThrowIfNull(lines);
        FilePath = filePath;
        BaseDirectory = baseDirectory;
        Lines = lines;
        IsExcludeFile = isExcludeFile;
    }

    public string FilePath { get; }

    public string BaseDirectory { get; }

    public IReadOnlyList<string> Lines { get; }

    public bool IsExcludeFile { get; }

    /// <summary>The effective patterns in file order (blank lines and comments left out).</summary>
    public IReadOnlyList<GitIgnorePattern> Patterns => _patterns ??= Lines
        .Select(GitIgnorePattern.TryParse)
        .Where(pattern => pattern is not null)
        .Cast<GitIgnorePattern>()
        .ToArray();
}
