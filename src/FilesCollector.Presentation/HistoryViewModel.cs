using System.Text;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Reporting;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>The "History" tab: reports, ZIP archives and PDFs in the outputs folder, newest first.</summary>
/// <remarks>
/// A report is a <c>.md</c> file; its <c>.manifest.json</c>, written only when the setting
/// is on, is shown as a mark of the report, never as an entry of its own. A manifest whose
/// report has been deleted is ignored.
/// </remarks>
public sealed partial class HistoryViewModel
{
    private readonly IAppPaths _appPaths;
    private readonly SessionState _session;
    private readonly UiServices _ui;
    private readonly ReportClipboard _clipboard;
    private readonly ToastViewModel _toast;
    private readonly ILogger<HistoryViewModel> _logger;

    public HistoryViewModel(IAppPaths appPaths, SessionState session, UiServices ui, ReportClipboard clipboard, ToastViewModel toast, ILogger<HistoryViewModel> logger)
    {
        _appPaths = appPaths;
        _session = session;
        _ui = ui;
        _clipboard = clipboard;
        _toast = toast;
        _logger = logger;
    }

    /// <summary>A snapshot of the outputs folder, taken by <see cref="Load"/>.</summary>
    public ObservableCollection<ReportHistoryItem> Items { get; } = [];

    /// <summary>Reads the outputs folder again.</summary>
    public void Load()
    {
        Items.Clear();
        try
        {
            Directory.CreateDirectory(_appPaths.OutputsDirectory);
            var paths = Directory.EnumerateFiles(_appPaths.OutputsDirectory, "*.md")
                .Concat(Directory.EnumerateFiles(_appPaths.OutputsDirectory, "*.zip"))
                .Concat(Directory.EnumerateFiles(_appPaths.OutputsDirectory, "*.pdf"))
                // A three-letter pattern also matches longer extensions on Windows (8.3 names); keep the exact ones.
                .Where(path => Path.GetExtension(path).ToUpperInvariant() is ".MD" or ".ZIP" or ".PDF")
                .OrderByDescending(File.GetLastWriteTime);
            foreach (var path in paths)
            {
                var info = new FileInfo(path);
                var extension = Path.GetExtension(path).ToUpperInvariant();
                if (extension is ".ZIP" or ".PDF")
                {
                    // The archive, the PDF and the report of one moment share the base name: show the extension.
                    Items.Add(new ReportHistoryItem(path, info.Name, $"{info.LastWriteTime:yyyy-MM-dd HH:mm} | {DisplayFormat.Size(info.Length)} | {extension[1..]}"));
                    continue;
                }

                var manifestPath = Path.ChangeExtension(path, ".manifest.json");
                var hasManifest = File.Exists(manifestPath);
                Items.Add(new ReportHistoryItem(
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    $"{info.LastWriteTime:yyyy-MM-dd HH:mm} | {DisplayFormat.Size(info.Length)}{(hasManifest ? " | manifest" : string.Empty)}",
                    hasManifest ? manifestPath : null));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The outputs directory could not be enumerated.");
        }
    }

    [RelayCommand]
    private void Refresh()
    {
        Load();
    }

    [RelayCommand]
    private void OpenReport(ReportHistoryItem? item)
    {
        if (item is null || !EnsureExists(item))
        {
            return;
        }

        _ui.OpenInShell(item.FilePath);
    }

    [RelayCommand]
    private async Task CopyReportPath(ReportHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        _session.StatusText = await _clipboard.TryCopyAsync(item.FilePath, CancellationToken.None)
            ? $"Path copied: {item.FilePath}"
            : "Could not copy the path: the clipboard is in use by another program. Try again.";
    }

    /// <summary>Puts the text of a report on the clipboard, with the same limit and question as "Copy to clipboard".</summary>
    [RelayCommand(CanExecute = nameof(CanCopyReportContent))]
    private async Task CopyReportContent(ReportHistoryItem? item)
    {
        if (item is null || !EnsureExists(item))
        {
            return;
        }

        string text;
        try
        {
            var size = new FileInfo(item.FilePath).Length;
            if (size > _clipboard.MaxReportBytes)
            {
                _session.StatusText = $"The report is larger than {DisplayFormat.Size(_clipboard.MaxReportBytes)}, too large for the clipboard: {item.DisplayName}";
                return;
            }

            text = await Task.Run(() => File.ReadAllText(item.FilePath, Encoding.UTF8));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = $"Could not read the report: {exception.Message}";
            _logger.LogWarning(exception, "The report {ReportPath} could not be read for the clipboard.", item.FilePath);
            return;
        }

        var fileCount = ReportFormat.TryReadFileCount(text);
        var bytes = Encoding.UTF8.GetByteCount(text);
        if (!_clipboard.ConfirmSize(bytes, fileCount))
        {
            _session.StatusText = "Copying to the clipboard canceled.";
            return;
        }

        if (!await _clipboard.TryCopyAsync(text, CancellationToken.None))
        {
            _session.StatusText = "Could not copy the report: the clipboard is in use by another program. Try again.";
            return;
        }

        var description = ReportClipboard.Describe(fileCount, bytes);
        _session.StatusText = $"Copied to the clipboard: {item.DisplayName} ({description}).";
        _toast.Show($"Copied: {description}");
    }

    /// <summary>Only the Markdown report has text to copy (not a ZIP archive or a PDF).</summary>
    private static bool CanCopyReportContent(ReportHistoryItem? item)
    {
        return item is { IsMarkdown: true };
    }

    /// <summary>
    /// False when the file has been deleted since the folder was read: the stale entry is
    /// dropped instead of failing.
    /// </summary>
    private bool EnsureExists(ReportHistoryItem item)
    {
        if (File.Exists(item.FilePath))
        {
            return true;
        }

        Items.Remove(item);
        _session.StatusText = $"The report no longer exists: {item.DisplayName}";
        return false;
    }
}
