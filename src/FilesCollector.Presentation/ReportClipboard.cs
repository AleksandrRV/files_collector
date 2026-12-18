using FilesCollector.Core.Reporting;
using FilesCollector.Presentation.Services;

namespace FilesCollector.Presentation;

/// <summary>
/// Puts report text on the clipboard: the size limit, the question before a large copy,
/// and retries while another program holds the clipboard. Shared by "Copy to clipboard"
/// and the history.
/// </summary>
/// <remarks>
/// <see cref="IClipboardService.TrySetText"/> makes one quick attempt. The retries wait
/// asynchronously between attempts, so the window keeps responding while a clipboard
/// manager or a remote desktop client holds the clipboard.
/// </remarks>
public sealed class ReportClipboard
{
    /// <summary>The largest report put on the clipboard: 64 MiB of UTF-8 text.</summary>
    public const long DefaultMaxReportBytes = 64L * 1024 * 1024;

    /// <summary>
    /// Above this estimate the user is asked first: 200K tokens is the context of most chat
    /// assistants, so a larger report rarely fits into one message.
    /// </summary>
    public const long DefaultConfirmationTokens = 200_000;

    private readonly UiServices _ui;

    public ReportClipboard(UiServices ui)
    {
        _ui = ui;
    }

    /// <summary>The largest report put on the clipboard, in UTF-8 bytes (tests make it small).</summary>
    public long MaxReportBytes { get; set; } = DefaultMaxReportBytes;

    /// <summary>The token estimate above which the user is asked before the copy.</summary>
    public long ConfirmationTokens { get; set; } = DefaultConfirmationTokens;

    /// <summary>
    /// The pauses between attempts while the clipboard is busy: six attempts within about
    /// 2.5 seconds. Tests make them short.
    /// </summary>
    public IReadOnlyList<TimeSpan> RetryDelays { get; set; } =
    [
        TimeSpan.FromMilliseconds(100),
        TimeSpan.FromMilliseconds(200),
        TimeSpan.FromMilliseconds(400),
        TimeSpan.FromMilliseconds(800),
        TimeSpan.FromMilliseconds(1000)
    ];

    /// <summary>"12 files, ~34K tokens"; without the files when they are not known.</summary>
    public static string Describe(int? fileCount, long utf8Bytes)
    {
        var tokens = DisplayFormat.Tokens(ReportFormat.EstimateTokens(utf8Bytes));
        return fileCount is { } count ? $"{DisplayFormat.Files(count)}, {tokens}" : tokens;
    }

    /// <summary>
    /// Asks before a report larger than <see cref="ConfirmationTokens"/> is copied. Called on
    /// the UI thread.
    /// </summary>
    /// <returns>True to go on: the report is small, or the user agreed.</returns>
    public bool ConfirmSize(long utf8Bytes, int? fileCount)
    {
        var tokens = ReportFormat.EstimateTokens(utf8Bytes);
        if (tokens <= ConfirmationTokens)
        {
            return true;
        }

        var files = fileCount is { } count ? $", {DisplayFormat.Files(count)}" : string.Empty;
        return _ui.Dialogs.Confirm(
            "Copy a large report",
            $"The report is {DisplayFormat.Size(utf8Bytes)} ({DisplayFormat.Tokens(tokens)}{files}). " +
            $"That is more than most chat assistants accept in one message (about {DisplayFormat.Tokens(ConfirmationTokens)}), " +
            "and pasting it may make the target application slow." + Environment.NewLine + Environment.NewLine +
            "Copy it to the clipboard anyway?");
    }

    /// <summary>
    /// Puts <paramref name="text"/> on the clipboard, trying again while another program
    /// holds it. Called on the UI thread; resumes on it.
    /// </summary>
    /// <returns>False when the clipboard stayed busy.</returns>
    public async Task<bool> TryCopyAsync(string text, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(text);
        if (_ui.Clipboard.TrySetText(text))
        {
            return true;
        }

        foreach (var delay in RetryDelays)
        {
            await Task.Delay(delay, cancellationToken);
            if (_ui.Clipboard.TrySetText(text))
            {
                return true;
            }
        }

        return false;
    }
}
