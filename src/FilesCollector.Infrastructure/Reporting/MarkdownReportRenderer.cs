using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// The second part of report generation: writes the Markdown of the report as a stream.
/// The header (prefix, metadata, file index) needs only the metadata of the files; each
/// file section is written as soon as its file has been classified.
/// </summary>
/// <remarks>Every line ends with LF; the writers given to it use UTF-8 without BOM.</remarks>
internal static class MarkdownReportRenderer
{
    public static void WriteHeader(TextWriter writer, ReportGenerationRequest request, DateTimeOffset createdAt, IReadOnlyList<ClassifiedFile> files, ReportCounts counts)
    {
        writer.WriteLine(ReportFormat.Marker);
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
        writer.WriteLine($"created_at: {createdAt:O}");
        writer.WriteLine($"root: {EscapeYaml(request.RedactRootPath ? "<redacted>" : request.RootPath)}");
        writer.WriteLine($"preset: {EscapeYaml(request.PresetName)}");
        writer.WriteLine($"prefix_preset: {EscapeYaml(request.PrefixPresetName)}");
        writer.WriteLine("included:");
        writer.WriteLine($"  full: {counts.Full}");
        writer.WriteLine($"  signatures: {counts.Signatures}");
        writer.WriteLine($"  listed: {counts.Listed}");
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
    }

    /// <param name="number">The number of the file in the index, starting at 1.</param>
    public static void WriteFileSection(TextWriter writer, ReportGenerationRequest request, int number, ClassifiedFile file, string? content)
    {
        writer.WriteLine();
        writer.WriteLine($"### FILE {number} — {FormatInlineCode(file.Item.RelativePath)}");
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

        if ((file.Mode is CollectionMode.Full or CollectionMode.Signatures) && content is not null)
        {
            writer.WriteLine();
            var fence = GetCodeFence(content);
            writer.WriteLine($"{fence}{file.ContentLanguage ?? GetLanguage(file.Item.RelativePath)}");
            writer.Write(content);
            if (!content.EndsWith('\n'))
            {
                writer.WriteLine();
            }

            writer.WriteLine(fence);
        }
    }

    public static string NormalizeLineEndings(string content)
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
            ".jsonc" => "jsonc",
            ".json5" => "json5",
            ".js" or ".mjs" or ".cjs" or ".jsx" => "javascript",
            ".ts" or ".tsx" or ".mts" or ".cts" => "typescript",
            ".py" or ".pyi" or ".pyw" => "python",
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
}

/// <summary>The number of included files by final mode.</summary>
internal readonly record struct ReportCounts(int Full, int Signatures, int Listed)
{
    public static ReportCounts Of(IReadOnlyList<ClassifiedFile> files)
    {
        int full = 0, signatures = 0, listed = 0;
        foreach (var file in files)
        {
            switch (file.Mode)
            {
                case CollectionMode.Full:
                    full++;
                    break;
                case CollectionMode.Signatures:
                    signatures++;
                    break;
                default:
                    listed++;
                    break;
            }
        }

        return new ReportCounts(full, signatures, listed);
    }
}
