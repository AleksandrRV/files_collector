using System.Text.Json;
using System.Text.Json.Serialization;
using FilesCollector.Core;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>Builds <c>manifest.json</c>: every item of the plan, excluded ones included, with the outcome.</summary>
internal static class ReportManifestBuilder
{
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    /// <returns>UTF-8 JSON without BOM, LF line endings, ending with a line break.</returns>
    public static byte[] Build(
        ReportGenerationRequest request,
        DateTimeOffset createdAt,
        string reportFileName,
        string reportSha256,
        IReadOnlyList<ClassifiedFile> files,
        ReportCounts counts)
    {
        // Matched by item, not by path: two paths may differ only in case (case-sensitive
        // folders exist on Windows too, for example under WSL).
        var classifiedByItem = files.ToDictionary<ClassifiedFile, CollectionPlanItem>(file => file.Item, ReferenceEqualityComparer.Instance);
        var manifest = new ReportManifest
        {
            CreatedAt = createdAt,
            Root = request.RedactRootPath ? "<redacted>" : request.RootPath,
            PresetName = request.PresetName,
            PrefixPresetName = request.PrefixPresetName,
            ReportFileName = reportFileName,
            ReportSha256 = reportSha256,
            FullCount = counts.Full,
            SignaturesCount = counts.Signatures,
            ListedCount = counts.Listed,
            ExcludedCount = request.Plan.ExcludedCount
        };

        foreach (var item in request.Plan.Items)
        {
            if (classifiedByItem.TryGetValue(item, out var file))
            {
                manifest.Files.Add(new ReportManifestFile
                {
                    RelativePath = item.RelativePath,
                    Mode = file.Mode,
                    SizeBytes = file.SizeBytes,
                    Status = file.Reason ?? "read",
                    Encoding = file.EncodingName,
                    Sha256 = file.Hash,
                    Extractor = file.ExtractorId,
                    Reason = file.Reason
                });
                if (file.Reason is not null)
                {
                    manifest.Diagnostics.Add(new ReportDiagnostic(file.Reason, item.RelativePath, ReasonCodes.Describe(file.Reason)));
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
        var json = MarkdownReportRenderer.NormalizeLineEndings(JsonSerializer.Serialize(manifest, SerializerOptions)) + "\n";
        return new UTF8Encoding(false).GetBytes(json);
    }
}
