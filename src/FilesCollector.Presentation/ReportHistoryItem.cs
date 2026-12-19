namespace FilesCollector.Presentation;

/// <summary>A previously generated report or ZIP archive shown in the History tab.</summary>
/// <param name="ManifestPath">The <c>manifest.json</c> of the report; null when it has none (the default).</param>
public sealed record ReportHistoryItem(string FilePath, string DisplayName, string Details, string? ManifestPath = null)
{
    public bool HasManifest => ManifestPath is not null;

    /// <summary>A ZIP archive of the original files rather than a Markdown report.</summary>
    public bool IsArchive => FilePath.EndsWith(".zip", StringComparison.OrdinalIgnoreCase);

    /// <summary>A PDF of the report rather than the Markdown file.</summary>
    public bool IsPdf => FilePath.EndsWith(".pdf", StringComparison.OrdinalIgnoreCase);

    /// <summary>The Markdown report itself, whose text can be copied.</summary>
    public bool IsMarkdown => FilePath.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
}
