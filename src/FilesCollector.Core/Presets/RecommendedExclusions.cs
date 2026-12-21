namespace FilesCollector.Core.Presets;

/// <summary>
/// The exclude patterns a new preset starts with: build output, dependencies, caches and IDE
/// folders that only make a report long, and files that usually hold secrets. They are
/// ordinary patterns, shown and edited in the "Filters" tab like any other ("Reset to
/// recommended" puts them back).
/// </summary>
public static class RecommendedExclusions
{
    /// <summary>The patterns, in the order they are shown.</summary>
    public static IReadOnlyList<string> Patterns { get; } =
    [
        "**/node_modules/**",
        "**/bin/**",
        "**/obj/**",
        "**/dist/**",
        "**/build/**",
        "**/.venv/**",
        "**/__pycache__/**",
        "**/.idea/**",
        "**/.vs/**",
        "**/coverage/**",
        "**/.env*",
        "**/*.pem",
        "**/*.key",
        "**/*.pfx",
        "**/id_rsa*",
        "**/secrets.json",
    ];

    /// <summary>A new list with the recommended patterns.</summary>
    public static List<string> CreateList() => [.. Patterns];

    /// <summary>Whether <paramref name="patterns"/> are exactly the recommended ones (order and case ignored, blank lines skipped).</summary>
    public static bool AreRecommended(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        var current = patterns.Select(pattern => pattern.Trim()).Where(pattern => pattern.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return current.SetEquals(Patterns);
    }

    /// <summary>The patterns of <paramref name="patterns"/> that are not recommended ones (they would be lost by a reset).</summary>
    public static IReadOnlyList<string> GetCustomPatterns(IEnumerable<string> patterns)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        var recommended = Patterns.ToHashSet(StringComparer.OrdinalIgnoreCase);
        return patterns
            .Select(pattern => pattern.Trim())
            .Where(pattern => pattern.Length > 0 && !recommended.Contains(pattern))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }
}
