namespace FilesCollector.Core.FileSystem;

/// <summary>
/// The form in which extensions are stored and compared: lower case with a leading dot
/// (".png"), or <see cref="None"/> for files without an extension.
/// </summary>
public static class FileExtensions
{
    /// <summary>The extension of files that have none.</summary>
    public const string None = "[no extension]";

    /// <summary>The extension of a file name or path in the stored form.</summary>
    public static string FromFileName(string fileName)
    {
        var extension = Path.GetExtension(fileName);
        return string.IsNullOrEmpty(extension) ? None : extension.ToLowerInvariant();
    }

    /// <summary>
    /// An extension typed by the user or read from a preset ("PNG", ".png", " .Png ") in the
    /// stored form; <see cref="None"/> is kept.
    /// </summary>
    public static string Normalize(string extension)
    {
        ArgumentNullException.ThrowIfNull(extension);
        var trimmed = extension.Trim();
        if (string.Equals(trimmed, None, StringComparison.OrdinalIgnoreCase))
        {
            return None;
        }

        var lower = trimmed.ToLowerInvariant();
        return lower.StartsWith('.') ? lower : "." + lower;
    }
}
