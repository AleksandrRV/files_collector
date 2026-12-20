using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Signatures;

namespace FilesCollector.Core.Reporting;

/// <param name="MaxFileSizeBytes">
/// The size limit of the preset. The writer checks the actual size again before reading:
/// a file may have grown since the inventory was built.
/// </param>
/// <param name="FollowReparsePoints">
/// When false, a file that has become a link since the inventory was built is listed, not read.
/// </param>
/// <param name="LegacyTextCodePage">Code page for text that is not UTF-8 or UTF-16 (see <see cref="LegacyTextEncodings"/>).</param>
/// <param name="CreateManifest">
/// Whether <c>manifest.json</c> is written next to the report (a global setting, off by
/// default). The SHA-256 of the report is calculated only for the manifest; the SHA-256 of
/// each file only for the manifest or the per-file metadata blocks.
/// </param>
public sealed record ReportGenerationRequest(
    string RootPath,
    string PresetName,
    string PrefixPresetName,
    string PrefixContent,
    bool RedactRootPath,
    bool IncludeFileMetadataBlocks,
    CollectionPlan Plan,
    long MaxFileSizeBytes = long.MaxValue,
    bool FollowReparsePoints = false,
    int LegacyTextCodePage = LegacyTextEncodings.SystemDefault,
    bool CreateManifest = false)
{
    /// <summary>How signatures are extracted (the preset's "include private members").</summary>
    public SignatureOptions Signatures { get; init; } = SignatureOptions.Default;
}
