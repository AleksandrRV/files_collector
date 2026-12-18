using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting.Targets;

/// <summary>
/// The report as text in memory (for the clipboard). A manifest describes a file on disk,
/// so this target does not take one.
/// </summary>
public sealed class TextReportTarget : ITextReportTarget
{
    private MemoryStream? _buffer;
    private string? _baseName;
    private string? _text;

    public bool SupportsManifest => false;

    public string ReportFileName => _baseName is null ? throw new InvalidOperationException("The report has not been opened.") : _baseName + ".md";

    public string Text => _text ?? throw new InvalidOperationException("The report has not been committed.");

    public Stream OpenReport(string baseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        if (_buffer is not null)
        {
            throw new InvalidOperationException("The report has already been opened.");
        }

        _baseName = baseName;
        _buffer = new MemoryStream();
        return _buffer;
    }

    public void AddManifest(ReadOnlySpan<byte> utf8Json)
    {
        throw new NotSupportedException("A text report has no manifest.");
    }

    public ReportTargetResult Commit()
    {
        if (_buffer is null)
        {
            throw new InvalidOperationException("The report has not been opened.");
        }

        // ToArray works on a closed MemoryStream too (the writer disposes the stream it gets).
        _text = new UTF8Encoding(false).GetString(_buffer.ToArray());
        _buffer = null;
        return new ReportTargetResult(null, null);
    }

    public void Dispose()
    {
        _buffer?.Dispose();
        _buffer = null;
    }
}
