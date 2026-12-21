using System.Collections.Concurrent;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Secrets;
using FilesCollector.Infrastructure.Reporting;

namespace FilesCollector.Infrastructure.Secrets;

/// <summary>
/// Checks the files of an export for secrets by name and by content (<see cref="SecretDetector"/>).
/// </summary>
/// <remarks>
/// Only the first <see cref="MaxBytesRead"/> bytes of a file are read: keys and tokens sit in
/// small configuration files, and a large file would hold up every export. Binary content is
/// not searched (the export lists such files, it does not copy them as text — except the ZIP,
/// whose binary files are matched by name). A file's result is kept until its size or last
/// write time changes, so the next export checks only what changed. Files are checked in
/// parallel; thread-safe.
/// </remarks>
public sealed class FileSecretScanner : ISecretScanner
{
    /// <summary>The most bytes read from one file.</summary>
    public const int MaxBytesRead = 1024 * 1024;

    private const int ProgressInterval = 64;

    private readonly ConcurrentDictionary<string, (FileVersion Version, IReadOnlyList<SecretMatch> Matches)> _results = new(StringComparer.Ordinal);

    public Task<IReadOnlyList<SecretFinding>> ScanAsync(
        IReadOnlyList<CollectionPlanItem> items,
        IProgress<SecretScanProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(items);
        return Task.Run<IReadOnlyList<SecretFinding>>(() => Scan(items, progress, cancellationToken), cancellationToken);
    }

    private List<SecretFinding> Scan(IReadOnlyList<CollectionPlanItem> items, IProgress<SecretScanProgress>? progress, CancellationToken cancellationToken)
    {
        var candidates = items.Where(item => item.Mode is CollectionMode.Full or CollectionMode.Signatures).ToArray();
        var findings = new SecretFinding?[candidates.Length];
        var checkedFiles = 0;
        progress?.Report(new SecretScanProgress(0, candidates.Length));
        Parallel.For(
            0,
            candidates.Length,
            new ParallelOptions { CancellationToken = cancellationToken, MaxDegreeOfParallelism = Math.Max(1, Environment.ProcessorCount) },
            index =>
            {
                findings[index] = Check(candidates[index]);
                var done = Interlocked.Increment(ref checkedFiles);
                if (done % ProgressInterval == 0)
                {
                    progress?.Report(new SecretScanProgress(done, candidates.Length));
                }
            });
        progress?.Report(new SecretScanProgress(candidates.Length, candidates.Length));
        return findings.OfType<SecretFinding>().ToList();
    }

    private SecretFinding? Check(CollectionPlanItem item)
    {
        FileVersion version;
        try
        {
            var info = new FileInfo(item.FullPath);
            if (!info.Exists)
            {
                return null;
            }

            version = new FileVersion(info.Length, info.LastWriteTimeUtc);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            return null;
        }

        if (!_results.TryGetValue(item.FullPath, out var known) || known.Version != version)
        {
            var name = Path.GetFileName(item.RelativePath);
            var text = ReadText(item.FullPath);
            IReadOnlyList<SecretMatch> matches = [.. SecretDetector.CheckName(item.RelativePath), .. text is null ? [] : SecretDetector.CheckContent(text, name)];
            known = (version, matches);
            _results[item.FullPath] = known;
        }

        return known.Matches.Count == 0 ? null : new SecretFinding(item.FullPath, item.RelativePath, known.Matches, version);
    }

    /// <summary>The start of the file as text; <see langword="null"/> when it is binary or cannot be read.</summary>
    private static string? ReadText(string fullPath)
    {
        try
        {
            using var stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 4096, FileOptions.SequentialScan);
            var buffer = new byte[MaxBytesRead];
            var length = 0;
            int read;
            while (length < buffer.Length && (read = stream.Read(buffer, length, buffer.Length - length)) > 0)
            {
                length += read;
            }

            var isComplete = stream.ReadByte() < 0;
            var bytes = buffer.AsSpan(0, length);
            if (TextContentDecoder.IsBinarySample(bytes[..Math.Min(bytes.Length, SampledFileContentProbe.SampleSize)], isComplete && bytes.Length <= SampledFileContentProbe.SampleSize))
            {
                return null;
            }

            // A cut in the middle of a character, or text in another encoding: the rules look
            // for ASCII, which Latin-1 keeps byte for byte.
            var decoded = TextContentDecoder.Decode(bytes);
            return decoded is { Kind: TextContentKind.Text, Content: { } content } ? content : Encoding.Latin1.GetString(bytes);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return null;
        }
    }
}
