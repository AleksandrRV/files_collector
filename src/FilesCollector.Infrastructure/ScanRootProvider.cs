using FilesCollector.Core;
using FilesCollector.Core.FileSystem;

namespace FilesCollector.Infrastructure;

public sealed class ScanRootProvider : IScanRootProvider
{
    private readonly IAppPaths _appPaths;

    public ScanRootProvider(IAppPaths appPaths)
    {
        _appPaths = appPaths;
    }

    public string GetDefaultRoot()
    {
        return Directory.GetParent(_appPaths.ApplicationDirectory)?.FullName
            ?? _appPaths.ApplicationDirectory;
    }

    public bool IsProgramDirectory(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        return GetProgramDirectories().Any(directory => FilePaths.IsSameOrInside(path, directory));
    }

    public IReadOnlyList<string> GetExcludedDirectories(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        // In the portable mode the data directory is inside the program directory, which
        // already covers it; the list keeps the outermost directories only.
        var programDirectories = GetProgramDirectories().ToArray();
        return programDirectories
            .Where(directory => FilePaths.IsSameOrInside(directory, rootPath) && !FilePaths.IsSameOrInside(rootPath, directory))
            .Where(directory => !programDirectories.Any(other => !FilePaths.AreSame(other, directory) && FilePaths.IsSameOrInside(directory, other)))
            .ToArray();
    }

    private IEnumerable<string> GetProgramDirectories()
    {
        return new[] { _appPaths.ApplicationDirectory, _appPaths.LocalDataDirectory }
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(FilePaths.Normalize)
            .Distinct(FilePaths.Comparer);
    }
}
