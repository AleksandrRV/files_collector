namespace FilesCollector.Core.FileSystem;

/// <summary>
/// Comparison of file system paths as Windows does it: case-insensitive, with "." and ".."
/// resolved and without a trailing separator ("C:\Data\" and "c:\data" are the same).
/// </summary>
public static class FilePaths
{
    public static StringComparison Comparison => StringComparison.OrdinalIgnoreCase;

    public static StringComparer Comparer => StringComparer.OrdinalIgnoreCase;

    /// <summary>The full path without a trailing separator (a drive root such as "C:\" keeps it).</summary>
    public static string Normalize(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>True when both paths name the same file or directory.</summary>
    public static bool AreSame(string left, string right)
    {
        return string.Equals(Normalize(left), Normalize(right), Comparison);
    }

    /// <summary>True when <paramref name="path"/> is <paramref name="directory"/> or lies inside it ("C:\ab" is not inside "C:\a").</summary>
    public static bool IsSameOrInside(string path, string directory)
    {
        var normalizedPath = Normalize(path);
        var normalizedDirectory = Normalize(directory);
        if (!normalizedPath.StartsWith(normalizedDirectory, Comparison))
        {
            return false;
        }

        return normalizedPath.Length == normalizedDirectory.Length
            || Path.EndsInDirectorySeparator(normalizedDirectory)
            || normalizedPath[normalizedDirectory.Length] == Path.DirectorySeparatorChar
            || normalizedPath[normalizedDirectory.Length] == Path.AltDirectorySeparatorChar;
    }
}
