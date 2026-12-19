namespace FilesCollector.Core.Reporting;

/// <summary>
/// Saves the full text of the report as one PDF in the outputs folder, set in a monospaced
/// font that shrinks until the text fits into the allowed number of pages. The PDF holds
/// real text: it can be selected, copied and searched.
/// </summary>
public interface IPdfReportExporter
{
    /// <param name="request">The report request of the current plan.</param>
    /// <param name="options">The page limit and whether columns are allowed.</param>
    /// <exception cref="PdfPageLimitException">The text does not fit even at the smallest font size.</exception>
    /// <exception cref="ReportTooLargeException">The report is too large to be laid out in memory.</exception>
    /// <exception cref="FileNotFoundException">No suitable font is installed.</exception>
    PdfExportResult Export(ReportGenerationRequest request, PdfExportOptions options, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken);
}

/// <param name="MaxPages">The most pages the PDF may have.</param>
/// <param name="AllowColumns">Whether a page may be split into columns when the text would otherwise get small.</param>
public sealed record PdfExportOptions(int MaxPages, bool AllowColumns = true);

/// <param name="PdfPath">The PDF in the outputs folder.</param>
/// <param name="PageCount">Its pages (at most the limit).</param>
/// <param name="FontSize">The font size the text was set in, in points.</param>
/// <param name="Columns">Columns per page.</param>
/// <param name="FontName">The font, for example "Consolas".</param>
/// <param name="FileCount">Files in the report (full, signatures and listed).</param>
public sealed record PdfExportResult(string PdfPath, int PageCount, double FontSize, int Columns, string FontName, int FileCount);
