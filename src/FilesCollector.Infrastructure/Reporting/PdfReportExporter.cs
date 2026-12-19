using FilesCollector.Core;
using FilesCollector.Core.Reporting;
using FilesCollector.Infrastructure.Pdf;
using FilesCollector.Infrastructure.Reporting.Targets;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// The PDF export: the report is rendered as text (the same bytes as the Markdown file),
/// then laid out in a monospaced font that shrinks until it fits into the page limit
/// (<see cref="PdfTextLayout"/>), and written to <c>outputs/yyyy.MM.dd_HH.mm.ss_Preset.pdf</c>
/// through a temporary file.
/// </summary>
public sealed class PdfReportExporter : IPdfReportExporter
{
    /// <summary>
    /// The largest report laid out: 128 MiB of text. Even at the smallest font size, 50 pages
    /// hold about 30 million characters, so a larger report would not fit a sensible limit.
    /// </summary>
    public const long MaxReportBytes = 128L * 1024 * 1024;

    private readonly IAppPaths _appPaths;
    private readonly IClock _clock;
    private readonly IReportWriter _reportWriter;
    private readonly MonospaceFontLocator _fonts;

    public PdfReportExporter(IAppPaths appPaths, IClock clock, IReportWriter reportWriter, MonospaceFontLocator fonts)
    {
        _appPaths = appPaths;
        _clock = clock;
        _reportWriter = reportWriter;
        _fonts = fonts;
    }

    public PdfExportResult Export(ReportGenerationRequest request, PdfExportOptions options, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(options.MaxPages);

        // Before the report is rendered: without a font nothing can be written.
        var font = _fonts.GetFont();
        string text;
        ReportGenerationResult report;
        using (var target = new TextReportTarget(MaxReportBytes))
        {
            report = _reportWriter.Write(request with { CreateManifest = false }, target, progress, cancellationToken);
            text = target.Text;
        }

        cancellationToken.ThrowIfCancellationRequested();
        Directory.CreateDirectory(_appPaths.OutputsDirectory);
        var pdfPath = CreatePdfPath(Path.GetFileNameWithoutExtension(report.ReportFileName));
        var temporaryPath = pdfPath + ".tmp";
        PdfTextLayout layout;
        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16))
            {
                var pages = progress is null
                    ? null
                    : new PageProgress(page => progress.Report(new ReportGenerationProgress(page.Page, page.PageCount, Path.GetFileName(pdfPath), ExportStage.Pdf)));
                layout = PdfTextDocumentWriter.Write(text, font, options.MaxPages, options.AllowColumns, Path.GetFileNameWithoutExtension(pdfPath), _clock.Now, stream, pages, cancellationToken);
            }

            File.Move(temporaryPath, pdfPath, true);
        }
        catch
        {
            TryDelete(temporaryPath);
            throw;
        }

        return new PdfExportResult(
            pdfPath,
            layout.PageCount,
            layout.FontSize,
            layout.Columns,
            font.PostScriptName,
            report.FullCount + report.SignaturesCount + report.ListedCount);
    }

    /// <summary>Passes page progress on at once, in order (unlike <see cref="Progress{T}"/>, which posts).</summary>
    private sealed class PageProgress(Action<(int Page, int PageCount)> report) : IProgress<(int Page, int PageCount)>
    {
        public void Report((int Page, int PageCount) value) => report(value);
    }

    private string CreatePdfPath(string baseName)
    {
        var path = Path.Combine(_appPaths.OutputsDirectory, baseName + ".pdf");
        var suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(_appPaths.OutputsDirectory, $"{baseName}_{suffix:D2}.pdf");
            suffix++;
        }

        return path;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
