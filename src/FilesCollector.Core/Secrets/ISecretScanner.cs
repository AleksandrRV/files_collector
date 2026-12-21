using FilesCollector.Core.Localization;
using FilesCollector.Core.Planning;

namespace FilesCollector.Core.Secrets;

/// <summary>A file of an export that probably holds a secret, with every rule it matched.</summary>
/// <param name="FullPath">The file.</param>
/// <param name="RelativePath">The file relative to the scan root, "/" separated.</param>
/// <param name="Matches">What was found: rules on the name first, then on the content.</param>
/// <param name="Version">The size and last write time the file was checked at; a later change makes it another finding.</param>
public sealed record SecretFinding(string FullPath, string RelativePath, IReadOnlyList<SecretMatch> Matches, FileVersion Version)
{
    /// <summary>
    /// One part per match, for the user, in the interface language: "line 12: A private key
    /// block ..." (the rule is described when the summary is read, not when it was found).
    /// </summary>
    public string Summary => string.Join("; ", Matches.Select(match =>
    {
        var description = SecretDetector.DescribeRule(match.RuleId) ?? match.Description;
        return match.LineNumber is { } line ? CoreText.SecretMatchAtLine(line, description) : description;
    }));
}

/// <summary>The size and last write time of a file (UTC).</summary>
public readonly record struct FileVersion(long Length, DateTime LastWriteTimeUtc);

/// <summary>Progress of a secret check.</summary>
public readonly record struct SecretScanProgress(int CheckedFiles, int TotalFiles);

/// <summary>
/// Checks the files an export would read for secrets (see <see cref="SecretDetector"/>), before
/// the report, the clipboard copy, the archive or the PDF is made.
/// </summary>
public interface ISecretScanner
{
    /// <summary>
    /// Checks the files whose content the export would include (<c>Full</c> and
    /// <c>Signatures</c>); listed and excluded files leave only their names. Runs in the
    /// background; a file that cannot be read is skipped (the export reports it).
    /// </summary>
    Task<IReadOnlyList<SecretFinding>> ScanAsync(
        IReadOnlyList<CollectionPlanItem> items,
        IProgress<SecretScanProgress>? progress,
        CancellationToken cancellationToken);
}
