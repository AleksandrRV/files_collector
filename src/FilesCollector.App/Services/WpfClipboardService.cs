using System.Runtime.InteropServices;
using System.Windows;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App.Services;

/// <summary>
/// The Windows clipboard. Another program (a clipboard manager, a remote desktop client)
/// may hold it open for a moment; the copy is then retried a few times before giving up.
/// </summary>
internal sealed class WpfClipboardService : IClipboardService
{
    private const int Attempts = 5;
    private static readonly TimeSpan RetryDelay = TimeSpan.FromMilliseconds(60);

    public bool TrySetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch (ExternalException) when (attempt < Attempts)
            {
                // CLIPBRD_E_CANT_OPEN and similar: the clipboard is busy. The wait is short and
                // happens only in this rare case, so the UI thread is blocked for at most ~0.3 s.
                Thread.Sleep(RetryDelay);
            }
            catch (ExternalException)
            {
                return false;
            }
        }
    }
}
