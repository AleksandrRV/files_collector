using System.IO.Compression;
using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.Reporting.Targets;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// The ZIP export: the original files of the plan (<c>Full</c> and <c>Signatures</c>) under
/// a folder named after the scan root, optionally with the report, in
/// <c>outputs/yyyy.MM.dd_HH.mm.ss_Preset.zip</c>.
/// </summary>
/// <remarks>
/// <list type="bullet">
/// <item>Files are copied as streams through a fixed buffer and compressed on the fly: the
/// memory does not depend on their size.</item>
/// <item>Entry names are UTF-8 (the ZIP language-encoding flag is set for names outside
/// ASCII, which Explorer, 7-Zip and unzip read), with '/' as the separator.</item>
/// <item>The modification time of each file is kept (ZIP stores local time with a
/// two-second resolution, within 1980–2107).</item>
/// <item>The archive is written under a <c>.tmp</c> name and renamed when it is complete;
/// a canceled or failed export leaves nothing behind.</item>
/// <item>A file that cannot be opened (denied, locked, deleted), has become a link, or has
/// grown beyond the size limit since the inventory was built is skipped and named in the
/// result. A file that fails while it is being copied fails the export: an entry cannot be
/// taken out of an archive being written, and a truncated file must not pass for a
/// complete one.</item>
/// <item>Each file is copied as it was when it was opened: a file that keeps growing (a
/// log) is copied up to the length it had then.</item>
/// </list>
/// </remarks>
public sealed class ZipArchiveExporter : IArchiveExporter
{
    private const string TemporaryExtension = ".tmp";
    private const int CopyBufferSize = 1 << 17;

    private static readonly DateTime MinimumZipTime = new(1980, 1, 1, 0, 0, 0);
    private static readonly DateTime MaximumZipTime = new(2107, 12, 31, 23, 59, 58);

