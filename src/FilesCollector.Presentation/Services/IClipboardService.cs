namespace FilesCollector.Presentation.Services;

/// <summary>The system clipboard.</summary>
public interface IClipboardService
{
    /// <summary>
    /// Puts text on the clipboard. Another program may hold the clipboard for a moment, so
    /// the implementation retries for a short while before it gives up.
    /// </summary>
    /// <returns>False when the clipboard stayed unavailable.</returns>
    bool TrySetText(string text);
}
