namespace FilesCollector.Core.Planning;

public static class GlobMatcher
{
    /// <summary>
    /// True when any of <paramref name="patterns"/> matches <paramref name="relativePath"/>
    /// (see <see cref="GlobPatternSet"/>). For many paths, compile the patterns once with
    /// <see cref="GlobPatternSet.Create"/> instead.
    /// </summary>
    public static bool IsMatch(string relativePath, IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        ArgumentNullException.ThrowIfNull(patterns);
        return GlobPatternSet.Create(patterns).IsMatch(relativePath);
    }
}
