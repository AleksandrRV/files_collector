using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Settings;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>
/// The "Settings" tab: application-wide settings. They apply to every preset, are saved
/// as soon as they change and never make a preset dirty.
/// </summary>
public sealed partial class SettingsViewModel : ObservableObject
{
    private readonly IAppSettingsStore _store;
    private readonly SessionState _session;
    private readonly ILogger<SettingsViewModel> _logger;
    private AppSettings _settings;

    public SettingsViewModel(IAppSettingsStore store, SessionState session, ILogger<SettingsViewModel> logger)
    {
        _store = store;
        _session = session;
        _logger = logger;
        _settings = store.LoadSettings();
        createManifest = _settings.CreateManifest;
        saveFileWhenCopying = _settings.SaveFileWhenCopying;
        includeReportInArchive = _settings.IncludeReportInArchive;
    }

    /// <summary>
    /// Whether a <c>manifest.json</c> (the list of files with sizes, modes and SHA-256) is
    /// written next to each report. Off by default: most users need only the report.
    /// </summary>
    [ObservableProperty]
    private bool createManifest;

    /// <summary>Whether "Copy to clipboard" also saves the report to the outputs folder. Off by default.</summary>
    [ObservableProperty]
    private bool saveFileWhenCopying;

    /// <summary>Whether the ZIP export also puts the Markdown report into the archive. Off by default.</summary>
    [ObservableProperty]
    private bool includeReportInArchive;

    /// <summary>The settings as they apply now, saved or not.</summary>
    public AppSettings Current => _settings;

    partial void OnCreateManifestChanged(bool value)
    {
        Save(_settings with { CreateManifest = value });
    }

    partial void OnSaveFileWhenCopyingChanged(bool value)
    {
        Save(_settings with { SaveFileWhenCopying = value });
    }

    partial void OnIncludeReportInArchiveChanged(bool value)
    {
        Save(_settings with { IncludeReportInArchive = value });
    }

    private void Save(AppSettings settings)
    {
        // The new value applies to this run even when it cannot be stored.
        _settings = settings;
        try
        {
            _store.SaveSettings(settings);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = $"The settings could not be saved: {exception.Message}";
            _logger.LogWarning(exception, "The application settings could not be saved.");
        }
    }
}
