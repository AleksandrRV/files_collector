using System.Globalization;
using System.Security.Cryptography;
using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Signatures;
using FilesCollector.Infrastructure.Reporting.Targets;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// Creates the Markdown report in two passes, so that memory does not depend on the size
/// of the report.
/// </summary>
/// <remarks>
/// <para>
/// <b>Pass 1 — classification.</b> Each file of the plan is read once and classified
/// (<see cref="ReportFileClassifier"/>); its section is rendered at once into a temporary
/// body file and the content is dropped. Only the metadata of the files stays in memory.
/// </para>
/// <para>
/// <b>Pass 2 — assembly.</b> The header and the file index, which come first in the
/// report but need the outcome of every file, are rendered from the metadata into the
/// target, and the body is copied after them.
/// </para>
/// <para>
/// Each file is read once on purpose: reading it again in the second pass would let a
/// file that changes in between disagree with its line in the index. The peak memory is
/// therefore the largest single file (bounded by the size limit of the preset), not the
/// report. The SHA-256 of the report is calculated while it is written, and only when the
/// manifest is created; the SHA-256 of a file only for the manifest or the metadata blocks.
/// </para>
/// </remarks>
public sealed class MarkdownReportWriter : IReportWriter
{
    /// <summary>How often progress is reported at most; the last file is always reported.</summary>
    public static readonly TimeSpan ProgressInterval = TimeSpan.FromMilliseconds(100);

    private const string BodyFilePrefix = "report-body-";
    private const int StreamBufferSize = 1 << 16;
    private static readonly UTF8Encoding Utf8WithoutBom = new(false);

    private readonly IAppPaths _appPaths;
    private readonly IClock _clock;
    private readonly ReportFileClassifier _classifier;

    public MarkdownReportWriter(IAppPaths appPaths, IClock clock, IEnumerable<ISignatureExtractor> signatureExtractors)
    {
        ArgumentNullException.ThrowIfNull(appPaths);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(signatureExtractors);
        _appPaths = appPaths;
        _clock = clock;
        _classifier = new ReportFileClassifier(signatureExtractors.ToArray());
        CleanupTemporaryFiles();
    }

    public ReportGenerationResult Write(ReportGenerationRequest request, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken)
    {
        using var target = new FileReportTarget(_appPaths.OutputsDirectory);
        return Write(request, target, progress, cancellationToken);
    }

    public ReportGenerationResult Write(ReportGenerationRequest request, IReportTarget target, IProgress<ReportGenerationProgress>? progress, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(target);

        // One timestamp for the file name, the metadata block and the manifest.
        var createdAt = _clock.Now;
        var createManifest = request.CreateManifest && target.SupportsManifest;
        var computeFileHashes = createManifest || request.IncludeFileMetadataBlocks;
        var legacyEncoding = LegacyTextEncodingResolver.GetEncoding(request.LegacyTextCodePage);
        var includedItems = request.Plan.Items.Where(item => item.Mode != CollectionMode.Excluded).ToArray();
        var files = new List<ClassifiedFile>(includedItems.Length);

        using var body = CreateBodyFile();
        // A lower bound of the body size: UTF-8 takes at least one byte per character, and
        // the writer may still buffer what the body file does not show yet.
        long contentCharacters = 0;
        using (var bodyWriter = CreateWriter(body))
        {
            var throttle = new ReportProgressThrottle(progress, includedItems.Length, ProgressInterval);
            for (var index = 0; index < includedItems.Length; index++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var item = includedItems[index];
                var classified = _classifier.Classify(item, request, legacyEncoding, computeFileHashes);
                MarkdownReportRenderer.WriteFileSection(bodyWriter, request, index + 1, classified.File, classified.Content);
                files.Add(classified.File);
                contentCharacters += classified.Content?.Length ?? 0;
                if (Math.Max(body.Length, contentCharacters) > target.MaxReportBytes)
                {
                    throw new ReportTooLargeException(target.MaxReportBytes);
                }

                throttle.Report(index + 1, item.RelativePath);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        var counts = ReportCounts.Of(files);
        using var reportHash = createManifest ? IncrementalHash.CreateHash(HashAlgorithmName.SHA256) : null;
        using (var reportStream = target.OpenReport(CreateBaseName(createdAt, request.PresetName)))
        using (var output = reportHash is null ? reportStream : new HashingWriteStream(reportStream, reportHash))
        {
            using (var headerWriter = CreateWriter(output))
            {
                MarkdownReportRenderer.WriteHeader(headerWriter, request, createdAt, files, counts);
            }

            body.Position = 0;
            CopyTo(body, output, cancellationToken);
        }

        if (reportHash is not null)
        {
            var reportSha256 = Convert.ToHexString(reportHash.GetHashAndReset()).ToLowerInvariant();
            target.AddManifest(ReportManifestBuilder.Build(request, createdAt, target.ReportFileName, reportSha256, files, counts));
        }

        var committed = target.Commit();
        return new ReportGenerationResult(
            target.ReportFileName,
            committed.ReportPath,
            committed.ManifestPath,
            counts.Full,
            counts.Signatures,
            counts.Listed,
            request.Plan.ExcludedCount,
            files.Select(file => new ReportFileResult(file.Item.RelativePath, file.Mode, file.SizeBytes, file.Reason)).ToArray());
    }

    /// <summary>The report name without extension: <c>yyyy.MM.dd_HH.mm.ss_Preset_name</c>.</summary>
    public static string CreateBaseName(DateTimeOffset createdAt, string presetName)
    {
        var safeName = FileNames.Sanitize(presetName, "Preset", replaceWhitespace: true);
        return $"{createdAt.ToString("yyyy.MM.dd_HH.mm.ss", CultureInfo.InvariantCulture)}_{safeName}";
    }

    private static StreamWriter CreateWriter(Stream stream)
    {
        return new StreamWriter(stream, Utf8WithoutBom, StreamBufferSize, leaveOpen: true) { NewLine = "\n" };
    }

    /// <summary>
    /// The temporary body of the report. It is deleted when it is closed; on Windows also
    /// when the process ends abnormally, elsewhere at the next start
    /// (<see cref="CleanupTemporaryFiles"/>).
    /// </summary>
    private FileStream CreateBodyFile()
    {
        Directory.CreateDirectory(_appPaths.CacheDirectory);
        var path = Path.Combine(_appPaths.CacheDirectory, BodyFilePrefix + Guid.NewGuid().ToString("N") + ".tmp");
        return new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, StreamBufferSize, FileOptions.DeleteOnClose | FileOptions.SequentialScan);
    }

    private static void CopyTo(Stream source, Stream destination, CancellationToken cancellationToken)
    {
        var buffer = new byte[StreamBufferSize * 4];
        int read;
        while ((read = source.Read(buffer, 0, buffer.Length)) > 0)
        {
            cancellationToken.ThrowIfCancellationRequested();
            destination.Write(buffer, 0, read);
        }
    }

    /// <summary>Removes what an interrupted run may have left: temporary reports and bodies.</summary>
    private void CleanupTemporaryFiles()
    {
        DeleteFiles(_appPaths.OutputsDirectory, "*.tmp");
        DeleteFiles(_appPaths.CacheDirectory, BodyFilePrefix + "*.tmp");
    }

    private static void DeleteFiles(string directory, string pattern)
    {
        try
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            foreach (var path in Directory.EnumerateFiles(directory, pattern))
            {
                try
                {
                    File.Delete(path);
                }
                catch (IOException)
                {
                    // In use (for example by a report being written by another process).
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
