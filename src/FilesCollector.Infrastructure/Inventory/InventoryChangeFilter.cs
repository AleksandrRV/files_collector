using FilesCollector.Core.FileSystem;

namespace FilesCollector.Infrastructure.Inventory;

/// <summary>
/// Decides whether a file system change under the scan root can change the inventory.
/// </summary>
/// <remarks>
/// Ignored are the directories of the program itself (its own cache and log writes would
/// otherwise wake the watcher again and again), version-control metadata, which the
/// inventory never contains, and the <c>.vs</c> folder of Visual Studio, which changes
/// constantly while the IDE is open.
/// </remarks>
public sealed class InventoryChangeFilter
{
    private static readonly char[] Separators = [Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar];

    private static readonly HashSet<string> IgnoredNames = new(SystemExclusions.VcsMetadataNames, StringComparer.OrdinalIgnoreCase)
    {
        ".vs"
    };

    private readonly string[] _ignoredDirectories;

    /// <param name="rootPath">The scan root.</param>
    /// <param name="ignoredDirectories">
    /// Directories whose changes never count, wherever they are: the program directory and the
    /// program data directory. Empty values are skipped.
    /// </param>
    public InventoryChangeFilter(string rootPath, IEnumerable<string> ignoredDirectories)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);
        ArgumentNullException.ThrowIfNull(ignoredDirectories);

        RootPath = Normalize(rootPath);
        _ignoredDirectories = ignoredDirectories
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(Normalize)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Names of the directories ignored at any depth.</summary>
    public static IReadOnlyCollection<string> IgnoredDirectoryNames => IgnoredNames;

    /// <summary>The normalized scan root.</summary>
    public string RootPath { get; }

    public bool IsRelevant(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        string fullPath;
        try
        {
            fullPath = Normalize(path);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            // A path that cannot be parsed may still be a real change: refreshing is the safe answer.
            return true;
        }

        if (!IsSameOrInside(fullPath, RootPath))
        {
            return false;
        }

        foreach (var ignoredDirectory in _ignoredDirectories)
        {
            if (IsSameOrInside(fullPath, ignoredDirectory))
            {
                return false;
            }
        }

        var relativePath = fullPath[RootPath.Length..];
        return !relativePath
            .Split(Separators, StringSplitOptions.RemoveEmptyEntries)
            .Any(IgnoredNames.Contains);
    }

    private static string Normalize(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    private static bool IsSameOrInside(string path, string directory)
    {
        if (!path.StartsWith(directory, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // "C:\a" contains "C:\a" and "C:\a\b", but not "C:\ab". A root such as "C:\" already ends with a separator.
        return path.Length == directory.Length
            || Path.EndsInDirectorySeparator(directory)
            || path[directory.Length] == Path.DirectorySeparatorChar
            || path[directory.Length] == Path.AltDirectorySeparatorChar;
    }
}
