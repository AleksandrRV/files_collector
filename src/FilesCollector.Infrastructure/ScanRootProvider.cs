using System.Runtime.InteropServices;
using FilesCollector.Core;
using FilesCollector.Core.FileSystem;

namespace FilesCollector.Infrastructure;

public sealed class ScanRootProvider : IScanRootProvider
{
    private readonly IAppPaths _appPaths;
    private readonly Lazy<string> _homeDirectory;
    private readonly Lazy<string> _downloadsDirectory;

    /// <param name="appPaths">The program folders, which cannot be scanned.</param>
    /// <param name="homeDirectory">The user's home folder; by default the one of the current user.</param>
    /// <param name="downloadsDirectory">The user's Downloads folder; by default the one Windows knows (it may have been moved).</param>
    public ScanRootProvider(IAppPaths appPaths, string? homeDirectory = null, string? downloadsDirectory = null)
    {
        _appPaths = appPaths;
        _homeDirectory = new Lazy<string>(() => homeDirectory ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
        _downloadsDirectory = new Lazy<string>(() => downloadsDirectory ?? GetDownloadsDirectory(_homeDirectory.Value));
    }

    public string GetHomeDirectory()
    {
        return _homeDirectory.Value;
    }

    public ScanRootWarning? GetWarning(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return ScanRootSafety.Evaluate(path, _homeDirectory.Value, _downloadsDirectory.Value);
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

    /// <summary>The Downloads folder as Windows knows it (the user may have moved it), or "Downloads" in the home folder.</summary>
    private static string GetDownloadsDirectory(string homeDirectory)
    {
        if (OperatingSystem.IsWindows())
        {
            var downloads = NativeMethods.FolderIdDownloads;
            if (NativeMethods.SHGetKnownFolderPath(ref downloads, 0, IntPtr.Zero, out var pathPointer) == 0)
            {
                try
                {
                    var path = Marshal.PtrToStringUni(pathPointer);
                    if (!string.IsNullOrWhiteSpace(path))
                    {
                        return path;
                    }
                }
                finally
                {
                    Marshal.FreeCoTaskMem(pathPointer);
                }
            }
        }

        return string.IsNullOrWhiteSpace(homeDirectory) ? string.Empty : Path.Combine(homeDirectory, "Downloads");
    }

    private IEnumerable<string> GetProgramDirectories()
    {
        return new[] { _appPaths.ApplicationDirectory, _appPaths.LocalDataDirectory }
            .Where(directory => !string.IsNullOrWhiteSpace(directory))
            .Select(FilePaths.Normalize)
            .Distinct(FilePaths.Comparer);
    }

    private static class NativeMethods
    {
        /// <summary>FOLDERID_Downloads.</summary>
        internal static readonly Guid FolderIdDownloads = new("374DE290-123F-4565-9164-39C4925E467B");

        /// <summary>The path of a known folder (Windows Vista and later); the caller frees it with CoTaskMemFree.</summary>
        [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int SHGetKnownFolderPath(ref Guid folderId, uint flags, IntPtr token, out IntPtr path);
    }
}
