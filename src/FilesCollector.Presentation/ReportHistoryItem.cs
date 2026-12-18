namespace FilesCollector.Presentation;

/// <summary>A previously generated report shown in the History tab.</summary>
/// <param name="ManifestPath">The <c>manifest.json</c> of the report; null when it has none (the default).</param>
public sealed record ReportHistoryItem(string FilePath, string DisplayName, string Details, string? ManifestPath = null)
{
    public bool HasManifest => ManifestPath is not null;
}
