namespace FilesCollector.Core.Reporting;

public interface IReportWriter
{
    /// <summary>Writes the report into a new Markdown file in the outputs folder.</summary>
    ReportGenerationResult Write(ReportGenerationRequest request, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken);

    /// <summary>
    /// Writes the report into <paramref name="target"/> and commits it. The caller owns the
    /// target and disposes it; when the method throws, the target is left uncommitted, so
    /// disposing it removes what was written.
    /// </summary>
    ReportGenerationResult Write(ReportGenerationRequest request, IReportTarget target, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken);
}