    /// <summary>Formats that are compressed already: stored as they are, which saves time and loses nothing.</summary>
    private static readonly HashSet<string> CompressedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".zip", ".7z", ".rar", ".gz", ".tgz", ".bz2", ".xz", ".zst", ".lz4", ".cab",
        ".jar", ".war", ".apk", ".nupkg", ".vsix", ".whl",
        ".docx", ".xlsx", ".pptx", ".odt", ".ods", ".odp", ".epub",
        ".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif", ".heic",
        ".mp3", ".m4a", ".aac", ".ogg", ".opus", ".flac",
        ".mp4", ".m4v", ".mkv", ".mov", ".avi", ".webm",
        ".woff", ".woff2"
    };

    private readonly IAppPaths _appPaths;
    private readonly IClock _clock;
    private readonly IReportWriter _reportWriter;

    public ZipArchiveExporter(IAppPaths appPaths, IClock clock, IReportWriter reportWriter)
    {
        _appPaths = appPaths;
        _clock = clock;
        _reportWriter = reportWriter;
    }

    public ArchiveExportResult Export(ReportGenerationRequest request, bool includeReport, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var createdAt = _clock.Now;
        Directory.CreateDirectory(_appPaths.OutputsDirectory);
        var archivePath = CreateArchivePath(MarkdownReportWriter.CreateBaseName(createdAt, request.PresetName));
        var temporaryPath = archivePath + TemporaryExtension;
        var rootFolderName = GetRootFolderName(request.RootPath);
        var items = request.Plan.Items.Where(item => item.Mode is CollectionMode.Full or CollectionMode.Signatures).ToArray();
        var skipped = new List<ArchiveSkippedFile>();
        var fileCount = 0;
        long totalBytes = 0;
        string? reportFileName = null;
        var isComplete = false;

        try
        {
            using (var stream = new FileStream(temporaryPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None, 1 << 16))
            using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: false, entryNameEncoding: new UTF8Encoding(false)))
            {
                if (includeReport)
                {
                    // At the top of the archive, next to the folder of the originals.
                    using var target = new ZipEntryReportTarget(archive, createdAt);
                    reportFileName = _reportWriter.Write(request, target, progress, cancellationToken).ReportFileName;
                }

                var buffer = new byte[CopyBufferSize];
                var throttle = new ReportProgressThrottle(progress, items.Length, MarkdownReportWriter.ProgressInterval, ExportStage.Archive);
                for (var index = 0; index < items.Length; index++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var item = items[index];
                    var skip = AddFile(archive, rootFolderName, item, request, buffer, cancellationToken, out var copiedBytes);
                    if (skip is null)
                    {
                        fileCount++;
                        totalBytes += copiedBytes;
                    }
                    else
                    {
                        skipped.Add(skip);
                    }

                    throttle.Report(index + 1, item.RelativePath);
                }
            }

            File.Move(temporaryPath, archivePath, true);
            isComplete = true;
        }
        finally
        {
            if (!isComplete)
            {
                TryDelete(temporaryPath);
            }
        }

        return new ArchiveExportResult(archivePath, rootFolderName, fileCount, totalBytes, skipped, reportFileName);
    }

    /// <summary>
    /// The top folder of the archive: the name of the scan root (the drive letter for the
    /// root of a drive), made safe for a file name.
    /// </summary>
    public static string GetRootFolderName(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        var trimmed = Path.TrimEndingDirectorySeparator(Path.GetFullPath(rootPath));
        var name = Path.GetFileName(trimmed);
        if (string.IsNullOrEmpty(name))
        {
            name = (Path.GetPathRoot(trimmed) ?? string.Empty).Trim('\\', '/', ':');
        }

        return FileNames.Sanitize(name, "root");
    }

    /// <summary>A time ZIP can store: local time between 1980 and 2107 (outside, the nearest limit).</summary>
    public static DateTimeOffset ToZipTime(DateTime localTime)
    {
        var clamped = localTime < MinimumZipTime ? MinimumZipTime : localTime > MaximumZipTime ? MaximumZipTime : localTime;
        return new DateTimeOffset(DateTime.SpecifyKind(clamped, DateTimeKind.Unspecified), TimeZoneInfo.Local.GetUtcOffset(clamped));
    }

    /// <returns>Null when the file was archived; otherwise why it was skipped.</returns>
    private static ArchiveSkippedFile? AddFile(
        ZipArchive archive,
        string rootFolderName,
        CollectionPlanItem item,
        ReportGenerationRequest request,
        byte[] buffer,
        CancellationToken cancellationToken,
        out long copiedBytes)
    {
        copiedBytes = 0;
        if (!IsSafeRelativePath(item.RelativePath))
        {
            return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.InvalidPath);
        }

        FileStream source;
        long length;
        DateTime lastWriteTime;
        try
        {
            // The inventory may be minutes old: check again what matters, as the report does.
            if (!request.FollowReparsePoints && File.GetAttributes(item.FullPath).HasFlag(FileAttributes.ReparsePoint))
            {
                return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.FileLink);
            }

            source = new FileStream(item.FullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, bufferSize: 0, FileOptions.SequentialScan);
        }
        catch (UnauthorizedAccessException exception)
        {
            return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.AccessDenied, exception.Message);
        }
        catch (IOException exception)
        {
            // Deleted, locked by another program, or turned into a folder.
            return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.ReadFailed, exception.Message);
        }

        using (source)
        {
            try
            {
                length = source.Length;
                lastWriteTime = File.GetLastWriteTime(item.FullPath);
            }
            catch (IOException exception)
            {
                return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.ReadFailed, exception.Message);
            }
            catch (UnauthorizedAccessException exception)
            {
                return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.AccessDenied, exception.Message);
            }

            if (length > request.MaxFileSizeBytes)
            {
                return new ArchiveSkippedFile(item.RelativePath, ReasonCodes.SizeLimit);
            }

            var entry = archive.CreateEntry(rootFolderName + "/" + item.RelativePath, GetCompressionLevel(item.RelativePath));
            entry.LastWriteTime = ToZipTime(lastWriteTime);
            using var destination = entry.Open();
            while (copiedBytes < length)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int read;
                try
                {
                    read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, length - copiedBytes));
                }
                catch (IOException exception)
                {
                    throw new IOException($"Reading {item.RelativePath} failed while it was being archived: {exception.Message}", exception);
                }

                if (read == 0)
                {
                    // The file became shorter since it was opened.
                    break;
                }

                destination.Write(buffer, 0, read);
                copiedBytes += read;
            }
        }

        return null;
    }

    /// <summary>
    /// A relative path that stays inside the root folder when the archive is extracted
    /// (no rooted path, no empty, "." or ".." segment).
    /// </summary>
    private static bool IsSafeRelativePath(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || Path.IsPathRooted(relativePath) || relativePath.Contains('\\', StringComparison.Ordinal))
        {
            return false;
        }

        foreach (var segment in relativePath.Split('/'))
        {
            if (segment.Length == 0 || segment == "." || segment == "..")
            {
                return false;
            }
        }

        return true;
    }

    private static CompressionLevel GetCompressionLevel(string relativePath)
    {
        return CompressedExtensions.Contains(Path.GetExtension(relativePath)) ? CompressionLevel.NoCompression : CompressionLevel.Optimal;
    }

    private string CreateArchivePath(string baseName)
    {
        var path = Path.Combine(_appPaths.OutputsDirectory, baseName + ".zip");
        var suffix = 1;
        while (File.Exists(path))
        {
            path = Path.Combine(_appPaths.OutputsDirectory, $"{baseName}_{suffix:D2}.zip");
            suffix++;
        }

        return path;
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
