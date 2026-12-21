using System.Collections.Specialized;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Prefixes;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Signatures;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;
using Microsoft.Extensions.Logging;

namespace FilesCollector.Presentation;

/// <summary>How a line of the quick report is shown.</summary>
public enum QuickReportLineSeverity
{
    Ok,

    /// <summary>Harmless, but worth a look: a repeated line, an empty folder, a file that stays out.</summary>
    Warning,

    /// <summary>Must be corrected before a report is made.</summary>
    Error
}

/// <summary>A line of the quick report as the window shows it next to the editor.</summary>
public sealed record QuickReportLineItem(int LineNumber, string Path, string Message, QuickReportLineSeverity Severity)
{
    public string Glyph => Severity switch
    {
        QuickReportLineSeverity.Ok => "✓",
        QuickReportLineSeverity.Warning => "!",
        _ => "✗"
    };
}

/// <summary>A choice of the prefix list of the quick report.</summary>
/// <param name="Key"><see cref="QuickReportState.SameAsMainWindowPrefix"/>, <see cref="QuickReportState.NoPrefix"/> or the id of a prefix preset.</param>
/// <param name="Name">The text of the choice.</param>
public sealed record QuickReportPrefixChoice(string Key, string Name);

/// <summary>
/// The "Quick report" window: a report of the files and folders listed one per line, without
/// a preset's rules. Its report, clipboard copy and archive go through the exports of the
/// main window (<see cref="ExportViewModel.ExportAsync"/>).
/// </summary>
/// <remarks>
/// <para>
/// Every line is checked while the user types (after a short pause, on a worker thread, see
/// <see cref="QuickReportPlanner"/>): a file, a folder with the number of its files, or why
/// the line names nothing. Below the lines: the files, the size and the token estimate of the
/// report. A report is made only when no line is wrong.
/// </para>
/// <para>
/// The list, the mode, the filter option and the prefix are kept between runs
/// (<see cref="IQuickReportStore"/>): read when the window opens for the first time, written
/// when it closes, when an export starts and when the application closes.
/// </para>
/// Members are called on the UI thread.
/// </remarks>
public sealed partial class QuickReportViewModel : ObservableObject, IDisposable
{
    /// <summary>The pause after typing before the lines are checked.</summary>
    public static readonly TimeSpan DefaultDelay = TimeSpan.FromMilliseconds(300);

    /// <summary>The preset name of the report: it names the files too ("…_Quick_report.md").</summary>
    public const string ReportName = "Quick report";

    private const string EmptyMessage = "List the files and folders of the report, one per line.";

    private readonly SessionState _session;
    private readonly InventoryService _inventory;
    private readonly PlanService _plan;
    private readonly GitIgnoreService _gitIgnore;
    private readonly ExportViewModel _export;
    private readonly SettingsViewModel _settings;
    private readonly PrefixPresetsViewModel _prefixPresets;
    private readonly IPrefixPresetRepository _prefixRepository;
    private readonly IQuickReportStore _store;
    private readonly QuickReportPlanner _planner;

    /// <summary>
    /// Starts the check on a worker thread. Tests replace it to make the check finish at once,
    /// before the UI thread awaits it (which a busy computer can do too).
    /// </summary>
    internal Func<Func<QuickReportResult>, CancellationToken, Task<QuickReportResult>> StartWork { get; set; } = Task.Run;
    private readonly IFileContentProbe _contentProbe;
    private readonly IUiDispatcher _dispatcher;
    private readonly ILogger<QuickReportViewModel> _logger;
    private QuickReportResult? _result;
    private Task<QuickReportResult?>? _validation;
    private CancellationTokenSource? _validationCancellation;
    private Timer? _delayTimer;
    private int _requestedVersion;
    private int _resultVersion = -1;
    private int _validationVersion = -1;
    private bool _isLoaded;
    private bool _isUpdatingPrefixChoices;
    private bool _isDisposed;

    public QuickReportViewModel(
        SessionState session,
        InventoryService inventory,
        PlanService plan,
        GitIgnoreService gitIgnore,
        ExportViewModel export,
        SettingsViewModel settings,
        PrefixPresetsViewModel prefixPresets,
        IPrefixPresetRepository prefixRepository,
        IQuickReportStore store,
        QuickReportPlanner planner,
        IFileContentProbe contentProbe,
        UiServices ui,
        ILogger<QuickReportViewModel> logger)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _session = session;
        _inventory = inventory;
        _plan = plan;
        _gitIgnore = gitIgnore;
        _export = export;
        _settings = settings;
        _prefixPresets = prefixPresets;
        _prefixRepository = prefixRepository;
        _store = store;
        _planner = planner;
        _contentProbe = contentProbe;
        _dispatcher = ui.Dispatcher;
        _logger = logger;

