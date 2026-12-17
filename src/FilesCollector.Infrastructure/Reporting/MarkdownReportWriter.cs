using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using FilesCollector.Core;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Core.FileSystem;

namespace FilesCollector.Infrastructure.Reporting;

public sealed class MarkdownReportWriter : IReportWriter
{
    private static readonly JsonSerializerOptions ManifestSerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly IAppPaths _appPaths;
    private readonly IClock _clock;
    private readonly IReadOnlyList<ISignatureExtractor> _signatureExtractors;

    public MarkdownReportWriter(IAppPaths appPaths, IClock clock, IEnumerable<ISignatureExtractor> signatureExtractors)
    {
        _appPaths = appPaths;
        _clock = clock;
        _signatureExtractors = signatureExtractors.ToArray();
        CleanupTemporaryFiles();
    }

    public ReportGenerationResult Write(ReportGenerationRequest request, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        Directory.CreateDirectory(_appPaths.OutputsDirectory);

        var outputPath = CreateOutputPath(request.PresetName);
        var manifestPath = Path.ChangeExtension(outputPath, ".manifest.json");
        var temporaryPath = outputPath + ".tmp";
        var temporaryManifestPath = manifestPath + ".tmp";
        var includedItems = request.Plan.Items.Where(item => item.Mode != CollectionMode.Excluded).ToArray();
        var renderedFiles = new List<RenderedFile>(includedItems.Length);
        var legacyEncoding = LegacyTextEncodingResolver.GetEncoding(request.LegacyTextCodePage);

        try
        {
            for (var index = 0; index < includedItems.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = includedItems[index];
                renderedFiles.Add(RenderFile(item, request, legacyEncoding));
                progress?.Report(new ReportGenerationProgress(index + 1, includedItems.Length, item.RelativePath));
            }

            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream, new UTF8Encoding(false)) { NewLine = "\n" })
            {
                WriteReport(writer, request, renderedFiles);
            }

