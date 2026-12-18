using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting.Targets;

/// <summary>
/// The report as text in memory (for the clipboard). A manifest describes a file on disk,
/// so this target does not take one.
/// </summary>
/// <remarks>
/// The text is held in memory twice for a moment (bytes, then the string), so the target
/// accepts a limit: a report that passes it is abandoned at once with
/// <see cref="ReportTooLargeException"/>, before it fills the memory.
/// </remarks>
public sealed class TextReportTarget : ITextReportTarget
{
    private readonly long _maxBytes;
    private LimitedMemoryStream? _buffer;
    private string? _baseName;
    private string? _text;

    /// <param name="maxBytes">The largest report accepted, in UTF-8 bytes.</param>
    public TextReportTarget(long maxBytes = long.MaxValue)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxBytes);
        _maxBytes = maxBytes;
    }

    public bool SupportsManifest => false;

    public long MaxReportBytes => _maxBytes;

    public string ReportFileName => _baseName is null ? throw new InvalidOperationException("The report has not been opened.") : _baseName + ".md";

    public string Text => _text ?? throw new InvalidOperationException("The report has not been committed.");

    public Stream OpenReport(string baseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        if (_buffer is not null || _text is not null)
        {
            throw new InvalidOperationException("The report has already been opened.");
        }

        _baseName = baseName;
        _buffer = new LimitedMemoryStream(_maxBytes);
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

    private sealed class LimitedMemoryStream(long maxBytes) : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count)
        {
            EnsureRoom(count);
            base.Write(buffer, offset, count);
        }

        public override void Write(ReadOnlySpan<byte> buffer)
        {
            EnsureRoom(buffer.Length);
            base.Write(buffer);
        }

        public override void WriteByte(byte value)
        {
            EnsureRoom(1);
            base.WriteByte(value);
        }

        private void EnsureRoom(int count)
        {
            if (Length + count > maxBytes)
            {
                throw new ReportTooLargeException(maxBytes);
            }
        }
    }
}
