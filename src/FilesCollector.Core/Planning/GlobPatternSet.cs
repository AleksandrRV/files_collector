using System.Collections.Concurrent;
using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Planning;

/// <summary>
/// The include or exclude patterns of a preset, compiled once and safe to use from several
/// threads. A path matches when any pattern matches the whole relative path or, for a
/// pattern that can match a value without "/", the bare file name: "*.cs" selects C# files
/// in every folder, while "src/*.cs" selects only the direct children of src.
/// </summary>
public sealed class GlobPatternSet
{
    /// <summary>Recently used sets: a recalculation of the plan reuses the compiled patterns.</summary>
    private static readonly ConcurrentDictionary<string, GlobPatternSet> Cache = new(StringComparer.Ordinal);
    private const int CacheLimit = 64;

    private readonly PatternIndex _rootFilePatterns;
    private readonly PatternIndex _nestedPathPatterns;
    private readonly PatternIndex _fileNamePatterns;

    private GlobPatternSet(GlobPattern[] patterns)
    {
        Count = patterns.Length;
        // A pattern that cannot match a "/" cannot match a path inside a folder; one with a
        // literal "/" cannot match a bare file name. Both checks are skipped then.
        _rootFilePatterns = new PatternIndex(patterns);
        _nestedPathPatterns = new PatternIndex(patterns.Where(pattern => pattern.CanMatchSlash));
        _fileNamePatterns = new PatternIndex(patterns.Where(pattern => pattern.CanMatchWithoutSlash));
    }

    public static GlobPatternSet Empty { get; } = new([]);

    /// <summary>Number of patterns that can match (blank ones are dropped).</summary>
    public int Count { get; }

    public bool IsEmpty => Count == 0;

    /// <summary>Compiles <paramref name="patterns"/>, or returns the set compiled for the same patterns before.</summary>
    public static GlobPatternSet Create(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        var list = patterns as IReadOnlyCollection<string> ?? patterns.ToArray();
        if (list.Count == 0)
        {
            return Empty;
        }

        // Patterns are lines of text, so the separator cannot occur inside one.
        var key = string.Join('\u0001', list);
        if (Cache.TryGetValue(key, out var cached))
        {
            return cached;
        }

        var set = new GlobPatternSet(list.Select(GlobPattern.Create).OfType<GlobPattern>().ToArray());
        if (Cache.Count >= CacheLimit)
        {
            Cache.Clear();
        }

        Cache[key] = set;
        return set;
    }

    /// <summary>True when any pattern matches <paramref name="relativePath"/> ("/" or "\" separated).</summary>
    public bool IsMatch(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        return Count > 0 && IsMatch(GlobPath.Create(relativePath));
    }

    /// <summary>True when any pattern matches the path; for checking one path against several sets.</summary>
    public bool IsMatch(in GlobPath path)
    {
        var value = path.Value.AsSpan();
        if (path.FileNameStart == 0)
        {
            // A file in the root: its path is its name.
            return _rootFilePatterns.IsMatch(value, path.IsSimple);
        }

        return _nestedPathPatterns.IsMatch(value, path.IsSimple) ||
            _fileNamePatterns.IsMatch(value[path.FileNameStart..], path.IsSimple);
    }

    /// <summary>
    /// Patterns grouped by the first or last character a match must have, so a value is
    /// checked only against the patterns that can match it: "src/**" only for values that
    /// start with "s", "*.md" only for values that end with "d". Patterns that start and end
    /// with a wildcard are always checked.
    /// </summary>
    private sealed class PatternIndex
    {
        private const int AsciiCount = 128;

        private readonly GlobPattern[] _all;
        private readonly GlobPattern[] _unanchored;
        private readonly GlobPattern[]?[] _byFirstCharacter = new GlobPattern[]?[AsciiCount];
        private readonly GlobPattern[]?[] _byLastCharacter = new GlobPattern[]?[AsciiCount];

        public PatternIndex(IEnumerable<GlobPattern> patterns)
        {
            _all = patterns.ToArray();
            _unanchored = _all.Where(pattern => pattern.FirstCharacter == '\0' && pattern.LastCharacter == '\0').ToArray();
            foreach (var group in _all.Where(pattern => pattern.FirstCharacter != '\0').GroupBy(pattern => pattern.FirstCharacter))
            {
                _byFirstCharacter[group.Key] = group.ToArray();
            }

            foreach (var group in _all.Where(pattern => pattern.FirstCharacter == '\0' && pattern.LastCharacter != '\0').GroupBy(pattern => pattern.LastCharacter))
            {
                _byLastCharacter[group.Key] = group.ToArray();
            }
        }

        public bool IsMatch(ReadOnlySpan<char> value, bool isSimple)
        {
            if (!isSimple || value.IsEmpty)
            {
                // The regex decides these; no shortcut applies.
                return AnyMatch(_all, value, isSimple);
            }

            return AnyMatch(_byFirstCharacter[ToUpperAscii(value[0]) is var first and < (char)AsciiCount ? first : 0], value, isSimple) ||
                AnyMatch(_byLastCharacter[ToUpperAscii(value[^1]) is var last and < (char)AsciiCount ? last : 0], value, isSimple) ||
                AnyMatch(_unanchored, value, isSimple);
        }

        private static bool AnyMatch(GlobPattern[]? patterns, ReadOnlySpan<char> value, bool isSimple)
        {
            if (patterns is null)
            {
                return false;
            }

            foreach (var pattern in patterns)
            {
                if (pattern.IsMatch(value, isSimple))
                {
                    return true;
                }
            }

            return false;
        }

        private static char ToUpperAscii(char character) => character is >= 'a' and <= 'z' ? (char)(character - 32) : character;
    }
}

/// <summary>A relative path prepared once for matching against <see cref="GlobPatternSet"/>s.</summary>
public readonly struct GlobPath
{
    private GlobPath(string value, int fileNameStart, bool isSimple)
    {
        Value = value;
        FileNameStart = fileNameStart;
        IsSimple = isSimple;
    }

    /// <summary>The normalized path ("/" separated, no leading or trailing "/").</summary>
    public string Value { get; }

    /// <summary>Index of the file name in <see cref="Value"/> (0 for a file in the root).</summary>
    public int FileNameStart { get; }

    /// <summary>Whether the fast matcher may decide (see <c>GlobPattern.IsSimpleValue</c>).</summary>
    public bool IsSimple { get; }

    public static GlobPath Create(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var normalizedPath = RuleSet.NormalizeRelativePath(relativePath);
        return new GlobPath(normalizedPath, normalizedPath.LastIndexOf('/') + 1, GlobPattern.IsSimpleValue(normalizedPath));
    }
}
