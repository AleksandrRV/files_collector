using System.Text;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Secrets;
using FilesCollector.Core.Signatures;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>What an export makes.</summary>
public enum ExportKind
{
    /// <summary>The Markdown report in the outputs folder.</summary>
    Report,

    /// <summary>The text of the report on the clipboard.</summary>
    Clipboard,

    /// <summary>The original files in a ZIP archive.</summary>
    Archive,

    /// <summary>The text of the report as one PDF.</summary>
    Pdf
}

/// <summary>
/// Creating the report from the current plan — as a file, on the clipboard, as a ZIP archive
/// or a PDF — and opening the result. The quick report uses the same exports with its own
/// plan (<see cref="ExportAsync"/>).
/// </summary>
/// <remarks>
/// Before every export the files it would read are checked for secrets (unless the setting
/// is off): when some may hold keys, tokens or passwords, the user chooses to leave them out,
/// to export them anyway, or to cancel. Files exported anyway are not asked about again in
/// this session until they change.
/// </remarks>
public sealed partial class ExportViewModel : ObservableObject
{
    private readonly IReportWriter _reportWriter;
    private readonly IReportTargetFactory _reportTargets;
    private readonly IArchiveExporter _archiveExporter;
    private readonly IPdfReportExporter _pdfExporter;
    private readonly SettingsViewModel _settings;
    private readonly ReportClipboard _clipboard;
    private readonly ToastViewModel _toast;
    private readonly IAppPaths _appPaths;
    private readonly SessionState _session;
    private readonly PlanService _plan;
    private readonly GitIgnoreService _gitIgnore;
    private readonly InventoryService _inventory;
    private readonly PrefixPresetsViewModel _prefixPresets;
    private readonly HistoryViewModel _history;
    private readonly UiServices _ui;
    private readonly ISecretScanner _secretScanner;
    private readonly ILogger<ExportViewModel> _logger;
    private readonly HashSet<(string FullPath, FileVersion Version)> _acceptedSecretFiles = [];
    private CancellationTokenSource? _externalCancellation;

    public ExportViewModel(
        IReportWriter reportWriter,
        IReportTargetFactory reportTargets,
        IArchiveExporter archiveExporter,
        IPdfReportExporter pdfExporter,
        SettingsViewModel settings,
        ReportClipboard clipboard,
        ToastViewModel toast,
        IAppPaths appPaths,
        SessionState session,
        PlanService plan,
        GitIgnoreService gitIgnore,
        InventoryService inventory,
        PrefixPresetsViewModel prefixPresets,
        HistoryViewModel history,
        UiServices ui,
        ISecretScanner secretScanner,
        ILogger<ExportViewModel> logger)
    {
        _reportWriter = reportWriter;
        _reportTargets = reportTargets;
        _archiveExporter = archiveExporter;
        _pdfExporter = pdfExporter;
        _settings = settings;
        _clipboard = clipboard;
        _toast = toast;
        _appPaths = appPaths;
        _session = session;
        _plan = plan;
        _gitIgnore = gitIgnore;
        _inventory = inventory;
        _prefixPresets = prefixPresets;
        _history = history;
        _ui = ui;
        _secretScanner = secretScanner;
        _logger = logger;
        _plan.PlanChanged += (_, _) =>
        {
            GenerateReportCommand.NotifyCanExecuteChanged();
            CopyReportToClipboardCommand.NotifyCanExecuteChanged();
            ExportArchiveCommand.NotifyCanExecuteChanged();
            ExportPdfCommand.NotifyCanExecuteChanged();
        };
        // A report missing from the history may be the last one.
        _history.Items.CollectionChanged += (_, _) => OpenOutputCommand.NotifyCanExecuteChanged();
    }

    /// <summary>
    /// Raised with the paths (relative to the scan root) of the files the user left out of a
    /// main-window export because they may hold secrets; they get an "Excluded" rule.
    /// </summary>
    public event EventHandler<IReadOnlyList<string>>? SecretFilesExcluded;

