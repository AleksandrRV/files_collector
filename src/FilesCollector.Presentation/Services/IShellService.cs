using System.Diagnostics.CodeAnalysis;

namespace FilesCollector.Presentation.Services;

/// <summary>Opens files and folders the way Explorer does.</summary>
public interface IShellService
{
    /// <summary>
    /// Opens a file with its associated application or a folder in Explorer.
    /// </summary>
    /// <param name="path">An existing file or folder.</param>
    /// <param name="error">Why it could not be opened, for example no application is associated with the extension.</param>
    bool TryOpen(string path, [NotNullWhen(false)] out string? error);
}
