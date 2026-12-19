namespace FilesCollector.Core.Reporting;

/// <summary>
/// Exports the original files of the plan into a ZIP archive in the outputs folder.
/// </summary>
/// <remarks>
/// <para>
/// The archive holds the files the report would show with their content — the items in
/// <c>Full</c> and <c>Signatures</c> mode — as they are on disk: binary files in
/// <c>Full</c> mode included, signatures not extracted. Listed and excluded items are left
/// out. Every file lies under one folder named after the scan root, at its path relative
/// to the root.
/// </para>
/// <para>
/// The archive appears only when it is complete. A file that cannot be opened is skipped
/// and named in <see cref="ArchiveExportResult.Skipped"/>.
/// </para>
/// </remarks>
public interface IArchiveExporter
{
    /// <param name="request">The report request of the current plan: root, preset name, plan and limits.</param>
    /// <param name="includeReport">Whether the Markdown report (and the manifest, if asked for) is added to the archive.</param>
    /// <param name="progress">Archived files so far.</param>
    ArchiveExportResult Export(ReportGenerationRequest request, bool includeReport, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken);
}

/// <param name="ArchivePath">The finished archive in the outputs folder.</param>
/// <param name="RootFolderName">The top folder of the archive, named after the scan root.</param>
/// <param name="FileCount">Original files stored in the archive.</param>
/// <param name="TotalBytes">Their total size before compression.</param>
/// <param name="Skipped">Files of the plan that could not be archived, with the reason.</param>
/// <param name="ReportFileName">The report inside the archive; null when it was not included.</param>
public sealed record ArchiveExportResult(
    string ArchivePath,
    string RootFolderName,
    int FileCount,
    long TotalBytes,
    IReadOnlyList<ArchiveSkippedFile> Skipped,
    string? ReportFileName);

/// <param name="Reason">A reason code (<see cref="ReasonCodes"/>).</param>
/// <param name="Detail">The system message, when there is one.</param>
public sealed record ArchiveSkippedFile(string RelativePath, string Reason, string? Detail = null);
