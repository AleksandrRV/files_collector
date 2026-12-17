using System.ComponentModel;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App.Services;

/// <summary>Opens files and folders with the program Windows associates with them.</summary>
internal sealed class WpfShellService : IShellService
{
    public bool TryOpen(string path, [NotNullWhen(false)] out string? error)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        try
        {
            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = true
            });
            error = null;
            return true;
        }
        catch (Exception exception) when (exception is Win32Exception or InvalidOperationException or FileNotFoundException or PlatformNotSupportedException)
        {
            // Typical causes: no application is associated with ".md", or the shell refused to
            // start it. Opening a file must never bring the application down.
            error = exception.Message;
            return false;
        }
    }
}