    /// <summary>A report or an archive is being created (file, clipboard, ZIP, PDF); one at a time.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GenerateReportCommand))]
    [NotifyCanExecuteChangedFor(nameof(CopyReportToClipboardCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportArchiveCommand))]
    [NotifyCanExecuteChangedFor(nameof(ExportPdfCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool isGeneratingReport;

    [ObservableProperty]
    private string generationStatus = "No report has been created.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(OpenOutputCommand))]
    private string? lastOutputPath;

    [RelayCommand(CanExecute = nameof(CanGenerateReport), IncludeCancelCommand = true)]
    private Task GenerateReport(CancellationToken cancellationToken)
    {
        return RunAsync(GenerateReportCoreAsync, cancellationToken);
    }

    /// <summary>
    /// Creates the report and puts its text on the clipboard (Ctrl+Shift+C). The report is
    /// saved to the outputs folder too only when the setting says so.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGenerateReport), IncludeCancelCommand = true)]
    private Task CopyReportToClipboard(CancellationToken cancellationToken)
    {
        return RunAsync(CopyReportToClipboardCoreAsync, cancellationToken);
    }

    /// <summary>
    /// Copies the original files of the plan (Full and Signatures) into a ZIP archive in the
    /// outputs folder (Ctrl+E); the report goes in too only when the setting says so.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGenerateReport), IncludeCancelCommand = true)]
    private Task ExportArchive(CancellationToken cancellationToken)
    {
        return RunAsync(ExportArchiveCoreAsync, cancellationToken);
    }

    /// <summary>
    /// Saves the full text of the report as one PDF in the outputs folder (Ctrl+Shift+P),
    /// with the font made smaller until it fits into the page limit of the settings.
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanGenerateReport), IncludeCancelCommand = true)]
    private Task ExportPdf(CancellationToken cancellationToken)
    {
        return RunAsync(ExportPdfCoreAsync, cancellationToken);
    }

