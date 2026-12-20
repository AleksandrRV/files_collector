using System.Security.Cryptography;
using FilesCollector.Core;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// The first part of report generation: reads one file of the plan and decides how it
/// appears in the report — its final mode, size, encoding, reason and hash.
/// </summary>
/// <remarks>
/// The inventory may be minutes old, so the state that matters is checked again here: a
/// file that has become a link is not read (unless the preset follows links), a file that
/// has grown beyond the size limit is listed instead of loaded, binary content and text
/// that cannot be decoded are listed, and a signature extraction that fails lists the file.
/// The content is returned next to the metadata, not inside it: the renderer writes it out
/// at once and only the metadata is kept for the index and the manifest.
/// </remarks>
internal sealed class ReportFileClassifier
{
    private readonly IReadOnlyList<ISignatureExtractor> _signatureExtractors;

    public ReportFileClassifier(IReadOnlyList<ISignatureExtractor> signatureExtractors)
    {
        _signatureExtractors = signatureExtractors;
    }

    /// <param name="item">An item of the plan that is not excluded.</param>
    /// <param name="request">The limits of the preset.</param>
    /// <param name="legacyEncoding">The encoding for text that is neither UTF-8 nor UTF-16.</param>
    /// <param name="computeHash">Whether the SHA-256 of the file is calculated (for the manifest or the metadata blocks).</param>
    public ClassifiedContent Classify(CollectionPlanItem item, ReportGenerationRequest request, Encoding legacyEncoding, bool computeHash)
    {
        if (item.Mode == CollectionMode.Listed)
        {
            return Omitted(item, item.Reason ?? ReasonCodes.ContentOmitted, null);
        }

        try
        {
            var content = ReadContent(item.FullPath, request.MaxFileSizeBytes, request.FollowReparsePoints);
            if (content.OmittedReason is not null)
            {
                return Omitted(item, content.OmittedReason, content.SizeBytes);
            }

            var bytes = content.Bytes!;
            var decoded = TextContentDecoder.Decode(bytes, legacyEncoding);
            if (decoded.Kind == TextContentKind.Binary)
            {
                return Omitted(item, ReasonCodes.BinaryFile, bytes.LongLength);
            }

            if (decoded.Kind == TextContentKind.DecodeFailed || decoded.Content is null)
            {
                return Omitted(item, ReasonCodes.DecodeFailed, bytes.LongLength);
            }

            var normalizedContent = MarkdownReportRenderer.NormalizeLineEndings(decoded.Content);
            var hash = computeHash ? Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant() : null;
            if (item.Mode == CollectionMode.Signatures)
            {
                var extractor = _signatureExtractors.FirstOrDefault(candidate => candidate.CanHandle(Path.GetExtension(item.RelativePath)));
                if (extractor is null)
                {
                    return new ClassifiedContent(new ClassifiedFile(item, CollectionMode.Listed, null, ReasonCodes.SignatureExtractorUnavailable, bytes.LongLength, hash), null);
                }

                var extraction = extractor.Extract(item.FullPath, normalizedContent, request.Signatures);
                if (!extraction.IsSuccessful || string.IsNullOrWhiteSpace(extraction.Content))
                {
                    return new ClassifiedContent(
                        new ClassifiedFile(item, CollectionMode.Listed, null, extraction.ErrorCode ?? ReasonCodes.SignatureExtractionFailed, bytes.LongLength, hash, extraction.ExtractorId),
                        null);
                }

                return new ClassifiedContent(
                    new ClassifiedFile(item, CollectionMode.Signatures, decoded.EncodingName, extraction.ErrorCode, bytes.LongLength, hash, extraction.ExtractorId, extraction.Language),
                    MarkdownReportRenderer.NormalizeLineEndings(extraction.Content));
            }

            return new ClassifiedContent(new ClassifiedFile(item, CollectionMode.Full, decoded.EncodingName, null, bytes.LongLength, hash), normalizedContent);
        }
        catch (UnauthorizedAccessException)
        {
            return Omitted(item, ReasonCodes.AccessDenied, null);
        }
        catch (IOException)
        {
            return Omitted(item, ReasonCodes.ReadFailed, null);
        }
    }

    private static ClassifiedContent Omitted(CollectionPlanItem item, string reason, long? actualSizeBytes)
    {
        return new ClassifiedContent(new ClassifiedFile(item, CollectionMode.Listed, null, reason, actualSizeBytes), null);
    }

    /// <summary>
    /// Reads the file for the report: a file that has become a link is not read (unless the
    /// preset follows links), and a file that has grown beyond the limit, even while it is
    /// being read, is listed instead of loaded.
    /// </summary>
    private static FileContent ReadContent(string path, long maxFileSizeBytes, bool followReparsePoints)
    {
        if (!followReparsePoints && File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
        {
            return FileContent.Omitted(ReasonCodes.FileLink, null);
        }

        // A file larger than an array can hold is over any limit.
        var limit = Math.Min(maxFileSizeBytes, Array.MaxLength - 1L);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.SequentialScan);
        var length = stream.Length;
        if (length > limit)
        {
            return FileContent.Omitted(ReasonCodes.SizeLimit, length);
        }

        // Read at most one byte more than the limit: the file may still grow (a log being written).
        using var buffer = new MemoryStream((int)length);
        var chunk = new byte[81920];
        int read;
        while ((read = stream.Read(chunk, 0, (int)Math.Min(chunk.Length, limit + 1 - buffer.Length))) > 0)
        {
            buffer.Write(chunk, 0, read);
            if (buffer.Length > limit)
            {
                return FileContent.Omitted(ReasonCodes.SizeLimit, Math.Max(length, buffer.Length));
            }
        }

        return FileContent.Read(buffer.ToArray());
    }

    private sealed record FileContent(byte[]? Bytes, string? OmittedReason, long? SizeBytes)
    {
        public static FileContent Read(byte[] bytes) => new(bytes, null, bytes.LongLength);

        public static FileContent Omitted(string reason, long? sizeBytes) => new(null, reason, sizeBytes);
    }
}

/// <summary>What the report says about one file; kept in memory for the index and the manifest.</summary>
/// <param name="Mode">The final mode: a file that could not be read or rendered is <see cref="CollectionMode.Listed"/>.</param>
/// <param name="Reason">Why the content is missing, or a note of the extractor; null for a plain read.</param>
/// <param name="ActualSizeBytes">The size seen when the file was read or checked; null when it was not.</param>
/// <param name="Hash">SHA-256 of the file bytes; null when the file was not read or no hash was asked for.</param>
/// <param name="ContentLanguage">The language of the code block when it is not the file's (signatures of JSON and YAML are <c>text</c>).</param>
internal sealed record ClassifiedFile(
    CollectionPlanItem Item,
    CollectionMode Mode,
    string? EncodingName,
    string? Reason,
    long? ActualSizeBytes,
    string? Hash = null,
    string? ExtractorId = null,
    string? ContentLanguage = null)
{
    /// <summary>
    /// The size shown in the index, the metadata block and the manifest alike: the actual
    /// size when the file was read or checked, otherwise the size from the inventory.
    /// </summary>
    public long? SizeBytes => ActualSizeBytes ?? Item.SizeBytes;
}

/// <param name="Content">The text to render (full content or signatures, LF line endings); null for a listed file.</param>
internal sealed record ClassifiedContent(ClassifiedFile File, string? Content);
