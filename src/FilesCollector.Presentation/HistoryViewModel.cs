using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>The "History" tab: reports in the outputs folder, newest first.</summary>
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
    private readonly ILogger<HistoryViewModel> _logger;

    public HistoryViewModel(IAppPaths appPaths, SessionState session, UiServices ui, ILogger<HistoryViewModel> logger)
    {
        _appPaths = appPaths;
        _session = session;
        _ui = ui;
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
            foreach (var path in Directory.EnumerateFiles(_appPaths.OutputsDirectory, "*.md")
                         .OrderByDescending(File.GetLastWriteTime))
            {
                var info = new FileInfo(path);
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
        if (item is null)
        {
            return;
        }

        if (!File.Exists(item.FilePath))
        {
            // The file may have been deleted since the folder was read. Drop the stale entry
            // instead of failing to open it.
            Items.Remove(item);
            _session.StatusText = $"The report no longer exists: {item.DisplayName}";
            return;
        }

        _ui.OpenInShell(item.FilePath);
    }

    [RelayCommand]
    private void CopyReportPath(ReportHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        _session.StatusText = _ui.Clipboard.TrySetText(item.FilePath)
            ? $"Path copied: {item.FilePath}"
            : "Could not copy the path: the clipboard is in use by another program. Try again.";
    }
}