    /// <summary>
    /// Makes a report, a clipboard copy, an archive or a PDF of a request made elsewhere (the
    /// quick report): one export at a time, with the same status, cancel and history as the
    /// main window's. Does nothing while another export runs.
    /// </summary>
    /// <param name="kind">What to make.</param>
    /// <param name="prepareRequest">Makes the request; null (with the reason in <see cref="GenerationStatus"/>) when there is none.</param>
    public async Task ExportAsync(ExportKind kind, Func<CancellationToken, Task<ReportGenerationRequest?>> prepareRequest)
    {
        ArgumentNullException.ThrowIfNull(prepareRequest);
        if (IsGeneratingReport)
        {
            return;
        }

        using var cancellation = new CancellationTokenSource();
        _externalCancellation = cancellation;
        try
        {
            Func<ReportGenerationRequest, CancellationToken, Task> body = kind switch
            {
                ExportKind.Report => GenerateReportCoreAsync,
                ExportKind.Clipboard => CopyReportToClipboardCoreAsync,
                ExportKind.Archive => ExportArchiveCoreAsync,
                ExportKind.Pdf => ExportPdfCoreAsync,
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null)
            };
            await RunAsync(body, cancellation.Token, prepareRequest);
        }
        finally
        {
            _externalCancellation = null;
        }
    }

    /// <summary>Cancels the report or archive that is being created, whichever command or window started it.</summary>
    [RelayCommand(CanExecute = nameof(IsGeneratingReport))]
    private void Cancel()
    {
        GenerateReportCommand.Cancel();
        CopyReportToClipboardCommand.Cancel();
        ExportArchiveCommand.Cancel();
        ExportPdfCommand.Cancel();
        _externalCancellation?.Cancel();
    }

    /// <summary>The most skipped files listed in the message after an export; the rest are counted.</summary>
    public const int MaxSkippedFilesShown = 15;

    private bool CanGenerateReport()
    {
        return !IsGeneratingReport && _plan.Current is not null;
    }

    private async Task RunAsync(
        Func<ReportGenerationRequest, CancellationToken, Task> body,
        CancellationToken cancellationToken,
        Func<CancellationToken, Task<ReportGenerationRequest?>>? prepareRequest = null)
    {
        IsGeneratingReport = true;
        ReportGenerationRequest? request = null;
        try
        {
            GenerationStatus = "Preparing report generation...";
            request = await (prepareRequest ?? PrepareRequestAsync)(cancellationToken);
            if (request is not null)
            {
                request = await CheckSecretsAsync(request, isMainWindowPlan: prepareRequest is null, cancellationToken);
            }

            if (request is not null)
            {
                await body(request, cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            GenerationStatus = "Report generation canceled.";
        }
        catch (ReportTooLargeException exception)
        {
            GenerationStatus = $"The report is larger than {DisplayFormat.Size(exception.LimitBytes)}, too large for the clipboard. Use Create report instead.";
        }
        catch (PdfPageLimitException exception)
        {
            GenerationStatus = $"The report does not fit into {exception.MaxPages} page(s) even at {exception.MinimumFontSize} pt (it needs {exception.RequiredPages}). Raise the page limit in Settings or collect fewer files.";
        }
        catch (IOException exception)
        {
            GenerationStatus = $"Report generation failed: {exception.Message}";
            _logger.LogWarning(exception, "Report generation failed for preset {PresetName}.", request?.PresetName);
        }
        catch (UnauthorizedAccessException exception)
        {
            GenerationStatus = $"Report generation failed: {exception.Message}";
            _logger.LogWarning(exception, "Report generation was denied access for preset {PresetName}.", request?.PresetName);
        }
        catch (Exception exception)
        {
            GenerationStatus = $"Report generation failed unexpectedly: {exception.Message}";
            _logger.LogError(exception, "Unexpected report generation failure for preset {PresetName}.", request?.PresetName);
        }
        finally
        {
            IsGeneratingReport = false;
        }
    }

    /// <summary>The request for the current plan; null (with the reason in the status) when there is none.</summary>
    private async Task<ReportGenerationRequest?> PrepareRequestAsync(CancellationToken cancellationToken)
    {
        // The .gitignore files of the root may still be being searched; their rules decide
        // which files the plan contains.
        await _gitIgnore.WaitUntilLoadedAsync(cancellationToken);
        // Changes made a moment ago may still be waiting for their recalculation.
        var plan = await _plan.GetUpToDatePlanAsync(cancellationToken);
        if (plan is null)
        {
            GenerationStatus = "The report plan is not available.";
            return null;
        }

        if (!_inventory.TryGetCurrentSnapshot(out _))
        {
            // Defensive: the plan must describe the root written into the report.
            GenerationStatus = "The report plan does not match the current scan root. Refresh the inventory.";
            return null;
        }

        var preset = _session.ActivePreset;
        return new ReportGenerationRequest(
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
            _settings.Current.CreateManifest)
        {
            Signatures = new SignatureOptions(preset.ScanOptions.SignaturesIncludePrivateMembers)
        };
    }

    /// <summary>
    /// Checks the files the export would read for secrets and asks about those that may hold
    /// one. Returns the request to export (without the files the user left out), or
    /// <see langword="null"/> when the export is cancelled.
    /// </summary>
    private async Task<ReportGenerationRequest?> CheckSecretsAsync(ReportGenerationRequest request, bool isMainWindowPlan, CancellationToken cancellationToken)
    {
        if (!_settings.Current.CheckSecretsBeforeExport)
        {
            return request;
        }

        GenerationStatus = "Checking files for secrets...";
        var progress = new Progress<SecretScanProgress>(value => GenerationStatus = $"Checking files for secrets {value.CheckedFiles}/{value.TotalFiles}...");
        var findings = await _secretScanner.ScanAsync(request.Plan.Items, progress, cancellationToken);
        var open = findings.Where(finding => !_acceptedSecretFiles.Contains((finding.FullPath, finding.Version))).ToList();
        if (open.Count == 0)
        {
            return request;
        }

        switch (_ui.Dialogs.AskAboutSecrets(open, isMainWindowPlan))
        {
            case SecretsDecision.Continue:
                foreach (var finding in open)
                {
                    _acceptedSecretFiles.Add((finding.FullPath, finding.Version));
                }

                if (_logger.IsEnabled(LogLevel.Information))
                {
                    _logger.LogInformation("The user exported {Count} file(s) that may hold secrets.", open.Count);
                }
                return request;
            case SecretsDecision.ExcludeAndContinue:
                var excluded = open.Select(finding => finding.FullPath).ToHashSet(StringComparer.Ordinal);
                var items = request.Plan.Items
                    .Select(item => excluded.Contains(item.FullPath) ? item with { Mode = CollectionMode.Excluded, Reason = ReasonCodes.PossibleSecret } : item)
                    .ToList();
                if (isMainWindowPlan)
                {
                    SecretFilesExcluded?.Invoke(this, open.Select(finding => finding.RelativePath).ToList());
                }

                return request with { Plan = new CollectionPlan(items, request.Plan.ExtensionCounts) };
            default:
                GenerationStatus = $"Export canceled: {open.Count} file(s) may hold secrets.";
                return null;
        }
    }

    private Progress<ReportGenerationProgress> CreateProgress()
    {
        return new Progress<ReportGenerationProgress>(value =>
        {
            var action = value.Stage switch
            {
                ExportStage.Archive => "Archiving",
                ExportStage.Pdf => "Writing PDF page",
                _ => "Processing"
            };
            GenerationStatus = $"{action} {value.CompletedFiles}/{value.TotalFiles}: {value.CurrentPath}";
        });
    }

    private async Task GenerateReportCoreAsync(ReportGenerationRequest request, CancellationToken cancellationToken)
    {
        var progress = CreateProgress();
        var result = await Task.Run(
            () =>
            {
                using var target = _reportTargets.CreateOutputsFileTarget();
                return _reportWriter.Write(request, target, progress, cancellationToken);
            },
            cancellationToken);
        var created = OnReportSaved(result);
        GenerationStatus = $"Report created: {created}";
        _toast.Show($"Report created: {created}");
    }

    private async Task CopyReportToClipboardCoreAsync(ReportGenerationRequest request, CancellationToken cancellationToken)
    {
        var progress = CreateProgress();
        var saveFile = _settings.Current.SaveFileWhenCopying;
        var maxBytes = _clipboard.MaxReportBytes;
        var (result, text) = await Task.Run(
            () => saveFile ? WriteFileAndRead(request, maxBytes, progress, cancellationToken) : WriteText(request, maxBytes, progress, cancellationToken),
            cancellationToken);

        var saved = saveFile ? $" Saved: {OnReportSaved(result)}." : string.Empty;
        if (text is null)
        {
            // Only with the file: it is kept, the clipboard is not touched.
            GenerationStatus = $"The report is larger than {DisplayFormat.Size(maxBytes)}, too large for the clipboard.{saved}";
            return;
        }

        var fileCount = result.FullCount + result.SignaturesCount + result.ListedCount;
        var bytes = Encoding.UTF8.GetByteCount(text);
        if (!_clipboard.ConfirmSize(bytes, fileCount))
        {
            GenerationStatus = $"Copying to the clipboard canceled.{saved}";
            return;
        }

        if (!await _clipboard.TryCopyAsync(text, cancellationToken))
        {
            GenerationStatus = $"Could not copy the report: the clipboard is in use by another program. Try again.{saved}";
            return;
        }

        var description = ReportClipboard.Describe(fileCount, bytes);
        GenerationStatus = $"Copied to the clipboard: {description}.{saved}";
        _toast.Show($"Copied: {description}");
    }

    private async Task ExportArchiveCoreAsync(ReportGenerationRequest request, CancellationToken cancellationToken)
    {
        var includeReport = _settings.Current.IncludeReportInArchive;
        if (request.Plan.FullCount + request.Plan.SignaturesCount == 0 && !includeReport)
        {
            GenerationStatus = "Nothing to archive: no file is in Full or Signatures mode.";
            return;
        }

        var progress = CreateProgress();
        var result = await Task.Run(() => _archiveExporter.Export(request, includeReport, progress, cancellationToken), cancellationToken);
        LastOutputPath = result.ArchivePath;
        _history.Load();

        var name = Path.GetFileName(result.ArchivePath);
        var summary = $"{DisplayFormat.Files(result.FileCount)}, {DisplayFormat.Size(result.TotalBytes)}{(result.ReportFileName is null ? string.Empty : ", with the report")}";
        if (result.Skipped.Count == 0)
        {
            GenerationStatus = $"ZIP archive created: {name} ({summary}).";
            _toast.Show($"ZIP archive created: {summary}");
            return;
        }

        GenerationStatus = $"ZIP archive created: {name} ({summary}); {DisplayFormat.Files(result.Skipped.Count)} skipped.";
        _toast.Show($"ZIP archive created: {summary}; {result.Skipped.Count} skipped");
        _ui.Dialogs.ShowMessage("Some files were not archived", DescribeSkipped(name, result.Skipped));
    }

    private async Task ExportPdfCoreAsync(ReportGenerationRequest request, CancellationToken cancellationToken)
    {
        var progress = CreateProgress();
        var options = new PdfExportOptions(_settings.Current.PdfMaxPages, _settings.Current.PdfAllowColumns);
        PdfExportResult result;
        try
        {
            result = await Task.Run(() => _pdfExporter.Export(request, options, progress, cancellationToken), cancellationToken);
        }
        catch (ReportTooLargeException exception)
        {
            GenerationStatus = $"The report is larger than {DisplayFormat.Size(exception.LimitBytes)}, too large for a PDF. Use Create report instead.";
            return;
        }

        LastOutputPath = result.PdfPath;
        _history.Load();
        var columns = result.Columns > 1 ? $", {result.Columns} columns" : string.Empty;
        var summary = $"{result.PageCount} page(s), {result.FontSize.ToString("0.#", System.Globalization.CultureInfo.CurrentCulture)} pt{columns}";
        GenerationStatus = $"PDF created: {Path.GetFileName(result.PdfPath)} ({summary}, {DisplayFormat.Files(result.FileCount)}).";
        _toast.Show($"PDF created: {summary}");
    }

    private static string DescribeSkipped(string archiveName, IReadOnlyList<ArchiveSkippedFile> skipped)
    {
        var lines = new List<string>
        {
            $"{archiveName} was created without {DisplayFormat.Files(skipped.Count)}:",
            string.Empty
        };
        lines.AddRange(skipped.Take(MaxSkippedFilesShown).Select(file =>
            $"• {file.RelativePath} — {ReasonCodes.Describe(file.Reason)}{(file.Detail is null ? string.Empty : $" ({file.Detail.TrimEnd('.')})")}"));
        if (skipped.Count > MaxSkippedFilesShown)
        {
            lines.Add($"…and {skipped.Count - MaxSkippedFilesShown} more.");
        }

        return string.Join(Environment.NewLine, lines);
    }

    private (ReportGenerationResult Result, string? Text) WriteText(
        ReportGenerationRequest request,
        long maxBytes,
        IProgress<ReportGenerationProgress> progress,
        CancellationToken cancellationToken)
    {
        using var target = _reportTargets.CreateTextTarget(maxBytes);
        var result = _reportWriter.Write(request, target, progress, cancellationToken);
        return (result, target.Text);
    }

    /// <returns>The saved report and its text; the text is null when the report is too large for the clipboard.</returns>
    private (ReportGenerationResult Result, string? Text) WriteFileAndRead(
        ReportGenerationRequest request,
        long maxBytes,
        IProgress<ReportGenerationProgress> progress,
        CancellationToken cancellationToken)
    {
        ReportGenerationResult result;
        using (var target = _reportTargets.CreateOutputsFileTarget())
        {
            result = _reportWriter.Write(request, target, progress, cancellationToken);
        }

        var path = result.ReportPath ?? throw new InvalidOperationException("The file target returned no path.");
        return new FileInfo(path).Length > maxBytes
            ? (result, null)
            : (result, File.ReadAllText(path, Encoding.UTF8));
    }

    /// <summary>Shows a report saved to the outputs folder; returns its name for the messages.</summary>
    private string OnReportSaved(ReportGenerationResult result)
    {
        LastOutputPath = result.ReportPath;
        _history.Load();
        return result.ManifestPath is null ? result.ReportFileName : $"{result.ReportFileName} (with manifest)";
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
}
