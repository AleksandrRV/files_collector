namespace FilesCollector.Core.Reporting;

/// <summary>
/// Where a report goes: a Markdown file in the outputs folder, an entry of a ZIP archive,
/// text for the clipboard. The report writer renders the same bytes into every target.
/// </summary>
/// <remarks>
/// <para>
/// The writer uses a target once, in this order: <see cref="OpenReport"/>, writing the
/// report into the returned stream and disposing it, <see cref="AddManifest"/> (only when
/// <see cref="SupportsManifest"/> is true and the manifest was asked for), and
/// <see cref="Commit"/>.
/// </para>
/// <para>
/// Nothing becomes visible to the user before <see cref="Commit"/>. Disposing a target
/// that has not been committed removes everything it has written, so a canceled or failed
/// report leaves no partial file behind.
/// </para>
/// </remarks>
public interface IReportTarget : IDisposable
{
    /// <summary>Whether the target can store <c>manifest.json</c> alongside the report.</summary>
    bool SupportsManifest { get; }

    /// <summary>
    /// The largest report the target accepts, in UTF-8 bytes (<see cref="long.MaxValue"/>:
    /// no limit). The writer gives up early, with <see cref="ReportTooLargeException"/>, once
    /// the report is certain to pass it.
    /// </summary>
    long MaxReportBytes => long.MaxValue;

    /// <summary>
    /// The file name of the report (with the <c>.md</c> extension) chosen by the target
    /// from the base name given to <see cref="OpenReport"/>, for example with a suffix that
    /// makes it unique. Available after <see cref="OpenReport"/>.
    /// </summary>
    string ReportFileName { get; }

    /// <summary>
    /// Starts the report and returns the write-only stream for its UTF-8 bytes. The caller
    /// disposes the stream when the report is complete.
    /// </summary>
    /// <param name="baseName">The report name without extension, safe for a file name.</param>
    Stream OpenReport(string baseName);

    /// <summary>Stores the manifest (UTF-8 JSON) that describes the report.</summary>
    /// <exception cref="NotSupportedException">The target does not support a manifest.</exception>
    void AddManifest(ReadOnlySpan<byte> utf8Json);

    /// <summary>Makes the report (and the manifest, if any) visible and says where they are.</summary>
    ReportTargetResult Commit();
}

/// <summary>A target whose report ends up as text in memory, for example for the clipboard.</summary>
public interface ITextReportTarget : IReportTarget
{
    /// <summary>The report text. Available after <see cref="IReportTarget.Commit"/>.</summary>
    string Text { get; }
}

/// <param name="ReportPath">
/// The file that holds the report: the Markdown file or the archive; null when the report
/// is not a file (text for the clipboard).
/// </param>
/// <param name="ManifestPath">
/// The manifest file; null when no manifest was written or it is inside the archive.
/// </param>
public sealed record ReportTargetResult(string? ReportPath, string? ManifestPath);

/// <summary>Creates the export targets; the presentation layer cannot create them itself.</summary>
public interface IReportTargetFactory
{
    /// <summary>A Markdown file (and an optional manifest next to it) in the outputs folder.</summary>
    IReportTarget CreateOutputsFileTarget();

    /// <summary>A ZIP archive at <paramref name="zipPath"/> with the report (and the optional manifest) inside.</summary>
    IReportTarget CreateZipTarget(string zipPath);

    /// <summary>The report as text in memory.</summary>
    /// <param name="maxBytes">
    /// The largest report accepted, in UTF-8 bytes; a larger one is abandoned with
    /// <see cref="ReportTooLargeException"/> as soon as it passes the limit.
    /// </param>
    ITextReportTarget CreateTextTarget(long maxBytes = long.MaxValue);
}
