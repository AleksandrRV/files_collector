namespace FilesCollector.Core.Reporting;

/// <summary>The text does not fit into the allowed pages even at the smallest font size.</summary>
public sealed class PdfPageLimitException : Exception
{
    public PdfPageLimitException()
    {
    }

    public PdfPageLimitException(string message)
        : base(message)
    {
    }

    public PdfPageLimitException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    public PdfPageLimitException(int maxPages, int requiredPages, double minimumFontSize)
        : base($"The report needs {requiredPages} pages even at {minimumFontSize} pt; the limit is {maxPages}.")
    {
        MaxPages = maxPages;
        RequiredPages = requiredPages;
        MinimumFontSize = minimumFontSize;
    }

    public int MaxPages { get; }

    /// <summary>The pages the text takes at the smallest font size.</summary>
    public int RequiredPages { get; }

    public double MinimumFontSize { get; }
}