        // The plan follows every change of the root, the inventory, the preset and its .gitignore
        // rules: the lines are checked again then.
        _plan.PlanChanged += (_, _) =>
        {
            // A check waiting for the pause after typing will see the new plan anyway.
            if (IsOpen && _delayTimer is null)
            {
                ScheduleValidation(TimeSpan.Zero);
            }
        };
        _export.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(ExportViewModel.IsGeneratingReport))
            {
                NotifyExportCommands();
            }
        };
        _prefixPresets.Items.CollectionChanged += OnPrefixPresetsChanged;
        _prefixPresets.StateChanged += (_, _) => UpdatePrefixChoices();
    }

    /// <summary>The pause after typing; tests set it to zero.</summary>
    public TimeSpan Delay { get; set; } = DefaultDelay;

    /// <summary>True while the window is shown.</summary>
    public bool IsOpen { get; private set; }

    /// <summary>The lines: one file or folder per line.</summary>
    [ObservableProperty]
    private string text = string.Empty;

    /// <summary>The mode of every file: Full or Signatures.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsFullMode))]
    [NotifyPropertyChangedFor(nameof(IsSignaturesMode))]
    private CollectionMode mode = CollectionMode.Full;

    /// <summary>Whether the files inside a listed folder go through the filters of the preset. On by default.</summary>
    [ObservableProperty]
    private bool applyPresetFilters = true;

    [ObservableProperty]
    private QuickReportPrefixChoice? selectedPrefix;

    /// <summary>"12 files, 85 KiB, ~22K tokens", or what is missing.</summary>
    [ObservableProperty]
    private string summary = EmptyMessage;

    /// <summary>True while the lines are being checked (or wait for the pause after typing).</summary>
    [ObservableProperty]
    private bool isValidating;

    /// <summary>At least one line must be corrected before a report is made.</summary>
    [ObservableProperty]
    private bool hasErrors;

    public bool IsFullMode
    {
        get => Mode == CollectionMode.Full;
        set
        {
            if (value)
            {
                Mode = CollectionMode.Full;
            }
        }
    }

    public bool IsSignaturesMode
    {
        get => Mode == CollectionMode.Signatures;
        set
        {
            if (value)
            {
                Mode = CollectionMode.Signatures;
            }
        }
    }

    /// <summary>The lines that name something, checked.</summary>
    public BulkObservableCollection<QuickReportLineItem> Lines { get; } = [];

    /// <summary>"Same as the main window", "No prefix", then every prefix preset.</summary>
    public ObservableCollection<QuickReportPrefixChoice> PrefixChoices { get; } = [];

    /// <summary>The scan root the paths start from.</summary>
    public string ScanRoot => _session.ScanRoot;

    /// <summary>The window opens: the stored list the first time, then the lines are checked.</summary>
    public void Open()
    {
        if (!_isLoaded)
        {
            Load();
        }

        IsOpen = true;
        OnPropertyChanged(nameof(ScanRoot));
        UpdatePrefixChoices();
        ScheduleValidation(TimeSpan.Zero);
    }

    /// <summary>The window closes: the list is kept, the checks stop.</summary>
    public void Close()
    {
        IsOpen = false;
        _delayTimer?.Dispose();
        _delayTimer = null;
        _validationCancellation?.Cancel();
        Save();
    }

    /// <summary>Stores the list and the options (also when the application closes with the window open).</summary>
    public void Save()
    {
        if (!_isLoaded)
        {
            return;
        }

        try
        {
            _store.SaveQuickReport(new QuickReportState
            {
                Text = Text,
                Mode = Mode,
                ApplyPresetFilters = ApplyPresetFilters,
                Prefix = SelectedPrefix?.Key ?? QuickReportState.SameAsMainWindowPrefix
            });
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _session.StatusText = $"The quick report list could not be saved: {exception.Message}";
            _logger.LogWarning(exception, "The quick report list could not be saved.");
        }
    }

    /// <summary>
    /// The check of the current lines and options: the last one if nothing changed since,
    /// otherwise a new one, waited for. Null without a scan root, a preset or an inventory.
    /// </summary>
    public async Task<QuickReportResult?> GetUpToDateResultAsync(CancellationToken cancellationToken)
    {
        // A check may be replaced by a newer one while it is awaited (the plan changed): then
        // the newer one is awaited, until the result matches the latest change. Only a running
        // check is awaited: a finished one has published its result already (awaiting it
        // again would complete at once and loop for ever on the UI thread).
        while (_resultVersion != _requestedVersion || _delayTimer is not null || _validation is { IsCompleted: false })
        {
            _delayTimer?.Dispose();
            _delayTimer = null;
            // The check of the current version may be running already.
            var validation = _validation is { IsCompleted: false } && _validationVersion == _requestedVersion ? _validation : StartValidation();
            await validation.WaitAsync(cancellationToken);
        }

        return _result;
    }

    public void Dispose()
    {
        if (_isDisposed)
        {
            return;
        }

        _isDisposed = true;
        _delayTimer?.Dispose();
        _validationCancellation?.Cancel();
    }

    /// <summary>The Markdown report in the outputs folder (Ctrl+Enter in the window).</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task CreateReport()
    {
        return ExportAsync(ExportKind.Report);
    }

    /// <summary>The text of the report on the clipboard.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task CopyToClipboard()
    {
        return ExportAsync(ExportKind.Clipboard);
    }

    /// <summary>The listed files (Full and Signatures) in a ZIP archive.</summary>
    [RelayCommand(CanExecute = nameof(CanExport))]
    private Task ExportArchive()
    {
        return ExportAsync(ExportKind.Archive);
    }

    private bool CanExport()
    {
        return !_export.IsGeneratingReport && _result is { HasItems: true, HasErrors: false };
    }

    private Task ExportAsync(ExportKind kind)
    {
        Save();
        return _export.ExportAsync(kind, PrepareRequestAsync);
    }

    /// <summary>The request of the current lines; null (with the reason in the export status) when a report cannot be made.</summary>
    private async Task<ReportGenerationRequest?> PrepareRequestAsync(CancellationToken cancellationToken)
    {
        // The .gitignore rules decide which files of a folder pass the filters.
        await _gitIgnore.WaitUntilLoadedAsync(cancellationToken);
        var result = await GetUpToDateResultAsync(cancellationToken);
        if (result is null)
        {
            _export.GenerationStatus = Summary;
            return null;
        }

        if (result.HasErrors)
        {
            _export.GenerationStatus = "Quick report: correct or remove the lines marked ✗ first.";
            return null;
        }

        if (!result.HasItems)
        {
            _export.GenerationStatus = "Quick report: no file or folder is listed.";
            return null;
        }

        var (prefixName, prefixContent) = ResolvePrefix();
        var options = _session.ActivePreset.ScanOptions;
        return new ReportGenerationRequest(
            _session.ScanRoot,
            ReportName,
            prefixName,
            prefixContent,
            options.RedactRootPath,
            options.IncludeFileMetadataBlocks,
            result.Plan,
            options.MaxFileSizeBytes,
            options.FollowReparsePoints,
            options.LegacyTextCodePage,
            _settings.Current.CreateManifest)
        {
            Signatures = new SignatureOptions(options.SignaturesIncludePrivateMembers)
        };
    }

    /// <summary>The name and text of the chosen prefix; a deleted prefix preset counts as none.</summary>
    private (string Name, string Content) ResolvePrefix()
    {
        var key = SelectedPrefix?.Key ?? QuickReportState.SameAsMainWindowPrefix;
        if (key == QuickReportState.SameAsMainWindowPrefix)
        {
            // As in the main window's report, including changes not saved yet.
            return (_prefixPresets.SelectedName, _prefixPresets.Content);
        }

        if (Guid.TryParse(key, out var id))
        {
            if (id == _prefixPresets.SelectedId)
            {
                return (_prefixPresets.SelectedName, _prefixPresets.Content);
            }

            if (_prefixRepository.Get(id) is { } preset)
            {
                return (preset.Name, preset.Content);
            }
        }

        return ("No prefix", string.Empty);
    }

    partial void OnTextChanged(string value)
    {
        ScheduleValidation(Delay);
    }

    partial void OnModeChanged(CollectionMode value)
    {
        ScheduleValidation(TimeSpan.Zero);
    }

    partial void OnApplyPresetFiltersChanged(bool value)
    {
        ScheduleValidation(TimeSpan.Zero);
    }

    private void Load()
    {
        _isLoaded = true;
        QuickReportState state;
        try
        {
            state = _store.LoadQuickReport();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The quick report list could not be read.");
            state = QuickReportState.Default;
        }

        // The window is not open yet: no check each, it checks once when it opens.
        Text = state.Text;
        Mode = state.Mode;
        ApplyPresetFilters = state.ApplyPresetFilters;
        UpdatePrefixChoices(state.Prefix);
    }

    private void ScheduleValidation(TimeSpan delay)
    {
        if (!IsOpen || _isDisposed)
        {
            return;
        }

        var version = ++_requestedVersion;
        IsValidating = true;
        _delayTimer?.Dispose();
        _delayTimer = null;
        if (delay <= TimeSpan.Zero)
        {
            StartValidation();
            return;
        }

        _delayTimer = new Timer(_ => _dispatcher.Post(() =>
        {
            if (version == _requestedVersion && !_isDisposed && IsOpen)
            {
                _delayTimer?.Dispose();
                _delayTimer = null;
                StartValidation();
            }
        }), null, delay, Timeout.InfiniteTimeSpan);
    }

    /// <summary>Checks the lines on a worker thread with a copy of everything they depend on; the latest check wins.</summary>
    private Task<QuickReportResult?> StartValidation()
    {
        // Only cancelled, not disposed: the check on the worker thread may still be looking at its token.
        _validationCancellation?.Cancel();
        var cancellation = new CancellationTokenSource();
        _validationCancellation = cancellation;
        var version = _requestedVersion;
        IsValidating = true;

        if (!_session.HasScanRoot || !_session.HasActivePreset || !_inventory.TryGetCurrentSnapshot(out var snapshot))
        {
            var message = !_session.HasScanRoot ? "Choose a scan root first." : "The inventory of the scan root is not ready yet.";
            Publish(version, null, message);
            return Task.FromResult<QuickReportResult?>(null);
        }

        var preset = _session.ActivePreset;
        var textToCheck = Text;
        var root = _session.ScanRoot;
        var excluded = _session.ExcludedDirectories.ToList();
        var options = new QuickReportOptions(
            Mode,
            ApplyPresetFilters,
            preset.ScanOptions.Clone(),
            preset.ExtensionRules.ToList(),
            _session.GitIgnoreFilter,
            _contentProbe);
        var work = StartWork(() => _planner.Build(textToCheck, root, snapshot, excluded, options, cancellation.Token), cancellation.Token);
        // Known before FinishValidationAsync runs: when the work is done already, it finishes
        // (and publishes) right here, before the line below.
        _validationVersion = version;
        var validation = FinishValidationAsync(work, version, cancellation.Token);
        // A check that finished at once has published its result and is not "running".
        _validation = validation.IsCompleted ? null : validation;
        return validation;
    }

    private async Task<QuickReportResult?> FinishValidationAsync(Task<QuickReportResult> work, int version, CancellationToken cancellationToken)
    {
        QuickReportResult result;
        try
        {
            result = await work;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // A newer check replaced this one and publishes its own result; or the window
            // closed: then nothing runs any more, and an export waiting for the lines starts
            // a new check. A newer check of the same version (started by the export or the
            // pause timer) is left alone: it has its own cancellation.
            if (_validationCancellation is null || _validationCancellation.Token == cancellationToken)
            {
                _validation = null;
            }

            return null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The quick report lines could not be checked.");
            Publish(version, null, $"The lines could not be checked: {exception.Message}");
            return null;
        }
        catch (Exception exception)
        {
            // The check runs without anyone awaiting it while the user types: never let it fail silently.
            _logger.LogError(exception, "Unexpected failure while checking the quick report lines.");
            Publish(version, null, $"The lines could not be checked: {exception.Message}");
            return null;
        }

        Publish(version, result, null);
        return result;
    }

    private void Publish(int version, QuickReportResult? result, string? message)
    {
        if (version != _requestedVersion)
        {
            return;
        }

        _validation = null;
        _result = result;
        _resultVersion = version;
        IsValidating = false;
        HasErrors = result?.HasErrors ?? false;
        Lines.ReplaceAll(result?.Lines.Select(Describe) ?? []);
        Summary = message ?? Summarize(result!);
        NotifyExportCommands();
    }

    private static string Summarize(QuickReportResult result)
    {
        if (result.Lines.Count == 0)
        {
            return EmptyMessage;
        }

        var plan = result.Plan;
        var files = plan.FullCount + plan.SignaturesCount + plan.ListedCount;
        var summary = $"{DisplayFormat.Files(files)}, ~{DisplayFormat.Size(plan.EstimatedBytes)}, {DisplayFormat.Tokens(ReportFormat.EstimateTokens(plan.EstimatedBytes))}";
        var errors = result.Lines.Count(line => line.IsError);
        return errors switch
        {
            0 => summary,
            1 => $"{summary}. 1 line needs a correction.",
            _ => $"{summary}. {errors} lines need a correction."
        };
    }

    private static QuickReportLineItem Describe(QuickReportLine line)
    {
        var path = line.RelativePath is { Length: 0 } ? "(scan root)" : line.RelativePath ?? line.Text;
        return line.Status switch
        {
            QuickReportLineStatus.File when line.Mode == CollectionMode.Excluded =>
                new(line.LineNumber, path, $"file, left out: {line.Reason}", QuickReportLineSeverity.Warning),
            QuickReportLineStatus.File when line.Reason is not null && line.Mode == CollectionMode.Listed =>
                new(line.LineNumber, path, $"file, {DisplayFormat.Size(line.IncludedBytes)}, listed without content: {line.Reason}", QuickReportLineSeverity.Warning),
            QuickReportLineStatus.File =>
                new(line.LineNumber, path, $"file, {DisplayFormat.Size(line.IncludedBytes)}", QuickReportLineSeverity.Ok),
            QuickReportLineStatus.Folder when line.IncludedFiles == 0 =>
                new(line.LineNumber, path, line.LeftOutFiles == 0 ? "folder, no files" : $"folder, no files ({line.LeftOutFiles} left out by the filters)", QuickReportLineSeverity.Warning),
            QuickReportLineStatus.Folder =>
                new(line.LineNumber, path, $"folder, {DisplayFormat.Files(line.IncludedFiles)}, {DisplayFormat.Size(line.IncludedBytes)}{(line.LeftOutFiles > 0 ? $" ({line.LeftOutFiles} left out by the filters)" : string.Empty)}", QuickReportLineSeverity.Ok),
            QuickReportLineStatus.Duplicate =>
                new(line.LineNumber, path, $"repeats line {line.DuplicateOfLine}", QuickReportLineSeverity.Warning),
            QuickReportLineStatus.NotFound =>
                new(line.LineNumber, path, "not found", QuickReportLineSeverity.Error),
            QuickReportLineStatus.OutsideRoot =>
                new(line.LineNumber, path, "outside the scan root", QuickReportLineSeverity.Error),
            QuickReportLineStatus.ProgramFolder =>
                new(line.LineNumber, path, "a folder of Files Collector itself", QuickReportLineSeverity.Error),
            _ =>
                new(line.LineNumber, path, "not a path (wildcards are not supported)", QuickReportLineSeverity.Error)
        };
    }

    private void NotifyExportCommands()
    {
        CreateReportCommand.NotifyCanExecuteChanged();
        CopyToClipboardCommand.NotifyCanExecuteChanged();
        ExportArchiveCommand.NotifyCanExecuteChanged();
    }

    private void OnPrefixPresetsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        UpdatePrefixChoices();
    }

    /// <summary>The prefix list as it is now; the choice stays, or falls back to the main window's when its preset is gone.</summary>
    private void UpdatePrefixChoices(string? key = null)
    {
        if (_isUpdatingPrefixChoices)
        {
            return;
        }

        _isUpdatingPrefixChoices = true;
        try
        {
            key ??= SelectedPrefix?.Key ?? QuickReportState.SameAsMainWindowPrefix;
            PrefixChoices.Clear();
            PrefixChoices.Add(new QuickReportPrefixChoice(QuickReportState.SameAsMainWindowPrefix, $"Same as the main window ({_prefixPresets.SelectedName})"));
            PrefixChoices.Add(new QuickReportPrefixChoice(QuickReportState.NoPrefix, "No prefix"));
            foreach (var preset in _prefixPresets.Items)
            {
                PrefixChoices.Add(new QuickReportPrefixChoice(preset.Id.ToString(), preset.Name));
            }

            SelectedPrefix = PrefixChoices.FirstOrDefault(choice => string.Equals(choice.Key, key, StringComparison.OrdinalIgnoreCase)) ?? PrefixChoices[0];
        }
        finally
        {
            _isUpdatingPrefixChoices = false;
        }
    }
}
