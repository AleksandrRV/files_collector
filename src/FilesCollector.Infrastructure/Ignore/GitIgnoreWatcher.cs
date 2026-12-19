using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;

namespace FilesCollector.Infrastructure.Ignore;

/// <summary>
/// Watches ignore files with <see cref="FileSystemWatcher"/>: every ".gitignore" inside the
/// root (one recursive watcher) and single files elsewhere (one watcher per folder, which
/// also notices a file that is created later). Editors that save through a temporary file
/// and a rename are noticed too.
/// </summary>
public sealed class GitIgnoreWatcher : IGitIgnoreWatcher
{
    public IDisposable Watch(string rootPath, bool watchNested, IReadOnlyCollection<string> files, Action changed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(files);
        ArgumentNullException.ThrowIfNull(changed);

        var watchers = new List<FileSystemWatcher>();
        if (watchNested)
        {
            Add(rootPath, GitIgnoreLoader.FileName, recursive: true);
        }

        foreach (var file in files.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var isCovered = watchNested &&
                FilePaths.IsSameOrInside(file, rootPath) &&
                string.Equals(Path.GetFileName(file), GitIgnoreLoader.FileName, StringComparison.OrdinalIgnoreCase);
            var directory = Path.GetDirectoryName(file);
            if (!isCovered && !string.IsNullOrEmpty(directory))
            {
                Add(directory, Path.GetFileName(file), recursive: false);
            }
        }

        return new Subscription(watchers);

        void Add(string directory, string filter, bool recursive)
        {
            if (!Directory.Exists(directory))
            {
                return;
            }

            FileSystemWatcher? watcher = null;
            try
            {
                watcher = new FileSystemWatcher(directory, filter)
                {
                    IncludeSubdirectories = recursive,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.LastWrite | NotifyFilters.Size | NotifyFilters.CreationTime
                };
                watcher.Changed += (_, _) => changed();
                watcher.Created += (_, _) => changed();
                watcher.Deleted += (_, _) => changed();
                watcher.Renamed += (_, _) => changed();
                // Lost events (a full buffer): load everything again.
                watcher.Error += (_, _) => changed();
                watcher.EnableRaisingEvents = true;
                watchers.Add(watcher);
            }
            catch (Exception exception) when (exception is IOException or ArgumentException or PlatformNotSupportedException or UnauthorizedAccessException)
            {
                // A folder that cannot be watched (some network drives): F5 still reloads.
                watcher?.Dispose();
            }
        }
    }

    private sealed class Subscription(List<FileSystemWatcher> watchers) : IDisposable
    {
        public void Dispose()
        {
            foreach (var watcher in watchers)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }

            watchers.Clear();
        }
    }
}
