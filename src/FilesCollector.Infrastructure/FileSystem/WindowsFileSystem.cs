using FilesCollector.Core.FileSystem;
using FilesCollector.Core;

namespace FilesCollector.Infrastructure.FileSystem;

public sealed class WindowsFileSystem : IFileSystem
{
    // Every entry, hidden and system ones included (the defaults of EnumerationOptions skip
    // them), one directory at a time; an error reading the directory surfaces as an exception.
    private static readonly EnumerationOptions ListingOptions = new()
    {
        AttributesToSkip = 0,
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        ReturnSpecialDirectories = false,
        MatchType = MatchType.Simple
    };

    /// <summary>
    /// The entries of a directory in one pass: <see cref="DirectoryInfo.EnumerateFileSystemInfos(string, EnumerationOptions)"/>
    /// returns each entry with its attributes and size from the directory listing itself,
    /// so no entry needs further calls to the file system.
    /// </summary>
    public DirectoryReadResult GetChildren(string directoryPath, IReadOnlyCollection<string>? excludedDirectories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        try
        {
            var directory = new DirectoryInfo(Path.GetFullPath(directoryPath));
            var entries = new List<FileSystemEntry>();
            foreach (var info in directory.EnumerateFileSystemInfos("*", ListingOptions))
            {
                if (IsExcluded(info.FullName, excludedDirectories))
                {
                    continue;
                }

                entries.Add(CreateEntry(info));
            }

            return new DirectoryReadResult(SortEntries(entries), null, null);
        }
        catch (UnauthorizedAccessException exception)
        {
            return new DirectoryReadResult([], ReasonCodes.AccessDenied, exception.Message);
        }
        catch (DirectoryNotFoundException exception)
        {
            return new DirectoryReadResult([], ReasonCodes.DirectoryNotFound, exception.Message);
        }
        catch (IOException exception)
        {
            return new DirectoryReadResult([], ReasonCodes.DirectoryReadFailed, exception.Message);
        }
    }

    public FileSystemEntry? GetEntry(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }

        try
        {
            // The attributes of the entry itself: a link is not followed.
            var attributes = File.GetAttributes(fullPath);
            FileSystemInfo info = attributes.HasFlag(FileAttributes.Directory) ? new DirectoryInfo(fullPath) : new FileInfo(fullPath);
            return CreateEntry(info);
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return CreateInaccessibleEntry(fullPath, exception);
        }
    }

    private static FileSystemEntry CreateEntry(FileSystemInfo info)
    {
        try
        {
            var attributes = info.Attributes;
            var isDirectory = attributes.HasFlag(FileAttributes.Directory);
            long? sizeBytes = isDirectory ? null : ((FileInfo)info).Length;
            return new FileSystemEntry(
                info.FullName,
                info.Name,
                isDirectory ? EntryKind.Directory : EntryKind.File,
                attributes.HasFlag(FileAttributes.ReparsePoint),
                attributes.HasFlag(FileAttributes.Hidden),
                attributes.HasFlag(FileAttributes.System),
                sizeBytes,
                true,
                null);
        }
        catch (Exception exception) when (exception is UnauthorizedAccessException or IOException)
        {
            return CreateInaccessibleEntry(info.FullName, exception);
        }
    }

    private static FileSystemEntry CreateInaccessibleEntry(string entryPath, Exception exception)
    {
        // The kind cannot be determined reliably for an inaccessible entry; probe the
        // file system without throwing and fall back to File so consumers never attempt
        // directory traversal on an entry that may be a plain file.
        var kind = Directory.Exists(entryPath) ? EntryKind.Directory : EntryKind.File;
        return new FileSystemEntry(
            entryPath,
            Path.GetFileName(entryPath),
            kind,
            false,
            false,
            false,
            null,
            false,
            exception.Message);
    }

    private static FileSystemEntry[] SortEntries(IEnumerable<FileSystemEntry> entries)
    {
        return entries
            .OrderBy(entry => entry.Kind == EntryKind.Directory ? 0 : 1)
            .ThenBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ThenBy(entry => entry.Name, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsExcluded(string entryPath, IReadOnlyCollection<string>? excludedDirectories)
    {
        if (excludedDirectories is null || excludedDirectories.Count == 0)
        {
            return false;
        }

        return excludedDirectories.Any(excludedDirectory =>
            !string.IsNullOrWhiteSpace(excludedDirectory) && FilePaths.AreSame(entryPath, excludedDirectory));
    }
}
