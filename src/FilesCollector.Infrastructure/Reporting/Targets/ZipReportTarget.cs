using System.IO.Compression;
using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting.Targets;

/// <summary>
/// A ZIP archive with the report and the optional manifest as entries. The archive is
/// written as a stream (entries are compressed on the fly, nothing is buffered in memory)
/// under a <c>.tmp</c> name and moved to its path on <see cref="Commit"/>; an existing
/// file at that path is replaced (the caller has asked the user).
/// </summary>
public sealed class ZipReportTarget : IReportTarget
{
    private const string TemporaryExtension = ".tmp";
    private readonly string _zipPath;
    private readonly DateTimeOffset? _entryTimestamp;
    private ZipArchive? _archive;
    private Stream? _reportStream;
    private string? _baseName;
    private bool _isCommitted;

    /// <param name="zipPath">The full path of the archive.</param>
    /// <param name="entryTimestamp">The time stamp of the entries; the current time when null.</param>
    public ZipReportTarget(string zipPath, DateTimeOffset? entryTimestamp = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(zipPath);
        _zipPath = Path.GetFullPath(zipPath);
        _entryTimestamp = entryTimestamp;
    }

    public bool SupportsManifest => true;

    public string ReportFileName => _baseName is null ? throw new InvalidOperationException("The report has not been opened.") : _baseName + ".md";

    public Stream OpenReport(string baseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        if (_archive is not null)
        {
            throw new InvalidOperationException("The report has already been opened.");
        }

        var directory = Path.GetDirectoryName(_zipPath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        var stream = new FileStream(_zipPath + TemporaryExtension, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16);
        _archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: new UTF8Encoding(false));
        _baseName = baseName;
        _reportStream = CreateEntry(ReportFileName).Open();
        return _reportStream;
    }

    public void AddManifest(ReadOnlySpan<byte> utf8Json)
    {
        if (_archive is null || _baseName is null)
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
        if (_archive is null)
        {
            throw new InvalidOperationException("The report has not been opened.");
        }

        _reportStream?.Dispose();
        // Writes the central directory and closes the file.
        _archive.Dispose();
        File.Move(_zipPath + TemporaryExtension, _zipPath, true);
        _isCommitted = true;
        return new ReportTargetResult(_zipPath, null);
    }

    public void Dispose()
    {
        if (_archive is null)
        {
            return;
        }

        if (_isCommitted)
        {
            return;
        }

        try
        {
            _reportStream?.Dispose();
            _archive.Dispose();
        }
        catch (IOException)
        {
        }
        catch (InvalidDataException)
        {
        }

        try
        {
            File.Delete(_zipPath + TemporaryExtension);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private ZipArchiveEntry CreateEntry(string name)
    {
        var entry = _archive!.CreateEntry(name, CompressionLevel.Optimal);
        if (_entryTimestamp is { } timestamp)
        {
            entry.LastWriteTime = timestamp;
        }

        return entry;
    }
}