            File.Move(temporaryPath, outputPath, true);
            var reportHash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(outputPath))).ToLowerInvariant();
            WriteManifest(temporaryManifestPath, manifestPath, request, outputPath, reportHash, renderedFiles);
            var results = renderedFiles
                .Select(file => new ReportFileResult(file.Item.RelativePath, file.Mode, file.SizeBytes, file.Reason))
                .ToArray();
            return new ReportGenerationResult(
                outputPath,
                manifestPath,
                results.Count(file => file.Mode == CollectionMode.Full),
                results.Count(file => file.Mode == CollectionMode.Signatures),
                results.Count(file => file.Mode == CollectionMode.Listed),
                request.Plan.ExcludedCount,
                results);
        }
        catch
        {
            DeleteIfExists(temporaryPath);
            DeleteIfExists(temporaryManifestPath);
            DeleteIfExists(outputPath);
            throw;
        }
    }

    private RenderedFile RenderFile(CollectionPlanItem item, ReportGenerationRequest request, Encoding legacyEncoding)
    {
        if (item.Mode == CollectionMode.Listed)
        {
            return new RenderedFile(item, CollectionMode.Listed, null, null, item.Reason ?? ReasonCodes.ContentOmitted);
        }

        try
        {
            var content = ReadContent(item.FullPath, request.MaxFileSizeBytes, request.FollowReparsePoints);
            if (content.OmittedReason is not null)
            {
                return new RenderedFile(item, CollectionMode.Listed, null, null, content.OmittedReason, content.SizeBytes);
            }

            var bytes = content.Bytes!;
            var decoded = TextContentDecoder.Decode(bytes, legacyEncoding);
            if (decoded.Kind == TextContentKind.Binary)
            {
                return new RenderedFile(item, CollectionMode.Listed, null, null, ReasonCodes.BinaryFile, bytes.LongLength);
            }

            if (decoded.Kind == TextContentKind.DecodeFailed || decoded.Content is null)
            {
                return new RenderedFile(item, CollectionMode.Listed, null, null, ReasonCodes.DecodeFailed, bytes.LongLength);
            }

            var normalizedContent = NormalizeLineEndings(decoded.Content);
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            if (item.Mode == CollectionMode.Signatures)
            {
                var extractor = _signatureExtractors.FirstOrDefault(candidate => candidate.CanHandle(Path.GetExtension(item.RelativePath)));
                if (extractor is null)
                {
                    return new RenderedFile(item, CollectionMode.Listed, null, null, ReasonCodes.SignatureExtractorUnavailable, bytes.LongLength, hash);
                }

                var extraction = extractor.Extract(item.FullPath, normalizedContent);
                if (!extraction.IsSuccessful || string.IsNullOrWhiteSpace(extraction.Content))
                {
                    return new RenderedFile(item, CollectionMode.Listed, null, null, extraction.ErrorCode ?? ReasonCodes.SignatureExtractionFailed, bytes.LongLength, hash, extraction.ExtractorId);
                }

                return new RenderedFile(item, CollectionMode.Signatures, NormalizeLineEndings(extraction.Content), decoded.EncodingName, extraction.ErrorCode, bytes.LongLength, hash, extraction.ExtractorId);
            }

            return new RenderedFile(item, CollectionMode.Full, normalizedContent, decoded.EncodingName, null, bytes.LongLength, hash);
        }
        catch (UnauthorizedAccessException)
        {
            return new RenderedFile(item, CollectionMode.Listed, null, null, ReasonCodes.AccessDenied);
        }
        catch (IOException)
        {
            return new RenderedFile(item, CollectionMode.Listed, null, null, ReasonCodes.ReadFailed);
        }
    }

    /// <summary>
    /// Reads the file for the report. The inventory may be minutes old, so the state that
    /// matters is checked again here: a file that has become a link is not read (unless the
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

    private void WriteReport(StreamWriter writer, ReportGenerationRequest request, IReadOnlyList<RenderedFile> files)
    {
        writer.WriteLine("<!-- files-collector-report: 1 -->");
        writer.WriteLine("# Files Collector report");
        writer.WriteLine();

        if (!string.IsNullOrWhiteSpace(request.PrefixContent))
        {
            writer.WriteLine(NormalizeLineEndings(request.PrefixContent).TrimEnd());
            writer.WriteLine();
        }

        writer.WriteLine("## Report metadata");
        writer.WriteLine();
        writer.WriteLine("```yaml");
        writer.WriteLine($"created_at: {_clock.Now:O}");
        writer.WriteLine($"root: {EscapeYaml(request.RedactRootPath ? "<redacted>" : request.RootPath)}");
        writer.WriteLine($"preset: {EscapeYaml(request.PresetName)}");
        writer.WriteLine($"prefix_preset: {EscapeYaml(request.PrefixPresetName)}");
        writer.WriteLine($"included:");
        writer.WriteLine($"  full: {files.Count(file => file.Mode == CollectionMode.Full)}");
        writer.WriteLine($"  signatures: {files.Count(file => file.Mode == CollectionMode.Signatures)}");
        writer.WriteLine($"  listed: {files.Count(file => file.Mode == CollectionMode.Listed)}");
        writer.WriteLine($"excluded: {request.Plan.ExcludedCount}");
        writer.WriteLine("```");
        writer.WriteLine();
        writer.WriteLine("## File index");
        writer.WriteLine();
        writer.WriteLine("| # | Path | Mode | Bytes | Status |");
        writer.WriteLine("|--:|---|---|---:|---|");
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            writer.WriteLine($"| {index + 1} | {FormatTableCode(file.Item.RelativePath)} | {file.Mode} | {file.SizeBytes ?? 0} | {file.Reason ?? "read"} |");
        }

        writer.WriteLine();
        writer.WriteLine("## Files");
        for (var index = 0; index < files.Count; index++)
        {
            var file = files[index];
            writer.WriteLine();
            writer.WriteLine($"### FILE {index + 1} — {FormatInlineCode(file.Item.RelativePath)}");
            if (request.IncludeFileMetadataBlocks)
            {
                writer.WriteLine();
                writer.WriteLine("```yaml");
                writer.WriteLine($"path: {EscapeYaml(file.Item.RelativePath)}");
                writer.WriteLine($"mode: {file.Mode}");
                writer.WriteLine($"bytes: {file.SizeBytes ?? 0}");
                if (file.Mode == CollectionMode.Listed)
                {
                    writer.WriteLine("content: omitted");
                    writer.WriteLine($"reason: {file.Reason}");
                }
                else
                {
                    writer.WriteLine($"encoding: {file.EncodingName}");
                    writer.WriteLine($"sha256: {file.Hash}");
                    if (file.ExtractorId is not null)
                    {
                        writer.WriteLine($"extractor: {file.ExtractorId}");
                    }
                }

                writer.WriteLine("```");
            }
            if ((file.Mode is CollectionMode.Full or CollectionMode.Signatures) && file.Content is not null)
            {
                writer.WriteLine();
                var fence = GetCodeFence(file.Content);
                writer.WriteLine($"{fence}{GetLanguage(file.Item.RelativePath)}");
                writer.Write(file.Content);
                if (!file.Content.EndsWith('\n'))
                {
                    writer.WriteLine();
                }

                writer.WriteLine(fence);
            }
        }
    }

    private void WriteManifest(
        string temporaryManifestPath,
        string manifestPath,
        ReportGenerationRequest request,
        string reportPath,
        string reportHash,
        IReadOnlyList<RenderedFile> renderedFiles)
    {
        // Matched by item, not by path: two paths may differ only in case (case-sensitive
        // folders exist on Windows too, for example under WSL).
        var renderedByItem = renderedFiles.ToDictionary<RenderedFile, CollectionPlanItem>(file => file.Item, ReferenceEqualityComparer.Instance);
        var manifest = new ReportManifest
        {
            CreatedAt = _clock.Now,
            Root = request.RedactRootPath ? "<redacted>" : request.RootPath,
            PresetName = request.PresetName,
            PrefixPresetName = request.PrefixPresetName,
            ReportFileName = Path.GetFileName(reportPath),
            ReportSha256 = reportHash,
            FullCount = renderedFiles.Count(file => file.Mode == CollectionMode.Full),
            SignaturesCount = renderedFiles.Count(file => file.Mode == CollectionMode.Signatures),
            ListedCount = renderedFiles.Count(file => file.Mode == CollectionMode.Listed),
            ExcludedCount = request.Plan.ExcludedCount
        };

        foreach (var item in request.Plan.Items)
        {
            if (renderedByItem.TryGetValue(item, out var rendered))
            {
                manifest.Files.Add(new ReportManifestFile
                {
                    RelativePath = item.RelativePath,
                    Mode = rendered.Mode,
                    SizeBytes = rendered.SizeBytes,
                    Status = rendered.Reason ?? "read",
                    Encoding = rendered.EncodingName,
                    Sha256 = rendered.Hash,
                    Extractor = rendered.ExtractorId,
                    Reason = rendered.Reason
                });
                if (rendered.Reason is not null)
                {
                    manifest.Diagnostics.Add(new ReportDiagnostic(rendered.Reason, item.RelativePath, ReasonCodes.Describe(rendered.Reason)));
                }
            }
            else
            {
                var reason = item.Reason ?? ReasonCodes.CollectionModeExcluded;
                manifest.Files.Add(new ReportManifestFile
                {
                    RelativePath = item.RelativePath,
                    Mode = CollectionMode.Excluded,
                    SizeBytes = item.SizeBytes,
                    Status = reason,
                    Reason = reason
                });
                manifest.Diagnostics.Add(new ReportDiagnostic(reason, item.RelativePath, ReasonCodes.Describe(reason)));
            }
        }

        // System.Text.Json indents with Environment.NewLine; the manifest uses LF like the report.
        File.WriteAllText(temporaryManifestPath, NormalizeLineEndings(JsonSerializer.Serialize(manifest, ManifestSerializerOptions)) + "\n", new UTF8Encoding(false));
        File.Move(temporaryManifestPath, manifestPath, true);
    }

    private void CleanupTemporaryFiles()
    {
        try
        {
            if (!Directory.Exists(_appPaths.OutputsDirectory))
            {
                return;
            }

            foreach (var path in Directory.EnumerateFiles(_appPaths.OutputsDirectory, "*.tmp"))
            {
                DeleteIfExists(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static void DeleteIfExists(string path)
    {
        if (File.Exists(path))
        {
            File.Delete(path);
        }
    }

    private string CreateOutputPath(string presetName)
    {
        var safeName = FileNames.Sanitize(presetName, "Preset", replaceWhitespace: true);
        var timestamp = _clock.Now.ToString("yyyy.MM.dd_HH.mm.ss", CultureInfo.InvariantCulture);
        var baseName = $"{timestamp}_{safeName}";
        var path = Path.Combine(_appPaths.OutputsDirectory, baseName + ".md");
        var suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(_appPaths.OutputsDirectory, $"{baseName}_{suffix:D2}.md");
            suffix++;
        }

        return path;
    }

    private static string NormalizeLineEndings(string content)
    {
        return content.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
    }

    private static string GetCodeFence(string content)
    {
        return new string('`', Math.Max(3, GetLongestBacktickRun(content) + 1));
    }

    private static string GetLanguage(string relativePath)
    {
        return Path.GetExtension(relativePath).ToLowerInvariant() switch
        {
            ".cs" => "csharp",
            ".json" => "json",
            ".js" or ".mjs" or ".cjs" => "javascript",
            ".ts" or ".tsx" => "typescript",
            ".py" => "python",
            ".md" => "markdown",
            ".html" => "html",
            ".css" => "css",
            ".yaml" or ".yml" => "yaml",
            _ => string.Empty
        };
    }

    private static string EscapeYaml(string value)
    {
        return '"' + value.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + '"';
    }

    /// <summary>
    /// A CommonMark code span for <paramref name="value"/>. A backslash does not escape a
    /// backtick inside a code span, so the span is delimited by a run of backticks longer
    /// than any run in the value, with a space inside when the value starts or ends with a
    /// backtick or a space (one such space on each side is removed when rendered).
    /// </summary>
    private static string FormatInlineCode(string value)
    {
        var fence = new string('`', GetLongestBacktickRun(value) + 1);
        var padding = value.Length > 0 && (value[0] is '`' or ' ' || value[^1] is '`' or ' ') ? " " : string.Empty;
        return fence + padding + value + padding + fence;
    }

    /// <summary>A code span inside a GFM table cell, where a pipe has to be escaped even within code.</summary>
    private static string FormatTableCode(string value)
    {
        return FormatInlineCode(value).Replace("|", "\\|", StringComparison.Ordinal);
    }

    private static int GetLongestBacktickRun(string value)
    {
        var longestRun = 0;
        var currentRun = 0;
        foreach (var character in value)
        {
            currentRun = character == '`' ? currentRun + 1 : 0;
            longestRun = Math.Max(longestRun, currentRun);
        }

        return longestRun;
    }

    /// <param name="ActualSizeBytes">The size seen when the file was read; null when it was not read.</param>
    private sealed record RenderedFile(
        CollectionPlanItem Item,
        CollectionMode Mode,
        string? Content,
        string? EncodingName,
        string? Reason,
        long? ActualSizeBytes = null,
        string? Hash = null,
        string? ExtractorId = null)
    {
        /// <summary>
        /// The size shown in the index, the metadata block and the manifest alike: the actual
        /// size when the file was read or checked, otherwise the size from the inventory.
        /// </summary>
        public long? SizeBytes => ActualSizeBytes ?? Item.SizeBytes;
    }

    private sealed record FileContent(byte[]? Bytes, string? OmittedReason, long? SizeBytes)
    {
        public static FileContent Read(byte[] bytes) => new(bytes, null, bytes.LongLength);

        public static FileContent Omitted(string reason, long? sizeBytes) => new(null, reason, sizeBytes);
    }

}
