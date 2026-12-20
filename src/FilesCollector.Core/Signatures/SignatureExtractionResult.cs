namespace FilesCollector.Core.Signatures;

/// <summary>The outcome of a signature extractor.</summary>
/// <param name="ErrorCode">Why there is no content, or a note about it (a syntax warning); null when there is nothing to say.</param>
public sealed record SignatureExtractionResult(bool IsSuccessful, string? Content, string? ExtractorId, string? ErrorCode)
{
    /// <summary>
    /// The language of the content for the report's code block (<c>text</c> for an outline that
    /// is no longer the file's language, as for JSON and YAML); null: the language of the file.
    /// </summary>
    public string? Language { get; init; }
}
