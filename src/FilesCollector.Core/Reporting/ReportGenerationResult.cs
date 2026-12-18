using FilesCollector.Core.Rules;

namespace FilesCollector.Core.Reporting;

/// <param name="ReportFileName">The name of the report, for example <c>2026.09.25_18.00.00_Backend.md</c>.</param>
/// <param name="ReportPath">The file that holds the report (see <see cref="ReportTargetResult.ReportPath"/>).</param>
/// <param name="ManifestPath">The manifest file; null when none was written (the default).</param>
public sealed record ReportGenerationResult(
    string ReportFileName,
    string? ReportPath,
    string? ManifestPath,
    int FullCount,
    int SignaturesCount,
    int ListedCount,
    int ExcludedCount,
    IReadOnlyList<ReportFileResult> Files);

public sealed record ReportFileResult(
    string RelativePath,
    CollectionMode Mode,
    long? SizeBytes,
    string? Reason);
