using FilesCollector.Core.Reporting;

namespace FilesCollector.Infrastructure.Reporting.Targets;

/// <summary>
/// A Markdown file in a folder (the outputs folder), with the optional
/// <c>&lt;name&gt;.manifest.json</c> next to it.
/// </summary>
/// <remarks>
/// Both files are written under a <c>.tmp</c> name and renamed on <see cref="Commit"/>, so
/// the history never shows a half-written report. A name that is taken gets a suffix:
/// <c>name_01.md</c>, <c>name_02.md</c>…
/// </remarks>
public sealed class FileReportTarget : IReportTarget
{
    private const string TemporaryExtension = ".tmp";
    private readonly string _directory;
    private string? _reportPath;
    private string? _manifestPath;
    private Stream? _reportStream;
    private bool _hasManifest;
    private bool _isCommitted;

    public FileReportTarget(string directory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directory);
        _directory = directory;
    }

    public bool SupportsManifest => true;

    public string ReportFileName => Path.GetFileName(_reportPath) ?? throw new InvalidOperationException("The report has not been opened.");

    public Stream OpenReport(string baseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(baseName);
        if (_reportPath is not null)
        {
            throw new InvalidOperationException("The report has already been opened.");
        }

        Directory.CreateDirectory(_directory);
        var reportPath = Path.Combine(_directory, baseName + ".md");
        var suffix = 1;
        while (File.Exists(reportPath) || File.Exists(GetManifestPath(reportPath)))
        {
            reportPath = Path.Combine(_directory, $"{baseName}_{suffix:D2}.md");
            suffix++;
        }

        _reportPath = reportPath;
        _manifestPath = GetManifestPath(reportPath);
        _reportStream = new FileStream(reportPath + TemporaryExtension, FileMode.Create, FileAccess.Write, FileShare.None, 1 << 16);
        return _reportStream;
    }

    public void AddManifest(ReadOnlySpan<byte> utf8Json)
    {
        if (_manifestPath is null)
        {
            throw new InvalidOperationException("The report has not been opened.");
        }

        using (var stream = new FileStream(_manifestPath + TemporaryExtension, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            stream.Write(utf8Json);
        }

        _hasManifest = true;
    }

    public ReportTargetResult Commit()
    {
        if (_reportPath is null || _manifestPath is null)
        {
            throw new InvalidOperationException("The report has not been opened.");
        }

        _reportStream?.Dispose();
        File.Move(_reportPath + TemporaryExtension, _reportPath, true);
        if (_hasManifest)
        {
            try
            {
                File.Move(_manifestPath + TemporaryExtension, _manifestPath, true);
            }
            catch
            {
                // A report without the manifest that was asked for is not a result.
                TryDelete(_reportPath);
                throw;
            }
        }

        _isCommitted = true;
        return new ReportTargetResult(_reportPath, _hasManifest ? _manifestPath : null);
    }

    public void Dispose()
    {
        _reportStream?.Dispose();
        if (_isCommitted || _reportPath is null || _manifestPath is null)
        {
            return;
        }

        TryDelete(_reportPath + TemporaryExtension);
        TryDelete(_manifestPath + TemporaryExtension);
    }

    private static string GetManifestPath(string reportPath)
    {
        return Path.ChangeExtension(reportPath, ".manifest.json");
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
