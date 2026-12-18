using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>Creating the report from the current plan and opening the result.</summary>
public sealed partial class ExportViewModel : ObservableObject, IDisposable
{
    private static readonly TimeSpan ToastDuration = TimeSpan.FromSeconds(6);

    private readonly IReportWriter _reportWriter;
    private readonly IReportTargetFactory _reportTargets;
    private readonly SettingsViewModel _settings;
    private readonly IAppPaths _appPaths;
    private readonly SessionState _session;
    private readonly PlanService _plan;
    private readonly InventoryService _inventory;
    private readonly PrefixPresetsViewModel _prefixPresets;
    private readonly HistoryViewModel _history;
    private readonly UiServices _ui;
    private readonly ILogger<ExportViewModel> _logger;
    private Timer? _toastTimer;

    public ExportViewModel(
        IReportWriter reportWriter,
        IReportTargetFactory reportTargets,
        SettingsViewModel settings,
        IAppPaths appPaths,
        SessionState session,
        PlanService plan,
        InventoryService inventory,
        PrefixPresetsViewModel prefixPresets,
        HistoryViewModel history,
        UiServices ui,
        ILogger<ExportViewModel> logger)
    {
        _reportWriter = reportWriter;
        _reportTargets = reportTargets;
        _settings = settings;
        _appPaths = appPaths;
        _session = session;
        _plan = plan;
        _inventory = inventory;
        _prefixPresets = prefixPresets;
        _history = history;
        _ui = ui;
        _logger = logger;
        _plan.PlanChanged += (_, _) => GenerateReportCommand.NotifyCanExecuteChanged();
        // A report missing from the history may be the last one.
        _history.Items.CollectionChanged += (_, _) => OpenOutputCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GenerateReportCommand))]
    private bool isGeneratingReport;

    [ObservableProperty]
    private string generationStatus = "No report has been created.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenOutputCommand))]
    private string? lastOutputPath;

    /// <summary>The short notice shown after a report has been created.</summary>
    [ObservableProperty]
    private bool isToastVisible;

    [ObservableProperty]
    private string toastText = string.Empty;

    public void Dispose()
    {
        _toastTimer?.Dispose();
    }

    [RelayCommand(CanExecute = nameof(CanGenerateReport), IncludeCancelCommand = true)]
    private async Task GenerateReport(CancellationToken cancellationToken)
    {
        IsGeneratingReport = true;
        try
        {
            await GenerateReportCoreAsync(cancellationToken);
        }
        finally
        {
            IsGeneratingReport = false;
        }
    }

    private async Task GenerateReportCoreAsync(CancellationToken cancellationToken)
    {
        GenerationStatus = "Preparing report generation...";
        CollectionPlan? plan;
        try
        {
            // Changes made a moment ago may still be waiting for their recalculation.
            plan = await _plan.GetUpToDatePlanAsync(cancellationToken);
        }
        catch (OperationCanceledException)
        {
            GenerationStatus = "Report generation canceled.";
            return;
        }

        if (plan is null)
        {
            GenerationStatus = "The report plan is not available.";
            return;
        }

        if (!_inventory.TryGetCurrentSnapshot(out _))
        {
            // Defensive: the plan must describe the root written into the report.
            GenerationStatus = "The report plan does not match the current scan root. Refresh the inventory.";
            return;
        }

        var preset = _session.ActivePreset;
        var progress = new Progress<ReportGenerationProgress>(value =>
        {
            GenerationStatus = $"Processing {value.CompletedFiles}/{value.TotalFiles}: {value.CurrentPath}";
        });
        var request = new ReportGenerationRequest(
            _session.ScanRoot,
            preset.Name,
            _prefixPresets.SelectedName,
            _prefixPresets.Content,
            preset.ScanOptions.RedactRootPath,
            preset.ScanOptions.IncludeFileMetadataBlocks,
            plan,
            preset.ScanOptions.MaxFileSizeBytes,
            preset.ScanOptions.FollowReparsePoints,
            preset.ScanOptions.LegacyTextCodePage,
            _settings.Current.CreateManifest);

        try
        {
            var result = await Task.Run(
                () =>
                {
                    using var target = _reportTargets.CreateOutputsFileTarget();
                    return _reportWriter.Write(request, target, progress, cancellationToken);
                },
                cancellationToken);
            LastOutputPath = result.ReportPath;
            var created = result.ManifestPath is null ? result.ReportFileName : $"{result.ReportFileName} (with manifest)";
            GenerationStatus = $"Report created: {created}";
            _history.Load();
            ShowToast($"Report created: {created}");
        }
        catch (OperationCanceledException)
        {
            GenerationStatus = "Report generation canceled.";
        }
        catch (IOException exception)
        {
            GenerationStatus = $"Report generation failed: {exception.Message}";
            _logger.LogWarning(exception, "Report generation failed for preset {PresetName}.", request.PresetName);
        }
        catch (UnauthorizedAccessException exception)
        {
            GenerationStatus = $"Report generation failed: {exception.Message}";
            _logger.LogWarning(exception, "Report generation was denied access for preset {PresetName}.", request.PresetName);
        }
        catch (Exception exception)
        {
            GenerationStatus = $"Report generation failed unexpectedly: {exception.Message}";
            _logger.LogError(exception, "Unexpected report generation failure for preset {PresetName}.", request.PresetName);
        }
    }

    private bool CanGenerateReport()
    {
        return !IsGeneratingReport && _plan.Current is not null;
    }

    [RelayCommand(CanExecute = nameof(CanOpenOutput))]
    private void OpenOutput()
    {
        if (string.IsNullOrWhiteSpace(LastOutputPath))
        {
            return;
        }

        if (!File.Exists(LastOutputPath))
        {
            // The report was deleted or moved after it had been created.
            _session.StatusText = $"The report no longer exists: {LastOutputPath}";
            OpenOutputCommand.NotifyCanExecuteChanged();
            _history.Load();
            return;
        }

        _ui.OpenInShell(LastOutputPath);
    }

    private bool CanOpenOutput()
    {
        return !string.IsNullOrWhiteSpace(LastOutputPath) && File.Exists(LastOutputPath);
    }

    [RelayCommand]
    private void OpenOutputs()
    {
        Directory.CreateDirectory(_appPaths.OutputsDirectory);
        _ui.OpenInShell(_appPaths.OutputsDirectory);
    }

    private void ShowToast(string message)
    {
        _toastTimer?.Dispose();
        ToastText = message;
        IsToastVisible = true;
        _toastTimer = new Timer(_ =>
        {
            _ui.Dispatcher.Post(() => IsToastVisible = false);
        }, null, ToastDuration, Timeout.InfiniteTimeSpan);
    }
}
