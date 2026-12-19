using System.IO.Compression;
using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting.Targets;

/// <summary>
/// The report (and the optional manifest) as entries of a ZIP archive that someone else
/// writes and finishes: the ZIP export puts the report next to the original files.
/// </summary>
/// <remarks>
/// Commit has nothing to publish; the archive appears when its owner finishes it. An entry
/// cannot be removed from an archive being written, so a failed report fails the whole
/// archive (its owner deletes the temporary file).
/// </remarks>
internal sealed class ZipEntryReportTarget : IReportTarget
{
    private readonly ZipArchive _archive;
    private readonly DateTimeOffset _timestamp;
    private Stream? _reportStream;
    private string? _baseName;

    public ZipEntryReportTarget(ZipArchive archive, DateTimeOffset timestamp)
    {
        _archive = archive;
        _timestamp = timestamp;
    }

    public bool SupportsManifest => true;

    public string ReportFileName => _baseName is null ? throw new InvalidOperationException("The report has not been opened.") : _baseName + ".md";

    public Stream OpenReport(string baseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        if (_baseName is not null)
        {
            throw new InvalidOperationException("The report has already been opened.");
        }

        _baseName = baseName;
        _reportStream = CreateEntry(ReportFileName).Open();
        return _reportStream;
    }

    public void AddManifest(ReadOnlySpan<byte> utf8Json)
    {
        if (_baseName is null)
        {
            throw new InvalidOperationException("The report has not been opened.");
        }

        // Only one entry can be open at a time.
        _reportStream?.Dispose();
        using var stream = CreateEntry(_baseName + ".manifest.json").Open();
        stream.Write(utf8Json);
    }

    public ReportTargetResult Commit()
    {
        _reportStream?.Dispose();
        return new ReportTargetResult(null, null);
    }

    public void Dispose()
    {
        _reportStream?.Dispose();
    }

    private ZipArchiveEntry CreateEntry(string name)
    {
        var entry = _archive.CreateEntry(name, CompressionLevel.Optimal);
        entry.LastWriteTime = ZipArchiveExporter.ToZipTime(_timestamp.LocalDateTime);
        return entry;
    }
}
