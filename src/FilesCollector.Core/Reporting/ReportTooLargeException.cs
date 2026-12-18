namespace FilesCollector.Core.Reporting;

/// <summary>
/// The report grew beyond the limit of its target (for example the clipboard) and was
/// abandoned; nothing was written.
/// </summary>
public sealed class ReportTooLargeException : Exception
{
    public ReportTooLargeException()
        : this(0)
    {
    }

    public ReportTooLargeException(string message)
        : base(message)
    {
    }

    public ReportTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public ReportTooLargeException(long limitBytes)
        : base($"The report is larger than {limitBytes} bytes.")
    {
        LimitBytes = limitBytes;
    }

    /// <summary>The limit that was exceeded, in UTF-8 bytes.</summary>
    public long LimitBytes { get; }
}
