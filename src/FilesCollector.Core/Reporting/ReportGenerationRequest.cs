using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;

namespace FilesCollector.Core.Reporting;

/// <param name="MaxFileSizeBytes">
/// The size limit of the preset. The writer checks the actual size again before reading:
/// a file may have grown since the inventory was built.
/// </param>
/// <param name="FollowReparsePoints">
/// When false, a file that has become a link since the inventory was built is listed, not read.
/// </param>
/// <param name="LegacyTextCodePage">Code page for text that is not UTF-8 or UTF-16 (see <see cref="LegacyTextEncodings"/>).</param>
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
    int LegacyTextCodePage = LegacyTextEncodings.SystemDefault);
