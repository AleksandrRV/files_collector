using System.Collections.Concurrent;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Ignore;

/// <summary>
/// Evaluates paths against the rules of a single .gitignore file.
/// </summary>
/// <remarks>
/// Matching follows gitignore(5): the last matching pattern decides the result,
/// a negation pattern ("!") re-includes a path, and a path inside an ignored
/// directory stays ignored because Git never descends into it. The ".git" entry
/// itself is always ignored, as it is by Git. Patterns are
/// relative to the directory that contains the .gitignore file, so the filter
/// keeps the path of that directory relative to the scan root.
/// </remarks>
public sealed class GitIgnoreFilter
{
    private const string GitMetadataName = ".git";

    private readonly IReadOnlyList<GitIgnorePattern> _patterns;
    private readonly string _baseRelativePath;
    private readonly ConcurrentDictionary<string, bool> _directoryDecisions = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, bool>.AlternateLookup<ReadOnlySpan<char>> _directoryDecisionsBySpan;

    private GitIgnoreFilter(string filePath, string baseRelativePath, IReadOnlyList<GitIgnorePattern> patterns)
    {
        FilePath = filePath;
        _baseRelativePath = baseRelativePath;
        _patterns = patterns;
        _directoryDecisionsBySpan = _directoryDecisions.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    /// <summary>Absolute path of the .gitignore file the rules were read from.</summary>
    public string FilePath { get; }

    /// <summary>Number of effective patterns, ignoring blank lines and comments.</summary>
    public int PatternCount => _patterns.Count;

    public bool IsEmpty => _patterns.Count == 0;

    /// <summary>
    /// Reads a .gitignore file and builds a filter for the given scan root.
    /// </summary>
    /// <param name="filePath">Absolute or relative path of the .gitignore file.</param>
    /// <param name="rootPath">Scan root the evaluated relative paths belong to.</param>
    public static GitIgnoreFilter Load(string filePath, string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var lines = File.ReadAllLines(filePath);
        return Create(filePath, rootPath, lines);
    }

    /// <summary>Builds a filter from already loaded .gitignore lines.</summary>
    public static GitIgnoreFilter Create(string filePath, string rootPath, IEnumerable<string> lines)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(lines);

        var fullPath = Path.GetFullPath(filePath);
        var patterns = lines
            .Select(GitIgnorePattern.TryParse)
            .Where(pattern => pattern is not null)
            .Cast<GitIgnorePattern>()
            .ToArray();

        return new GitIgnoreFilter(fullPath, GetBaseRelativePath(fullPath, rootPath), patterns);
    }

    /// <summary>
    /// Returns <c>true</c> when the entry is ignored by the .gitignore file.
    /// </summary>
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

        if (_patterns.Count == 0)
        {
            return false;
        }

        if (!TryGetPathRelativeToBase(normalizedPath, out var candidatePath))
        {
            return false;
        }

        // Walk the ancestors first: Git never looks inside an ignored directory,
        // so a negation pattern cannot re-include a file below it.
        var separatorIndex = candidatePath.IndexOf('/');
        while (separatorIndex >= 0)
        {
            if (IsDirectoryIgnored(candidatePath.AsSpan(0, separatorIndex)))
            {
                return true;
            }

            separatorIndex = candidatePath.IndexOf('/', separatorIndex + 1);
        }

        return isDirectory ? IsDirectoryIgnored(candidatePath) : Evaluate(candidatePath, isDirectory: false);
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

        if (_patterns.Count == 0 || !TryGetPathRelativeToBase(normalizedPath, out var candidatePath))
        {
            return false;
        }

        return isDirectory ? IsDirectoryIgnored(candidatePath) : Evaluate(candidatePath, isDirectory: false);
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

    /// <summary>The last matching pattern decides, so the patterns are tried from the last one.</summary>
    private bool Evaluate(string candidatePath, bool isDirectory)
    {
        for (var index = _patterns.Count - 1; index >= 0; index--)
        {
            var pattern = _patterns[index];
            if (pattern.IsMatch(candidatePath, isDirectory))
            {
                return !pattern.IsNegated;
            }
        }

        return false;
    }

    private bool TryGetPathRelativeToBase(string normalizedPath, out string candidatePath)
    {
        if (_baseRelativePath.Length == 0)
        {
            candidatePath = normalizedPath;
            return true;
        }

        if (normalizedPath.Length > _baseRelativePath.Length &&
            normalizedPath[_baseRelativePath.Length] == '/' &&
            normalizedPath.StartsWith(_baseRelativePath, StringComparison.OrdinalIgnoreCase))
        {
            candidatePath = normalizedPath[(_baseRelativePath.Length + 1)..];
            return true;
        }

        // The entry is outside the directory the .gitignore file applies to.
        candidatePath = string.Empty;
        return false;
    }

    private static string GetBaseRelativePath(string gitIgnoreFullPath, string rootPath)
    {
        var directory = Path.GetDirectoryName(gitIgnoreFullPath);
        if (string.IsNullOrEmpty(directory))
        {
            return string.Empty;
        }

        string relativePath;
        try
        {
            relativePath = Path.GetRelativePath(Path.GetFullPath(rootPath), directory);
        }
        catch (ArgumentException)
        {
            return string.Empty;
        }

        // A .gitignore stored outside the scan root (or on another drive) cannot be
        // anchored to a subdirectory, so its patterns apply from the root.
        if (relativePath.StartsWith("..", StringComparison.Ordinal) || Path.IsPathRooted(relativePath))
        {
            return string.Empty;
        }

        return RuleSet.NormalizeRelativePath(relativePath);
    }
}
