namespace FilesCollector.Presentation.Services;

/// <summary>The system clipboard.</summary>
public interface IClipboardService
{
    /// <summary>
    /// Puts text on the clipboard in one quick attempt; called on the UI thread. Another
    /// program may hold the clipboard for a moment: the attempt then fails at once, and
    /// <see cref="ReportClipboard.TryCopyAsync"/> tries again without blocking the window.
    /// </summary>
    /// <returns>False when the clipboard is busy (or there is not enough memory for the text).</returns>
    bool TrySetText(string text);
}
