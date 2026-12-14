using System.Diagnostics.CodeAnalysis;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Reporting;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure.Inventory;
using Microsoft.Extensions.Logging;

namespace FilesCollector.App;

public sealed partial class MainWindowViewModel : ObservableObject
{
    private readonly IAppPaths _appPaths;
    private readonly IScanRootProvider _scanRootProvider;
    private readonly IFileSystem _fileSystem;
    private readonly IFileInventoryStore _inventoryStore;
    private readonly CollectionPlanner _collectionPlanner;
    private readonly IReportWriter _reportWriter;
    private readonly IPresetRepository _presetRepository;
    private readonly IAppSessionStore _appSessionStore;
    private readonly ILogger<MainWindowViewModel> _logger;
    private readonly RuleSet _ruleSet = new();
    private Preset _activePreset = null!;
    private PresetState _savedPresetState = null!;
    private string? _excludedDirectoryPath;
    private bool _suppressPresetSelection;
    private bool _suppressPrefixPresetState;
    private bool _suppressFilterChanges;
    private CollectionPlan? _currentPlan;
    private GitIgnoreFilter? _gitIgnoreFilter;
    private FileInventorySnapshot? _inventorySnapshot;
    private CancellationTokenSource? _inventoryRefreshCancellation;
    private int _inventoryRefreshGeneration;
    private CancellationTokenSource? _contentProbeCancellation;
    private Dictionary<string, CollectionPlanItem> _planItemsByPath = new(StringComparer.OrdinalIgnoreCase);
    private readonly IFileContentProbe _contentProbe;
    private readonly InventoryMonitor _inventoryMonitor;
    private int _rootGeneration;
    private bool _hasInventoryRefreshStartedForRoot;
    private bool _isShutDown;
    private Timer? _searchDebounceTimer;
    private Timer? _filterDebounceTimer;
    private readonly SynchronizationContext _uiContext;

    public MainWindowViewModel(
        IAppPaths appPaths,
        IScanRootProvider scanRootProvider,
        IFileSystem fileSystem,
        IFileInventoryStore inventoryStore,
        CollectionPlanner collectionPlanner,
        IReportWriter reportWriter,
        IPresetRepository presetRepository,
        IAppSessionStore appSessionStore,
        PrefixPresetsViewModel prefixPresets,
        IFileContentProbe contentProbe,
        ILogger<MainWindowViewModel> logger)
    {
        _contentProbe = contentProbe;
        _uiContext = SynchronizationContext.Current ?? new SynchronizationContext();
        _logger = logger;
        _appPaths = appPaths;
        _scanRootProvider = scanRootProvider;
        _fileSystem = fileSystem;
        _inventoryStore = inventoryStore;
        _collectionPlanner = collectionPlanner;
        _reportWriter = reportWriter;
        _presetRepository = presetRepository;
        _appSessionStore = appSessionStore;
        PrefixPresets = prefixPresets;
        PrefixPresets.StateChanged += OnPrefixPresetStateChanged;
        _inventoryMonitor = new InventoryMonitor(logger);
        _inventoryMonitor.RefreshRequested += OnAutomaticInventoryRefreshRequested;
        ScanRoot = string.Empty;
        StatusText = "Ready.";
        LoadPresetList();
        var lastPreset = _appSessionStore.GetLastPresetId() is { } lastPresetId
            ? _presetRepository.Get(lastPresetId)
            : null;
        ActivatePreset(lastPreset ?? GetDefaultPreset());
        var startupRoot = !string.IsNullOrWhiteSpace(_activePreset.ScanRootPath) && Directory.Exists(_activePreset.ScanRootPath)
            ? _activePreset.ScanRootPath
            : _scanRootProvider.GetDefaultRoot();
        SetRoot(startupRoot);
        LoadReportHistory();
        ResetPresetDirtyState();
    }

    public ObservableCollection<FileTreeNode> RootNodes { get; } = [];

    public PrefixPresetsViewModel PrefixPresets { get; }

    public ObservableCollection<PresetListItem> PresetItems { get; } = [];

    public ObservableCollection<ExtensionRuleItem> ExtensionRuleItems { get; } = [];

    public IReadOnlyList<CollectionMode> CollectionModes { get; } = Enum.GetValues<CollectionMode>();

    public string ApplicationVersion => typeof(MainWindowViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public string ApplicationDirectory => _appPaths.ApplicationDirectory;

    public string StorageMode => _appPaths.IsPortableMode ? "Portable" : "Local application data";

    public int RuleCount => _ruleSet.Rules.Count;

    [ObservableProperty]
    private string scanRoot;

    [ObservableProperty]
    private string searchText = string.Empty;

    [ObservableProperty]
    private bool showFiles = true;

    [ObservableProperty]
    private bool showFolders = true;

    [ObservableProperty]
    private bool showLocalRulesOnly;

    [ObservableProperty]
    private bool showExcludedOnly;

    [ObservableProperty]
    private string selectedNodeDetails = "Select a file or folder to view details.";

    [ObservableProperty]
    private string statusText;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ApplySelectedModeCommand))]
    [NotifyCanExecuteChangedFor(nameof(ResetLocalRuleCommand))]
    private FileTreeNode? selectedNode;

    [ObservableProperty]
    private CollectionMode selectedMode = CollectionMode.Full;

    [ObservableProperty]
    private Guid selectedPresetId;

    [ObservableProperty]
    private string activePresetName = string.Empty;

    [ObservableProperty]
    private bool isPresetDirty;

    [ObservableProperty]
    private string planSummary = "Plan not calculated.";

    [ObservableProperty]
    private int planFullCount;

    [ObservableProperty]
    private int planSignaturesCount;

    [ObservableProperty]
    private int planListedCount;

    [ObservableProperty]
    private int planExcludedCount;

    [ObservableProperty]
    private string planTotalText = string.Empty;

    [ObservableProperty]
    private bool isPlanLargeReport;

    [ObservableProperty]
    private string excludedByPatternsText = string.Empty;

    [ObservableProperty]
    private string notIncludedByPatternsText = string.Empty;

    [ObservableProperty]
    private bool isToastVisible;

    [ObservableProperty]
    private string toastText = string.Empty;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RefreshInventoryCommand))]
    private bool isRefreshingInventory;

    [ObservableProperty]
    private string inventoryStatus = "Inventory is not loaded.";

    /// <summary>True while the inventory cache of the scan root is being read in the background.</summary>
    [ObservableProperty]
    private bool isLoadingInventoryCache;

    [ObservableProperty]
    private int inventoryRefreshMinutes;

    [ObservableProperty]
    private string previewText = "Refresh the plan to preview the report structure.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(GenerateReportCommand))]
    private bool isGeneratingReport;

    [ObservableProperty]
    private string generationStatus = "No report has been created.";

    [ObservableProperty]
    private string? lastOutputPath;

    [ObservableProperty]
    private bool includeAllExtensions = true;

    [ObservableProperty]
    private bool includeHidden;

    [ObservableProperty]
    private bool includeSystem;

    [ObservableProperty]
    private bool followReparsePoints;

    [ObservableProperty]
    private string includePatternsText = string.Empty;

    [ObservableProperty]
    private string excludePatternsText = string.Empty;

    [ObservableProperty]
    private int maxFileSizeKiB = 5120;

    [ObservableProperty]
    private CollectionMode binaryFileMode = CollectionMode.Listed;

    /// <summary>Mode of files without a path or extension rule (the preset's default mode).</summary>
    [ObservableProperty]
    private CollectionMode defaultMode = CollectionMode.Full;

    [ObservableProperty]
    private bool redactRootPath;

    [ObservableProperty]
    private bool includeFileMetadataBlocks = true;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(ClearGitIgnoreCommand))]
    private string gitIgnorePath = string.Empty;

    [ObservableProperty]
    private string gitIgnoreStatus = "No .gitignore file is selected.";

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(RenamePresetCommand))]
    [NotifyCanExecuteChangedFor(nameof(DeletePresetCommand))]
    private bool isDefaultPreset;

    [RelayCommand]
    private void ShowAbout()
    {
        AboutRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void RequestRootChange()
    {
        RootChangeRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// F5 / "Refresh tree": reads the tree again. The inventory is not walked again: the
    /// watcher keeps it up to date, and "Refresh inventory" walks the disk on request.
    /// </summary>
    [RelayCommand]
    private void Reload()
    {
        if (!string.IsNullOrWhiteSpace(ScanRoot))
        {
            SetRoot(ScanRoot);
        }
    }

    [RelayCommand]
    private void RefreshPlan()
    {
        UpdatePlan();
    }

    [RelayCommand]
    private void SelectGitIgnore()
    {
        var initialDirectory = !string.IsNullOrWhiteSpace(GitIgnorePath) && File.Exists(GitIgnorePath)
            ? Path.GetDirectoryName(Path.GetFullPath(GitIgnorePath))
            : ScanRoot;
        var request = new GitIgnoreSelectionRequestEventArgs(initialDirectory ?? string.Empty);
        GitIgnoreSelectionRequested?.Invoke(this, request);
        if (!request.IsAccepted || string.IsNullOrWhiteSpace(request.FilePath))
        {
            return;
        }

        var selectedPath = Path.GetFullPath(request.FilePath);
        if (string.Equals(GitIgnorePath, selectedPath, StringComparison.OrdinalIgnoreCase))
        {
            // The same file was chosen again: reload it so that edits made outside the
            // application are picked up.
            ReloadGitIgnoreFilter();
            RebuildTree();
            UpdatePlan();
            StatusText = $".gitignore rules reloaded: {selectedPath}";
            return;
        }

        GitIgnorePath = selectedPath;
    }

    [RelayCommand(CanExecute = nameof(CanClearGitIgnore))]
    private void ClearGitIgnore()
    {
        GitIgnorePath = string.Empty;
    }

    [RelayCommand(CanExecute = nameof(CanRefreshInventory), IncludeCancelCommand = true)]
    private Task RefreshInventory(CancellationToken cancellationToken)
    {
        return RefreshInventoryCoreAsync(cancellationToken);
    }

    /// <summary>
    /// Starts an inventory refresh that replaces any refresh still running. Used by the
    /// scan root change and the inventory monitor (file system changes, periodic refresh);
    /// the command above is the manual entry point.
    /// </summary>
    private void StartInventoryRefresh()
    {
        _ = RefreshInventoryCoreAsync(CancellationToken.None);
    }

    private void OnAutomaticInventoryRefreshRequested(object? sender, InventoryRefreshRequestedEventArgs e)
    {
        // Raised on a timer thread.
        _uiContext.Post(_ =>
        {
            if (!_isShutDown && !IsRefreshingInventory && !IsLoadingInventoryCache)
            {
                StartInventoryRefresh();
            }
        }, null);
    }

    /// <remarks>
    /// Every run gets a generation number and its own cancellation source (captured in a
    /// local, never read back from the field). Only the latest generation may publish its
    /// snapshot, progress or status and clear <see cref="IsRefreshingInventory"/>; a run
    /// that was replaced finishes silently.
    /// </remarks>
    private async Task RefreshInventoryCoreAsync(CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(ScanRoot) || !Directory.Exists(ScanRoot))
        {
            InventoryStatus = "Inventory cannot be refreshed because the scan root is unavailable.";
            return;
        }

        if (IsApplicationDirectory(ScanRoot))
        {
            InventoryStatus = "Inventory is unavailable: the application directory cannot be scanned.";
            return;
        }

        _inventoryRefreshCancellation?.Cancel();
        var cancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        _inventoryRefreshCancellation = cancellation;
        var generation = ++_inventoryRefreshGeneration;
        var token = cancellation.Token;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        _hasInventoryRefreshStartedForRoot = true;
        _inventoryMonitor.NotifyRefreshStarted();
        IsRefreshingInventory = true;
        InventoryStatus = "Refreshing inventory...";
        var rootPath = ScanRoot;
        var excludedDirectoryPath = _excludedDirectoryPath;
        var followReparsePoints = _activePreset.ScanOptions.FollowReparsePoints;
        var progress = new Progress<InventoryRefreshProgress>(value =>
        {
            if (generation == _inventoryRefreshGeneration)
            {
                InventoryStatus = $"Inventory: {value.DiscoveredFiles} files, {value.DiscoveredDirectories} folders";
            }
        });

        try
        {
            var snapshot = await Task.Run(
                () => _inventoryStore.Refresh(rootPath, excludedDirectoryPath, followReparsePoints, progress, token),
                token);
            if (generation == _inventoryRefreshGeneration && string.Equals(ScanRoot, rootPath, StringComparison.OrdinalIgnoreCase))
            {
                _inventorySnapshot = snapshot;
                InventoryStatus = $"Inventory updated: {snapshot.Files.Count} files";
                UpdatePlan();
            }
        }
        catch (OperationCanceledException)
        {
            if (generation == _inventoryRefreshGeneration)
            {
                InventoryStatus = "Inventory refresh canceled.";
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            if (generation == _inventoryRefreshGeneration)
            {
                InventoryStatus = $"Inventory refresh failed: {exception.Message}";
            }

            _logger.LogWarning(exception, "Inventory refresh failed for {RootPath}.", rootPath);
        }
        catch (Exception exception)
        {
            if (generation == _inventoryRefreshGeneration)
            {
                InventoryStatus = $"Inventory refresh failed unexpectedly: {exception.Message}";
            }

            _logger.LogError(exception, "Unexpected inventory refresh failure for {RootPath}.", rootPath);
        }
        finally
        {
            if (generation == _inventoryRefreshGeneration)
            {
                IsRefreshingInventory = false;
                _inventoryRefreshCancellation = null;
                _inventoryMonitor.NotifyRefreshCompleted(stopwatch.Elapsed);
            }

            cancellation.Dispose();
        }
    }

    [RelayCommand(CanExecute = nameof(CanGenerateReport), IncludeCancelCommand = true)]
    private async Task GenerateReport(CancellationToken cancellationToken)
    {
        UpdatePlan();
        if (_currentPlan is null)
        {
            GenerationStatus = "The report plan is not available.";
            return;
        }

        if (!IsSnapshotForCurrentRoot(_inventorySnapshot))
        {
            // Defensive: the plan must describe the root written into the report.
            GenerationStatus = "The report plan does not match the current scan root. Refresh the inventory.";
            return;
        }

        IsGeneratingReport = true;
        GenerationStatus = "Preparing report generation...";
        var progress = new Progress<ReportGenerationProgress>(value =>
        {
            GenerationStatus = $"Processing {value.CompletedFiles}/{value.TotalFiles}: {value.CurrentPath}";
        });
        var request = new ReportGenerationRequest(
            ScanRoot,
            ActivePresetName,
            PrefixPresets.SelectedName,
            PrefixPresets.Content,
            _activePreset.ScanOptions.RedactRootPath,
            _activePreset.ScanOptions.IncludeFileMetadataBlocks,
            _currentPlan);

        try
        {
            var result = await Task.Run(() => _reportWriter.Write(request, progress, cancellationToken), cancellationToken);
            LastOutputPath = result.ReportPath;
            GenerationStatus = $"Report created: {Path.GetFileName(result.ReportPath)}";
            LoadReportHistory();
            ShowToast($"Report created: {Path.GetFileName(result.ReportPath)}");
        }
        catch (OperationCanceledException)
        {
            GenerationStatus = "Report generation canceled.";
        }
        catch (IOException exception)
        {
            GenerationStatus = $"Report generation failed: {exception.Message}";
            _logger.LogWarning(exception, "Report generation failed for preset {PresetName}.", ActivePresetName);
        }
        catch (UnauthorizedAccessException exception)
        {
            GenerationStatus = $"Report generation failed: {exception.Message}";
            _logger.LogWarning(exception, "Report generation was denied access for preset {PresetName}.", ActivePresetName);
        }
        catch (Exception exception)
        {
            GenerationStatus = $"Report generation failed unexpectedly: {exception.Message}";
            _logger.LogError(exception, "Unexpected report generation failure for preset {PresetName}.", ActivePresetName);
        }
        finally
        {
            IsGeneratingReport = false;
        }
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
            StatusText = $"The report no longer exists: {LastOutputPath}";
            OpenOutputCommand.NotifyCanExecuteChanged();
            LoadReportHistory();
            return;
        }

        OutputOpenRequested?.Invoke(this, LastOutputPath);
    }

    [RelayCommand]
    private void OpenOutputs()
    {
        Directory.CreateDirectory(_appPaths.OutputsDirectory);
        OutputOpenRequested?.Invoke(this, _appPaths.OutputsDirectory);
    }

    [RelayCommand(CanExecute = nameof(CanApplyRule))]
    private void ApplySelectedMode()
    {
        ApplyMode(SelectedMode);
    }

    [RelayCommand(CanExecute = nameof(CanResetLocalRule))]
    private void ResetLocalRule()
    {
        if (SelectedNode is null)
        {
            return;
        }

        var removed = _ruleSet.RemoveRule(SelectedNode.RelativePath, GetRuleKind(SelectedNode));
        if (!removed)
        {
            StatusText = "The selected item has no local rule.";
            return;
        }

        RefreshRulePresentation();
        OnPropertyChanged(nameof(RuleCount));
        ResetLocalRuleCommand.NotifyCanExecuteChanged();
        UpdateDirtyState();
        UpdatePlan();
        StatusText = $"Local rule reset: {SelectedNode.DisplayName}";
    }

    [RelayCommand]
    private void NewPreset()
    {
        if (!ConfirmLeavingActivePreset())
        {
            return;
        }

        var name = RequestPresetName("New preset", "Preset name:", string.Empty);
        if (name is null)
        {
            return;
        }

        var validationError = ValidatePresetName(name, null);
        if (validationError is not null)
        {
            StatusText = validationError;
            return;
        }

        var now = DateTimeOffset.Now;
        var preset = new Preset
        {
            Id = Guid.NewGuid(),
            Name = name.Trim(),
            CreatedAt = now,
            UpdatedAt = now,
            GlobalMode = CollectionMode.Full,
            ExtensionRules = [],
            PathRules = [],
            ScanOptions = new ScanOptions(),
            ScanRootPath = ScanRoot,
            PrefixPresetId = PrefixPresets.SelectedId
        };
        _presetRepository.Save(preset);
        LoadPresetList();
        ActivatePreset(_presetRepository.Get(preset.Id) ?? preset);
        RefreshRulePresentation();
        StatusText = $"Preset created: {preset.Name}";
    }

    [RelayCommand]
    private void SavePreset()
    {
        SaveCurrentPreset();
    }

    [RelayCommand]
    private void SavePresetAs()
    {
        var name = RequestPresetName("Save preset as", "New preset name:", ActivePresetName);
        if (name is null)
        {
            return;
        }

        var validationError = ValidatePresetName(name, null);
        if (validationError is not null)
        {
            StatusText = validationError;
            return;
        }

        var now = DateTimeOffset.Now;
        var preset = CreateCurrentPreset(Guid.NewGuid(), name.Trim(), now, now);
        _presetRepository.Save(preset);
        LoadPresetList();
        ActivatePreset(_presetRepository.Get(preset.Id) ?? preset);
        StatusText = $"Preset saved as: {preset.Name}";
    }

    [RelayCommand(CanExecute = nameof(CanRenamePreset))]
    private void RenamePreset()
    {
        var name = RequestPresetName("Rename preset", "Preset name:", ActivePresetName);
        if (name is null)
        {
            return;
        }

        var validationError = ValidatePresetName(name, _activePreset.Id);
        if (validationError is not null)
        {
            StatusText = validationError;
            return;
        }

        RenameActivePreset(name.Trim());
    }

    /// <summary>
    /// Renames the stored preset only. Unsaved changes of the working copy stay unsaved
    /// (the name is not part of the dirty state), so a rename never saves them implicitly.
    /// </summary>
    private void RenameActivePreset(string newName)
    {
        try
        {
            var stored = _presetRepository.Get(_activePreset.Id);
            if (stored is null)
            {
                StatusText = "The preset is no longer available and cannot be renamed.";
                return;
            }

            stored.Name = newName;
            _presetRepository.Save(stored);
            _activePreset.Name = newName;
            ActivePresetName = newName;
            _suppressPresetSelection = true;
            try
            {
                LoadPresetList();
                SelectedPresetId = _activePreset.Id;
            }
            finally
            {
                _suppressPresetSelection = false;
            }

            OnPropertyChanged(nameof(SelectedPresetId));
            UpdatePreview();
            StatusText = IsPresetDirty
                ? $"Preset renamed: {newName}. Other changes are still unsaved."
                : $"Preset renamed: {newName}";
        }
        catch (ArgumentException exception)
        {
            StatusText = exception.Message;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Preset rename failed: {exception.Message}";
            _logger.LogWarning(exception, "Preset rename failed.");
        }
    }

    [RelayCommand(CanExecute = nameof(CanDeletePreset))]
    private void DeletePreset()
    {
        var request = new UnsavedChangesRequestEventArgs(ActivePresetName);
        DeletePresetRequested?.Invoke(this, request);
        if (request.Decision != UnsavedChangesDecision.Discard)
        {
            return;
        }

        if (!ConfirmPrefixSwitch(_presetRepository.Get(PresetDefaults.DefaultPresetId)?.PrefixPresetId))
        {
            return;
        }

        if (_presetRepository.Delete(_activePreset.Id))
        {
            LoadPresetList();
            ActivatePreset(GetDefaultPreset());
            RefreshRulePresentation();
            StatusText = "Preset deleted.";
        }
    }

    [RelayCommand]
    private void DiscardPresetChanges()
    {
        var saved = _presetRepository.Get(_activePreset.Id) ?? GetDefaultPreset();
        if (!ConfirmPrefixSwitch(saved.PrefixPresetId))
        {
            return;
        }

        ActivatePreset(saved);
        RefreshRulePresentation();
        StatusText = "Unsaved preset changes discarded.";
    }

    [RelayCommand]
    private void ExportPreset()
    {
        var suggestedFileName = $"{SanitizeFileName(ActivePresetName)}.preset.json";
        var request = new PresetExportRequestEventArgs(suggestedFileName);
        PresetExportRequested?.Invoke(this, request);
        if (!request.IsAccepted || string.IsNullOrWhiteSpace(request.FilePath))
        {
            return;
        }

        try
        {
            // The export describes what the user sees, including unsaved changes: path
            // rules live in the rule set and the prefix in its own view model, so the
            // preset is assembled from the current state rather than from _activePreset.
            var current = CreateCurrentPreset(_activePreset.Id, ActivePresetName, _activePreset.CreatedAt, _activePreset.UpdatedAt);
            File.WriteAllText(request.FilePath, PresetExportData.FromPreset(current).Serialize(), new System.Text.UTF8Encoding(false));
            StatusText = $"Preset exported: {request.FilePath}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            StatusText = $"Preset export failed: {exception.Message}";
            _logger.LogWarning(exception, "Preset export failed for {FilePath}.", request.FilePath);
        }
    }

    [RelayCommand]
    private void ImportPreset()
    {
        var request = new PresetImportRequestEventArgs();
        PresetImportRequested?.Invoke(this, request);
        if (!request.IsAccepted || string.IsNullOrWhiteSpace(request.FilePath))
        {
            return;
        }

        PresetExportData data;
        try
        {
            var fileInfo = new FileInfo(request.FilePath);
            if (fileInfo.Length > MaxImportFileBytes)
            {
                ReportImportFailure(request.FilePath, $"The file is {FormatSize(fileInfo.Length)}; preset files larger than {FormatSize(MaxImportFileBytes)} are not accepted.");
                return;
            }

            data = PresetExportData.Deserialize(File.ReadAllText(request.FilePath));
        }
        catch (InvalidDataException exception)
        {
            // The message lists every problem with its JSON path (see PresetImportException).
            ReportImportFailure(request.FilePath, exception.Message);
            return;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            _logger.LogWarning(exception, "Preset import failed for {FilePath}.", request.FilePath);
            ReportImportFailure(request.FilePath, $"The file could not be read: {exception.Message}");
            return;
        }

        if (!ConfirmLeavingActivePreset() || !ConfirmPrefixSwitch(null))
        {
            return;
        }

        try
        {
            var preset = data.ToPreset(CreateUniqueImportedName(data.Name), ScanRoot);
            _presetRepository.Save(preset);
            LoadPresetList();
            ActivatePreset(_presetRepository.Get(preset.Id) ?? preset);
            RefreshRulePresentation();
            ResetPresetDirtyState();
            StatusText = $"Preset imported: {preset.Name}";
        }
        catch (ArgumentException exception)
        {
            ReportImportFailure(request.FilePath, exception.Message);
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The imported preset could not be saved.");
            ReportImportFailure(request.FilePath, $"The imported preset could not be saved: {exception.Message}");
        }
    }

    private void ReportImportFailure(string filePath, string details)
    {
        StatusText = $"Preset import failed: {Path.GetFileName(filePath)}";
        _logger.LogInformation("Preset import rejected for {FilePath}: {Details}", filePath, details);
        ErrorOccurred?.Invoke(this, new UserMessageEventArgs("Preset import failed", $"{filePath}{Environment.NewLine}{Environment.NewLine}{details}"));
    }

    /// <summary>
    /// Returns a valid, unused preset name. The imported name is sanitized first: a name
    /// that can never pass validation (for example one with "?" or "/") would otherwise
    /// make the numbering loop run forever.
    /// </summary>
    private string CreateUniqueImportedName(string baseName)
    {
        var trimmed = string.IsNullOrWhiteSpace(baseName) ? "Imported preset" : SanitizeFileName(baseName);
        if (trimmed.Length > PresetImportValidator.MaxNameLength)
        {
            trimmed = trimmed[..PresetImportValidator.MaxNameLength].TrimEnd();
        }

        if (ValidatePresetName(trimmed, null) is null)
        {
            return trimmed;
        }

        for (var index = 2; index <= 10_000; index++)
        {
            var candidate = $"{trimmed} ({index})";
            if (ValidatePresetName(candidate, null) is null)
            {
                return candidate;
            }
        }

        return $"{trimmed} ({Guid.NewGuid():N})";
    }

    private static string SanitizeFileName(string value)
    {
        var invalidCharacters = Path.GetInvalidFileNameChars();
        var sanitized = new string(value.Select(character => invalidCharacters.Contains(character) ? '_' : character).ToArray()).Trim();
        return string.IsNullOrWhiteSpace(sanitized) ? "preset" : sanitized;
    }

    public ObservableCollection<ReportHistoryItem> ReportHistory { get; } = [];

    private Timer? _toastTimer;

    private const long MaxImportFileBytes = 16L * 1024 * 1024;

    [RelayCommand]
    private void RefreshReportHistory()
    {
        LoadReportHistory();
    }

    [RelayCommand]
    private void OpenHistoryReport(ReportHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        if (!File.Exists(item.FilePath))
        {
            // The history is a snapshot of the outputs folder; the file may have been
            // deleted since. Drop the stale entry instead of failing to open it.
            ReportHistory.Remove(item);
            StatusText = $"The report no longer exists: {item.DisplayName}";
            OpenOutputCommand.NotifyCanExecuteChanged();
            return;
        }

        OutputOpenRequested?.Invoke(this, item.FilePath);
    }

    [RelayCommand]
    private void CopyHistoryReportPath(ReportHistoryItem? item)
    {
        if (item is null)
        {
            return;
        }

        try
        {
            System.Windows.Clipboard.SetText(item.FilePath);
            StatusText = $"Path copied: {item.FilePath}";
        }
        catch (Exception exception)
        {
            StatusText = $"Could not copy the path: {exception.Message}";
        }
    }

    private void LoadReportHistory()
    {
        ReportHistory.Clear();
        try
        {
            Directory.CreateDirectory(_appPaths.OutputsDirectory);
            foreach (var path in Directory.EnumerateFiles(_appPaths.OutputsDirectory, "*.md")
                         .OrderByDescending(File.GetLastWriteTime))
            {
                var info = new FileInfo(path);
                ReportHistory.Add(new ReportHistoryItem(
                    path,
                    Path.GetFileNameWithoutExtension(path),
                    $"{info.LastWriteTime:yyyy-MM-dd HH:mm} | {FormatSize(info.Length)}"));
            }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            _logger.LogWarning(exception, "The outputs directory could not be enumerated.");
        }
    }

    private void ShowToast(string message)
    {
        _toastTimer?.Dispose();
        ToastText = message;
        IsToastVisible = true;
        _toastTimer = new Timer(_ =>
        {
            _uiContext.Post(_ => IsToastVisible = false, null);
        }, null, TimeSpan.FromSeconds(6), Timeout.InfiniteTimeSpan);
    }

    public event EventHandler? AboutRequested;

    public event EventHandler? RootChangeRequested;

    public event EventHandler<PresetNameRequestEventArgs>? PresetNameRequested;

    public event EventHandler<UnsavedChangesRequestEventArgs>? UnsavedChangesRequested;

    public event EventHandler<UnsavedChangesRequestEventArgs>? DeletePresetRequested;

    public event EventHandler<string>? OutputOpenRequested;

    public event EventHandler<PresetExportRequestEventArgs>? PresetExportRequested;

    public event EventHandler<PresetImportRequestEventArgs>? PresetImportRequested;

    public event EventHandler<GitIgnoreSelectionRequestEventArgs>? GitIgnoreSelectionRequested;

    /// <summary>An error the user has to read (a dialog, not just the status bar).</summary>
    public event EventHandler<UserMessageEventArgs>? ErrorOccurred;

    public event EventHandler<ConfirmationRequestEventArgs>? ConfirmationRequested;

    /// <summary>
    /// Called before the main window closes. Asks about a running report and about
    /// unsaved preset and prefix changes; returns <c>false</c> when closing must be
    /// cancelled.
    /// </summary>
    public bool ConfirmShutdown()
    {
        if (IsGeneratingReport)
        {
            var request = new ConfirmationRequestEventArgs(
                "Report generation in progress",
                "A report is being generated. Cancel it and exit?");
            ConfirmationRequested?.Invoke(this, request);
            if (!request.IsConfirmed)
            {
                return false;
            }

            GenerateReportCancelCommand.Execute(null);
        }

        return ConfirmLeavingActivePreset() && PrefixPresets.ConfirmLeavingCurrent();
    }

    public void Shutdown()
    {
        _isShutDown = true;
        _rootGeneration++;
        _inventoryRefreshGeneration++;
        _inventoryRefreshCancellation?.Cancel();
        _inventoryRefreshCancellation = null;
        _contentProbeCancellation?.Cancel();
        _contentProbeCancellation = null;
        _inventoryMonitor.Dispose();
        _searchDebounceTimer?.Dispose();
        _filterDebounceTimer?.Dispose();
        _toastTimer?.Dispose();
    }

    /// <summary>
    /// Shows <paramref name="rootPath"/>. A new root loads its inventory cache in the
    /// background and then refreshes the inventory; the current root (F5, a preset with the
    /// same root) only reads the tree again, without walking the disk.
    /// </summary>
    public void SetRoot(string rootPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootPath);

        var normalizedRootPath = Path.GetFullPath(rootPath);
        if (!Directory.Exists(normalizedRootPath))
        {
            StatusText = "The selected scan root does not exist.";
            return;
        }

        if (IsCurrentRoot(normalizedRootPath) && !IsApplicationDirectory(normalizedRootPath))
        {
            ReloadCurrentRoot();
            return;
        }

        _rootGeneration++;
        _hasInventoryRefreshStartedForRoot = false;
        IsLoadingInventoryCache = false;
        ScanRoot = normalizedRootPath;
        if (_activePreset is not null)
        {
            UpdateDirtyState();
        }
        RootNodes.Clear();
        SelectedNode = null;
        // .gitignore patterns are resolved against the scan root, so the filter is
        // rebuilt whenever the root changes.
        ReloadGitIgnoreFilter();

        if (IsApplicationDirectory(normalizedRootPath))
        {
            // The application directory is a system exclusion, so nothing inside it can be
            // collected. Everything that still describes the previous root (inventory, plan,
            // background refresh) is dropped; otherwise "Create report" would write the old
            // root's files under the new root's name.
            _excludedDirectoryPath = normalizedRootPath;
            StopInventoryMonitoring();
            _inventorySnapshot = null;
            InventoryStatus = "Inventory is unavailable: the application directory cannot be scanned.";
            UpdatePlan();
            RefreshInventoryCommand.NotifyCanExecuteChanged();
            StatusText = "The application directory is excluded from scanning.";
            return;
        }

        _excludedDirectoryPath = _scanRootProvider.IsApplicationDirectoryInsideRoot(normalizedRootPath)
            ? _appPaths.ApplicationDirectory
            : null;

        // The inventory of the previous root must not survive; the cache of the new root
        // arrives in the background (the window does not wait for it).
        StopInventoryMonitoring();
        _inventorySnapshot = null;
        var rootNode = FileTreeNode.CreateRoot(normalizedRootPath);
        ApplyRuleResolution(rootNode);
        RootNodes.Add(rootNode);
        LoadChildren(rootNode);
        UpdatePlan();
        StartInventoryMonitoring();
        _ = LoadInventoryCacheAsync(normalizedRootPath, _rootGeneration);
        StatusText = $"Scan root loaded: {normalizedRootPath}";
    }

    /// <summary>
    /// Reads the cache of <paramref name="rootPath"/> on a worker thread, publishes it unless
    /// the root changed or a refresh got there first, and then refreshes the inventory once:
    /// files may have changed while the program was closed.
    /// </summary>
    private async Task LoadInventoryCacheAsync(string rootPath, int rootGeneration)
    {
        IsLoadingInventoryCache = true;
        InventoryStatus = "Loading inventory cache...";
        FileInventorySnapshot? cachedSnapshot = null;
        try
        {
            cachedSnapshot = await Task.Run(() => _inventoryStore.Load(rootPath));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or NotSupportedException or ArgumentException)
        {
            _logger.LogWarning(exception, "The inventory cache of {RootPath} could not be loaded.", rootPath);
        }

        if (rootGeneration != _rootGeneration)
        {
            // The scan root changed meanwhile; the newer root manages the state.
            return;
        }

        IsLoadingInventoryCache = false;
        if (_inventorySnapshot is null && cachedSnapshot is not null)
        {
            _inventorySnapshot = cachedSnapshot;
            InventoryStatus = $"Inventory cache loaded: {cachedSnapshot.Files.Count} files";
            UpdatePlan();
        }
        else if (_inventorySnapshot is null)
        {
            InventoryStatus = "Inventory cache is unavailable. Refreshing the inventory...";
        }

        if (!_hasInventoryRefreshStartedForRoot)
        {
            StartInventoryRefresh();
        }
    }

    /// <summary>
    /// The scan root stays: the tree is read again and the plan is recalculated, but the
    /// disk is not walked. Only a preset that follows reparse points differently from the
    /// inventory, or a root without any inventory yet, needs a refresh.
    /// </summary>
    private void ReloadCurrentRoot()
    {
        if (_activePreset is not null)
        {
            UpdateDirtyState();
        }

        ReloadGitIgnoreFilter();
        if (RootNodes.Count == 0)
        {
            var rootNode = FileTreeNode.CreateRoot(ScanRoot);
            ApplyRuleResolution(rootNode);
            RootNodes.Add(rootNode);
            LoadChildren(rootNode);
        }
        else
        {
            RebuildTree();
        }

        UpdatePlan();
        _inventoryMonitor.SetPeriodicInterval(ScanOptions.ToInventoryRefreshInterval(InventoryRefreshMinutes));
        var needsRefresh = _inventorySnapshot is { } snapshot
            ? snapshot.FollowsReparsePoints != FollowReparsePoints
            : !IsLoadingInventoryCache && !IsRefreshingInventory;
        if (needsRefresh)
        {
            StartInventoryRefresh();
        }

        StatusText = $"Tree reloaded: {ScanRoot}";
    }

    private bool IsCurrentRoot(string normalizedRootPath)
    {
        return !string.IsNullOrWhiteSpace(ScanRoot) &&
            string.Equals(
                Path.TrimEndingDirectorySeparator(normalizedRootPath),
                Path.TrimEndingDirectorySeparator(ScanRoot),
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Watches the scan root. The program and data directories are ignored: the cache and
    /// the logs are written there, and with a root such as the user profile every write
    /// would otherwise start a new walk, which writes the cache again, without end.
    /// </summary>
    private void StartInventoryMonitoring()
    {
        var isWatching = _inventoryMonitor.Start(
            ScanRoot,
            [_appPaths.ApplicationDirectory, _appPaths.LocalDataDirectory],
            ScanOptions.ToInventoryRefreshInterval(InventoryRefreshMinutes));
        if (!isWatching)
        {
            InventoryStatus = "Changes in this folder cannot be detected automatically. Use \"Refresh inventory\" after changing files.";
        }
    }

    public void LoadChildren(FileTreeNode? node)
    {
        if (node is null || !node.IsDirectory || !node.IsAccessible || (node.IsReparsePoint && !FollowReparsePoints) || node.AreChildrenLoaded)
        {
            return;
        }

        var result = _fileSystem.GetChildren(node.FullPath, _excludedDirectoryPath);
        node.Children.Clear();
        node.MarkChildrenLoaded();

        foreach (var entry in result.Entries)
        {
            var childRelativePath = GetRelativePath(entry.FullPath);
            if (_gitIgnoreFilter is not null && _gitIgnoreFilter.IsIgnored(childRelativePath, entry.Kind == EntryKind.Directory))
            {
                continue;
            }

            var child = FileTreeNode.FromEntry(entry, childRelativePath);
            ApplyRuleResolution(child);
            if (child.IsDirectory && child.IsAccessible && (!child.IsReparsePoint || FollowReparsePoints))
            {
                child.MarkChildrenUnloaded(allowReparsePoint: FollowReparsePoints);
            }

            node.Children.Add(child);
        }

        if (!result.IsSuccessful)
        {
            node.MarkUnavailable(result.ErrorMessage ?? "The directory could not be read.");
            StatusText = $"Directory read failed: {node.FullPath}";
            return;
        }

        ApplyTreeFilter();
        StatusText = $"Loaded {node.Children.Count} item(s) from {node.FullPath}";
    }

    public void ApplyMode(CollectionMode mode)
    {
        if (!CanApplyRule())
        {
            return;
        }

        var node = SelectedNode!;
        _ruleSet.SetRule(node.RelativePath, GetRuleKind(node), mode);
        var resetRulesCount = node.IsDirectory ? _ruleSet.RemoveDescendantRules(node.RelativePath) : 0;
        SelectedMode = mode;
        RefreshRulePresentation();
        OnPropertyChanged(nameof(RuleCount));
        ResetLocalRuleCommand.NotifyCanExecuteChanged();
        UpdateDirtyState();
        UpdatePlan();
        StatusText = node.IsDirectory
            ? $"Directory rule applied recursively: {node.DisplayName} → {GetModeText(mode)}"
            : $"File rule applied: {node.DisplayName} → {GetModeText(mode)}";
    }

    partial void OnLastOutputPathChanged(string? value)
    {
        OpenOutputCommand.NotifyCanExecuteChanged();
    }

    partial void OnSearchTextChanged(string value)
    {
        _searchDebounceTimer?.Dispose();
        _searchDebounceTimer = new Timer(_ =>
        {
            _uiContext.Post(_ => ApplyTreeFilter(), null);
        }, null, TimeSpan.FromMilliseconds(250), Timeout.InfiniteTimeSpan);
    }

    partial void OnShowFilesChanged(bool value)
    {
        ApplyTreeFilter();
    }

    partial void OnShowFoldersChanged(bool value)
    {
        ApplyTreeFilter();
    }

    partial void OnShowLocalRulesOnlyChanged(bool value)
    {
        ApplyTreeFilter();
    }

    partial void OnShowExcludedOnlyChanged(bool value)
    {
        ApplyTreeFilter();
    }

    partial void OnSelectedNodeChanged(FileTreeNode? value)
    {
        ApplySelectedModeCommand.NotifyCanExecuteChanged();
        ResetLocalRuleCommand.NotifyCanExecuteChanged();

        if (value is not null && !value.IsPlaceholder)
        {
            // The mode panel edits rules, so it starts from the rule mode, not from a filter outcome.
            SelectedMode = value.RuleMode;
            StatusText = value.ToolTipText;
            var reason = value.PlanReason is null ? string.Empty : $"{Environment.NewLine}Reason: {value.PlanReason}";
            SelectedNodeDetails = $"Path: {value.RelativePath}{Environment.NewLine}Mode: {value.EffectiveModeText}{reason}{Environment.NewLine}Source: {value.SourceDisplayText}{Environment.NewLine}Status: {value.StatusText}";
        }
        else
        {
            SelectedNodeDetails = "Select a file or folder to view details.";
        }
    }

    partial void OnSelectedPresetIdChanged(Guid value)
    {
        if (!_suppressPresetSelection && value != Guid.Empty && value != _activePreset.Id)
        {
            TrySwitchPreset(value);
        }
    }

    private bool CanRefreshInventory()
    {
        return !IsRefreshingInventory &&
            !string.IsNullOrWhiteSpace(ScanRoot) &&
            Directory.Exists(ScanRoot) &&
            !IsApplicationDirectory(ScanRoot);
    }

    private bool CanGenerateReport()
    {
        return !IsGeneratingReport && _currentPlan is not null;
    }

    private bool CanOpenOutput()
    {
        return !string.IsNullOrWhiteSpace(LastOutputPath) && File.Exists(LastOutputPath);
    }

    private bool CanApplyRule()
    {
        return SelectedNode is { IsPlaceholder: false };
    }

    private bool CanResetLocalRule()
    {
        return SelectedNode is { IsPlaceholder: false, HasLocalRule: true };
    }

    private bool CanClearGitIgnore()
    {
        return !string.IsNullOrWhiteSpace(GitIgnorePath);
    }

    private bool CanRenamePreset()
    {
        return !IsDefaultPreset;
    }

    private bool CanDeletePreset()
    {
        return !IsDefaultPreset;
    }

    private bool ConfirmLeavingActivePreset()
    {
        if (!IsPresetDirty)
        {
            return true;
        }

        var request = new UnsavedChangesRequestEventArgs(ActivePresetName);
        UnsavedChangesRequested?.Invoke(this, request);
        if (request.Decision == UnsavedChangesDecision.Save && !SaveCurrentPreset())
        {
            return false;
        }

        return request.Decision != UnsavedChangesDecision.Cancel;
    }

    /// <summary>
    /// Activating a preset selects its prefix preset. When that changes the prefix and the
    /// current prefix has unsaved changes, the user decides first; activating the preset
    /// afterwards can then no longer be interrupted by the prefix question.
    /// </summary>
    private bool ConfirmPrefixSwitch(Guid? targetPrefixPresetId)
    {
        return PrefixPresets.SelectedId == targetPrefixPresetId || PrefixPresets.ConfirmLeavingCurrent();
    }

    private void TrySwitchPreset(Guid id)
    {
        if (!ConfirmLeavingActivePreset())
        {
            RestorePresetSelection();
            return;
        }

        var preset = _presetRepository.Get(id);
        if (preset is null)
        {
            StatusText = "The selected preset is no longer available.";
            RestorePresetSelection();
            return;
        }

        if (!ConfirmPrefixSwitch(preset.PrefixPresetId))
        {
            RestorePresetSelection();
            return;
        }

        ActivatePreset(preset);
        var presetRoot = !string.IsNullOrWhiteSpace(preset.ScanRootPath) && Directory.Exists(preset.ScanRootPath)
            ? preset.ScanRootPath
            : ScanRoot;
        SetRoot(presetRoot);
        ResetPresetDirtyState();
        RefreshRulePresentation();
        StatusText = $"Preset selected: {preset.Name}";
    }

    private bool SaveCurrentPreset()
    {
        try
        {
            var preset = CreateCurrentPreset(_activePreset.Id, _activePreset.Name, _activePreset.CreatedAt, _activePreset.UpdatedAt);
            _presetRepository.Save(preset);
            try
            {
                _suppressPresetSelection = true;
                LoadPresetList();
                ActivatePreset(_presetRepository.Get(preset.Id) ?? preset);
            }
            finally
            {
                _suppressPresetSelection = false;
            }

            OnPropertyChanged(nameof(SelectedPresetId));
            StatusText = $"Preset saved: {preset.Name}";
            return true;
        }
        catch (ArgumentException exception)
        {
            StatusText = exception.Message;
            return false;
        }
        catch (IOException exception)
        {
            StatusText = $"Preset save failed: {exception.Message}";
            return false;
        }
        catch (UnauthorizedAccessException exception)
        {
            StatusText = $"Preset save failed: {exception.Message}";
            return false;
        }
    }

    private void ActivatePreset(Preset preset)
    {
        _activePreset = preset;
        _ruleSet.LoadRules(preset.PathRules);
        _suppressPrefixPresetState = true;
        try
        {
            if (!PrefixPresets.Select(preset.PrefixPresetId))
            {
                // Callers confirm the prefix switch beforehand, so this only happens when
                // saving the previous prefix failed; the preset then keeps its prefix id
                // and is marked as changed below.
                _logger.LogWarning("The prefix preset of preset {PresetName} could not be selected.", preset.Name);
            }
        }
        finally
        {
            _suppressPrefixPresetState = false;
        }

        var previousGitIgnorePath = _gitIgnoreFilter?.FilePath;
        LoadFilterSettings();
        // Filter changes are suppressed while the preset settings are loaded, so the
        // .gitignore filter is refreshed explicitly here.
        ReloadGitIgnoreFilter();
        var hasGitIgnoreChanged = !string.Equals(previousGitIgnorePath, _gitIgnoreFilter?.FilePath, StringComparison.OrdinalIgnoreCase);
        _savedPresetState = CreatePresetState();
        ActivePresetName = preset.Name;
        IsDefaultPreset = preset.Id == PresetDefaults.DefaultPresetId;
        IsPresetDirty = false;
        var wasSuppressingPresetSelection = _suppressPresetSelection;
        _suppressPresetSelection = true;
        try
        {
            SelectedPresetId = preset.Id;
            OnPropertyChanged(nameof(SelectedPresetId));
        }
        finally
        {
            _suppressPresetSelection = wasSuppressingPresetSelection;
        }
        OnPropertyChanged(nameof(RuleCount));
        ResetLocalRuleCommand.NotifyCanExecuteChanged();
        if (hasGitIgnoreChanged)
        {
            // The preset brought a different .gitignore selection, so the tree and the
            // plan are rebuilt with the new rules.
            RebuildTree();
            UpdatePlan();
        }

        _appSessionStore.SetLastPresetId(preset.Id);
    }

    private void OnPrefixPresetStateChanged(object? sender, EventArgs e)
    {
        UpdatePreview();
        if (!_suppressPrefixPresetState && _activePreset is not null)
        {
            UpdateDirtyState();
        }
    }

    private void LoadPresetList()
    {
        PresetItems.Clear();
        foreach (var preset in _presetRepository.GetAll())
        {
            PresetItems.Add(new PresetListItem(preset.Id, preset.Name, preset.Id == PresetDefaults.DefaultPresetId));
        }
    }

    private Preset GetDefaultPreset()
    {
        return _presetRepository.Get(PresetDefaults.DefaultPresetId)
            ?? throw new InvalidOperationException("The default preset could not be loaded.");
    }

    private string? RequestPresetName(string title, string prompt, string initialName)
    {
        var request = new PresetNameRequestEventArgs(title, prompt, initialName);
        PresetNameRequested?.Invoke(this, request);
        return request.IsAccepted ? request.Name : null;
    }

    private string? ValidatePresetName(string name, Guid? currentId)
    {
        return PresetNameValidator.Validate(name, PresetItems, currentId);
    }

    private void RestorePresetSelection()
    {
        _suppressPresetSelection = true;
        try
        {
            SelectedPresetId = _activePreset.Id;
        }
        finally
        {
            _suppressPresetSelection = false;
        }
    }

    private void UpdateDirtyState()
    {
        IsPresetDirty = !ArePresetStatesEqual(CreatePresetState(), _savedPresetState);
    }

    private void ResetPresetDirtyState()
    {
        _savedPresetState = CreatePresetState();
        IsPresetDirty = false;
    }

    private static bool ArePresetStatesEqual(PresetState left, PresetState right)
    {
        return left.GlobalMode == right.GlobalMode &&
            string.Equals(left.ScanRootPath, right.ScanRootPath, StringComparison.OrdinalIgnoreCase) &&
            left.PrefixPresetId == right.PrefixPresetId &&
            left.IncludeAllExtensions == right.IncludeAllExtensions &&
            left.IncludeHidden == right.IncludeHidden &&
            left.IncludeSystem == right.IncludeSystem &&
            left.FollowReparsePoints == right.FollowReparsePoints &&
            left.MaxFileSizeBytes == right.MaxFileSizeBytes &&
            left.BinaryFileMode == right.BinaryFileMode &&
            left.RedactRootPath == right.RedactRootPath &&
            left.IncludeFileMetadataBlocks == right.IncludeFileMetadataBlocks &&
            left.InventoryRefreshMinutes == right.InventoryRefreshMinutes &&
            string.Equals(left.GitIgnorePath, right.GitIgnorePath, StringComparison.OrdinalIgnoreCase) &&
            left.ExtensionRules.SequenceEqual(right.ExtensionRules) &&
            left.PathRules.SequenceEqual(right.PathRules) &&
            left.IncludePatterns.SequenceEqual(right.IncludePatterns) &&
            left.ExcludePatterns.SequenceEqual(right.ExcludePatterns);
    }

    private Preset CreateCurrentPreset(Guid id, string name, DateTimeOffset createdAt, DateTimeOffset updatedAt)
    {
        return new Preset
        {
            Id = id,
            Name = name,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            GlobalMode = _activePreset.GlobalMode,
            ExtensionRules = _activePreset.ExtensionRules.ToList(),
            PathRules = _ruleSet.Rules.ToList(),
            ScanOptions = CloneScanOptions(_activePreset.ScanOptions),
            ScanRootPath = ScanRoot,
            PrefixPresetId = PrefixPresets.SelectedId
        };
    }

    private PresetState CreatePresetState()
    {
        return new PresetState(
            _activePreset.GlobalMode,
            ScanRoot,
            PrefixPresets.SelectedId,
            _activePreset.ExtensionRules.ToArray(),
            _ruleSet.Rules.ToArray(),
            _activePreset.ScanOptions.IncludeAllExtensions,
            _activePreset.ScanOptions.IncludeHidden,
            _activePreset.ScanOptions.IncludeSystem,
            _activePreset.ScanOptions.FollowReparsePoints,
            _activePreset.ScanOptions.MaxFileSizeBytes,
            _activePreset.ScanOptions.BinaryFileMode,
            _activePreset.ScanOptions.RedactRootPath,
            _activePreset.ScanOptions.IncludeFileMetadataBlocks,
            _activePreset.ScanOptions.InventoryRefreshMinutes,
            _activePreset.ScanOptions.GitIgnorePath ?? string.Empty,
            _activePreset.ScanOptions.IncludePatterns.ToArray(),
            _activePreset.ScanOptions.ExcludePatterns.ToArray());
    }

    private void LoadFilterSettings()
    {
        _suppressFilterChanges = true;
        try
        {
            IncludeAllExtensions = _activePreset.ScanOptions.IncludeAllExtensions;
            IncludeHidden = _activePreset.ScanOptions.IncludeHidden;
            IncludeSystem = _activePreset.ScanOptions.IncludeSystem;
            FollowReparsePoints = _activePreset.ScanOptions.FollowReparsePoints;
            MaxFileSizeKiB = Math.Max(1, (int)Math.Min(int.MaxValue, _activePreset.ScanOptions.MaxFileSizeBytes / 1024));
            BinaryFileMode = _activePreset.ScanOptions.BinaryFileMode;
            DefaultMode = _activePreset.GlobalMode;
            RedactRootPath = _activePreset.ScanOptions.RedactRootPath;
            IncludeFileMetadataBlocks = _activePreset.ScanOptions.IncludeFileMetadataBlocks;
            InventoryRefreshMinutes = _activePreset.ScanOptions.InventoryRefreshMinutes;
            GitIgnorePath = _activePreset.ScanOptions.GitIgnorePath ?? string.Empty;
            IncludePatternsText = string.Join(Environment.NewLine, _activePreset.ScanOptions.IncludePatterns);
            ExcludePatternsText = string.Join(Environment.NewLine, _activePreset.ScanOptions.ExcludePatterns);
        }
        finally
        {
            _suppressFilterChanges = false;
        }
    }

    private void UpdatePlan()
    {
        if (!IsSnapshotForCurrentRoot(_inventorySnapshot))
        {
            // No inventory for the current root: clear the previous plan as well, so no
            // command (Create report, Preview) can use data that belongs to another root.
            _currentPlan = null;
            _planItemsByPath = new Dictionary<string, CollectionPlanItem>(StringComparer.OrdinalIgnoreCase);
            _contentProbeCancellation?.Cancel();
            _contentProbeCancellation = null;
            GenerateReportCommand.NotifyCanExecuteChanged();
            PlanSummary = "Plan is unavailable until the inventory is loaded.";
            PlanFullCount = 0;
            PlanSignaturesCount = 0;
            PlanListedCount = 0;
            PlanExcludedCount = 0;
            PlanTotalText = string.Empty;
            IsPlanLargeReport = false;
            ExcludedByPatternsText = string.Empty;
            NotIncludedByPatternsText = string.Empty;
            UpdatePreview();
            RefreshRulePresentation();
            return;
        }

        var plan = _collectionPlanner.CreatePlan(
            _inventorySnapshot,
            _ruleSet,
            _activePreset.ExtensionRules,
            _activePreset.ScanOptions,
            _gitIgnoreFilter,
            _activePreset.GlobalMode,
            _contentProbe);
        _currentPlan = plan;
        _planItemsByPath = plan.Items.ToDictionary(item => item.RelativePath, StringComparer.OrdinalIgnoreCase);
        PlanFullCount = plan.FullCount;
        PlanSignaturesCount = plan.SignaturesCount;
        PlanListedCount = plan.ListedCount;
        PlanExcludedCount = plan.ExcludedCount;
        IsPlanLargeReport = plan.EstimatedBytes > 25L * 1024 * 1024;
        var collectedFiles = plan.FullCount + plan.SignaturesCount + plan.ListedCount;
        var tokenEstimate = Math.Max(1, plan.EstimatedBytes / 4);
        PlanTotalText = $"Report ~= {FormatSize(plan.EstimatedBytes)} | {collectedFiles} file(s) | ~{(tokenEstimate + 999) / 1000}K tokens";
        var excludedByPatterns = plan.Items.Count(item => item.Reason == "excluded_pattern");
        ExcludedByPatternsText = excludedByPatterns > 0 ? $"Excluded by patterns: {excludedByPatterns} file(s)" : string.Empty;
        var notIncludedByPatterns = plan.Items.Count(item => item.Reason == "not_included_pattern");
        NotIncludedByPatternsText = notIncludedByPatterns > 0 ? $"Not included by include patterns: {notIncludedByPatterns} file(s)" : string.Empty;
        GenerateReportCommand.NotifyCanExecuteChanged();
        LoadExtensionRuleItems(plan.ExtensionCounts);
        var warning = plan.EstimatedBytes > 25L * 1024 * 1024 ? " · Large report warning" : string.Empty;
        var pendingProbes = ScheduleContentProbe(plan);
        var probing = pendingProbes > 0 ? $" · Checking contents of {pendingProbes} file(s)..." : string.Empty;
        PlanSummary = $"Full: {plan.FullCount} · Signatures: {plan.SignaturesCount} · Listed: {plan.ListedCount} · Excluded: {plan.ExcludedCount} · Estimated: {FormatSize(plan.EstimatedBytes)}{warning}{probing}";
        RefreshRulePresentation();
        UpdatePreview();
    }

    /// <summary>
    /// Starts a background content check of the files the plan would render
    /// (<c>Full</c>/<c>Signatures</c>) and whose content is not known yet. When it
    /// finishes, the plan is rebuilt: binary files then count as <c>Listed</c>, as in the
    /// report. Returns the number of files still to check.
    /// </summary>
    private int ScheduleContentProbe(CollectionPlan plan)
    {
        var pending = plan.Items
            .Where(item => item.Mode is CollectionMode.Full or CollectionMode.Signatures &&
                _contentProbe.TryGetCachedIsBinary(item.FullPath, item.SizeBytes) is null)
            .Select(item => (item.FullPath, item.SizeBytes))
            .ToArray();
        _contentProbeCancellation?.Cancel();
        _contentProbeCancellation = null;
        if (pending.Length == 0)
        {
            return 0;
        }

        var cancellation = new CancellationTokenSource();
        _contentProbeCancellation = cancellation;
        _ = ProbeContentAsync(pending, cancellation);
        return pending.Length;
    }

    private async Task ProbeContentAsync((string FullPath, long? SizeBytes)[] files, CancellationTokenSource cancellation)
    {
        var token = cancellation.Token;
        try
        {
            await Task.Run(() =>
            {
                foreach (var (fullPath, sizeBytes) in files)
                {
                    token.ThrowIfCancellationRequested();
                    _contentProbe.ProbeIsBinary(fullPath, sizeBytes);
                }
            }, token);

            // Only the latest probe rebuilds the plan; every probed file is cached now, so
            // the rebuild does not schedule another probe for them.
            if (ReferenceEquals(_contentProbeCancellation, cancellation))
            {
                _contentProbeCancellation = null;
                UpdatePlan();
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "The file content check failed.");
        }
        finally
        {
            cancellation.Dispose();
        }
    }

    [RelayCommand]
    private void RefreshPreview()
    {
        UpdatePreview();
    }

    private void UpdatePreview()
    {
        var lines = new List<string>
        {
            "<!-- files-collector-report-preview: 1 -->",
            "# Files Collector report preview",
            string.Empty
        };
        if (!string.IsNullOrWhiteSpace(PrefixPresets.Content))
        {
            lines.Add(PrefixPresets.Content.TrimEnd());
            lines.Add(string.Empty);
        }

        lines.Add("## Report metadata");
        lines.Add($"preset: {ActivePresetName}");
        lines.Add($"prefix_preset: {PrefixPresets.SelectedName}");
        lines.Add($"root: {(_activePreset.ScanOptions.RedactRootPath ? "<redacted>" : ScanRoot)}");
        lines.Add(string.Empty);
        lines.Add("## File index");
        if (_currentPlan is null)
        {
            lines.Add("Plan is not available.");
        }
        else
        {
            foreach (var item in _currentPlan.Items.Take(50))
            {
                lines.Add($"- [{item.Mode}] {item.RelativePath}{(item.Reason is null ? string.Empty : $" ({item.Reason})")}");
            }

            if (_currentPlan.Items.Count > 50)
            {
                lines.Add($"- ... {_currentPlan.Items.Count - 50} more item(s)");
            }
        }

        PreviewText = string.Join(Environment.NewLine, lines);
    }

    private void LoadExtensionRuleItems(IReadOnlyDictionary<string, int> extensionCounts)
    {
        _suppressFilterChanges = true;
        try
        {
            foreach (var item in ExtensionRuleItems)
            {
                item.Changed -= OnExtensionRuleChanged;
            }

            ExtensionRuleItems.Clear();
            var extensions = extensionCounts.Keys
                .Concat(_activePreset.ExtensionRules.Select(rule => rule.Extension))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(extension => extension, StringComparer.OrdinalIgnoreCase);
            foreach (var extension in extensions)
            {
                var rule = _activePreset.ExtensionRules.LastOrDefault(item => string.Equals(item.Extension, extension, StringComparison.OrdinalIgnoreCase));
                var item = new ExtensionRuleItem(extension, extensionCounts.GetValueOrDefault(extension), rule?.Enabled ?? IncludeAllExtensions, rule?.Mode ?? _activePreset.GlobalMode);
                item.Changed += OnExtensionRuleChanged;
                ExtensionRuleItems.Add(item);
            }
        }
        finally
        {
            _suppressFilterChanges = false;
        }
    }

    private void OnExtensionRuleChanged(object? sender, EventArgs e)
    {
        if (_suppressFilterChanges || sender is not ExtensionRuleItem item)
        {
            return;
        }

        _activePreset.ExtensionRules.RemoveAll(rule => string.Equals(rule.Extension, item.Extension, StringComparison.OrdinalIgnoreCase));
        // A rule is kept only when the row differs from what applies without it.
        if (item.Enabled != IncludeAllExtensions || item.Mode != _activePreset.GlobalMode)
        {
            _activePreset.ExtensionRules.Add(new ExtensionRule(item.Extension, item.Enabled, item.Mode));
        }

        UpdateDirtyState();
        UpdatePlan();
    }

    partial void OnIncludeAllExtensionsChanged(bool value)
    {
        ApplyFilterChanges();
    }

    partial void OnIncludeHiddenChanged(bool value)
    {
        ApplyFilterChanges();
    }

    partial void OnIncludeSystemChanged(bool value)
    {
        ApplyFilterChanges();
    }

    partial void OnFollowReparsePointsChanged(bool value)
    {
        if (_suppressFilterChanges || _activePreset is null)
        {
            return;
        }

        ApplyFilterChanges();
        // The option changes both the tree (links become expandable) and the inventory
        // (links are walked), so both are rebuilt.
        RebuildTree();
        if (_inventorySnapshot is not null && _inventorySnapshot.FollowsReparsePoints != value)
        {
            StartInventoryRefresh();
        }
    }

    partial void OnIncludePatternsTextChanged(string value)
    {
        ScheduleFilterChanges();
    }

    partial void OnExcludePatternsTextChanged(string value)
    {
        ScheduleFilterChanges();
    }

    partial void OnMaxFileSizeKiBChanged(int value)
    {
        ApplyFilterChanges();
    }

    partial void OnDefaultModeChanged(CollectionMode value)
    {
        if (_suppressFilterChanges || _activePreset is null)
        {
            return;
        }

        _activePreset.GlobalMode = value;
        UpdateDirtyState();
        UpdatePlan();
    }

    partial void OnBinaryFileModeChanged(CollectionMode value)
    {
        ApplyFilterChanges();
    }

    partial void OnRedactRootPathChanged(bool value)
    {
        ApplyFilterChanges();
    }

    partial void OnIncludeFileMetadataBlocksChanged(bool value)
    {
        ApplyFilterChanges();
    }

    partial void OnInventoryRefreshMinutesChanged(int value)
    {
        ApplyFilterChanges();
        if (!string.IsNullOrWhiteSpace(ScanRoot) && !IsApplicationDirectory(ScanRoot))
        {
            _inventoryMonitor.SetPeriodicInterval(ScanOptions.ToInventoryRefreshInterval(value));
        }
    }

    partial void OnGitIgnorePathChanged(string value)
    {
        if (_suppressFilterChanges)
        {
            // The preset is being loaded; ActivatePreset reloads the filter afterwards.
            return;
        }

        ReloadGitIgnoreFilter();
        ApplyFilterChanges();
        RebuildTree();
        StatusText = string.IsNullOrWhiteSpace(value)
            ? "The .gitignore filter has been reset."
            : $".gitignore filter applied: {value}";
    }

    private void ScheduleFilterChanges()
    {
        _filterDebounceTimer?.Dispose();
        _filterDebounceTimer = new Timer(_ =>
        {
            _uiContext.Post(_ => ApplyFilterChanges(), null);
        }, null, TimeSpan.FromMilliseconds(600), Timeout.InfiniteTimeSpan);
    }

    private void ApplyFilterChanges()
    {
        if (_suppressFilterChanges || _activePreset is null)
        {
            return;
        }

        _activePreset.ScanOptions.IncludeAllExtensions = IncludeAllExtensions;
        _activePreset.ScanOptions.IncludeHidden = IncludeHidden;
        _activePreset.ScanOptions.IncludeSystem = IncludeSystem;
        _activePreset.ScanOptions.FollowReparsePoints = FollowReparsePoints;
        _activePreset.ScanOptions.MaxFileSizeBytes = Math.Max(1, MaxFileSizeKiB) * 1024L;
        _activePreset.ScanOptions.BinaryFileMode = BinaryFileMode;
        _activePreset.ScanOptions.RedactRootPath = RedactRootPath;
        _activePreset.ScanOptions.IncludeFileMetadataBlocks = IncludeFileMetadataBlocks;
        _activePreset.ScanOptions.InventoryRefreshMinutes = Math.Max(0, InventoryRefreshMinutes);
        _activePreset.ScanOptions.GitIgnorePath = GitIgnorePath.Trim();
        _activePreset.ScanOptions.IncludePatterns = ParsePatterns(IncludePatternsText);
        _activePreset.ScanOptions.ExcludePatterns = ParsePatterns(ExcludePatternsText);
        UpdateDirtyState();
        UpdatePlan();
    }

    private static List<string> ParsePatterns(string value)
    {
        return value
            .Split(['\r', '\n', ';'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string FormatSize(long sizeBytes)
    {
        return sizeBytes switch
        {
            < 1024 => $"{sizeBytes} B",
            < 1024 * 1024 => $"{sizeBytes / 1024d:F1} KiB",
            _ => $"{sizeBytes / 1024d / 1024d:F1} MiB"
        };
    }

    /// <summary>
    /// Reloads the rules of the selected .gitignore file. The filter is rebuilt for the
    /// current scan root because .gitignore patterns are relative to the folder that
    /// contains the file.
    /// </summary>
    private void ReloadGitIgnoreFilter()
    {
        _gitIgnoreFilter = null;
        var configuredPath = GitIgnorePath.Trim();
        if (string.IsNullOrEmpty(configuredPath))
        {
            GitIgnoreStatus = "No .gitignore file is selected.";
            return;
        }

        if (string.IsNullOrWhiteSpace(ScanRoot))
        {
            GitIgnoreStatus = "The .gitignore file will be applied once a scan root is loaded.";
            return;
        }

        try
        {
            var fullPath = Path.GetFullPath(configuredPath);
            if (!File.Exists(fullPath))
            {
                GitIgnoreStatus = $"The .gitignore file was not found: {fullPath}";
                _logger.LogWarning("The selected .gitignore file {GitIgnorePath} does not exist.", fullPath);
                return;
            }

            var filter = GitIgnoreFilter.Load(fullPath, ScanRoot);
            if (filter.IsEmpty)
            {
                GitIgnoreStatus = $"The .gitignore file contains no rules: {fullPath}";
                return;
            }

            _gitIgnoreFilter = filter;
            GitIgnoreStatus = $"{filter.PatternCount} rule(s) applied from {fullPath}";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            GitIgnoreStatus = $"The .gitignore file could not be read: {exception.Message}";
            _logger.LogWarning(exception, "The selected .gitignore file {GitIgnorePath} could not be read.", configuredPath);
        }
    }

    /// <summary>
    /// Rebuilds the lazily loaded tree so that a changed .gitignore selection is
    /// reflected by the already expanded folders as well.
    /// </summary>
    private void RebuildTree()
    {
        if (RootNodes.Count == 0 || string.IsNullOrWhiteSpace(ScanRoot) || !Directory.Exists(ScanRoot))
        {
            return;
        }

        SelectedNode = null;
        RootNodes.Clear();
        var rootNode = FileTreeNode.CreateRoot(ScanRoot);
        ApplyRuleResolution(rootNode);
        RootNodes.Add(rootNode);
        LoadChildren(rootNode);
    }

    private void ApplyTreeFilter()
    {
        foreach (var rootNode in RootNodes)
        {
            ApplyTreeFilter(rootNode);
        }
    }

    private bool ApplyTreeFilter(FileTreeNode node)
    {
        if (node.IsPlaceholder)
        {
            node.IsVisible = false;
            return false;
        }

        var childMatches = false;
        foreach (var child in node.Children)
        {
            childMatches |= ApplyTreeFilter(child);
        }

        var matchesText = string.IsNullOrWhiteSpace(SearchText) ||
            node.DisplayName.Contains(SearchText, StringComparison.OrdinalIgnoreCase) ||
            node.RelativePath.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
        var matchesKind = node.IsDirectory ? ShowFolders : ShowFiles;
        var matchesRule = !ShowLocalRulesOnly || node.HasLocalRule;
        var matchesMode = !ShowExcludedOnly || node.EffectiveMode == CollectionMode.Excluded;
        node.IsVisible = (matchesText && matchesKind && matchesRule && matchesMode) || childMatches;
        return node.IsVisible;
    }

    private void RefreshRulePresentation()
    {
        foreach (var rootNode in RootNodes)
        {
            RefreshRulePresentation(rootNode);
        }

        ApplyTreeFilter();
    }

    private void RefreshRulePresentation(FileTreeNode node)
    {
        if (node.IsPlaceholder)
        {
            return;
        }

        ApplyRuleResolution(node);
        foreach (var child in node.Children)
        {
            RefreshRulePresentation(child);
        }
    }

    /// <summary>
    /// Shows the rule resolution of a node and, for a file that is in the plan, the
    /// plan's mode and reason, so the tree agrees with the statistics and the report.
    /// </summary>
    private void ApplyRuleResolution(FileTreeNode node)
    {
        var resolution = _ruleSet.Resolve(
            node.RelativePath,
            GetRuleKind(node),
            SystemExclusions.IsVcsMetadataPath(node.RelativePath),
            _activePreset?.GlobalMode ?? CollectionMode.Full);
        if (!node.IsDirectory && _planItemsByPath.TryGetValue(node.RelativePath, out var planItem))
        {
            node.ApplyResolution(resolution, planItem.Mode, planItem.Reason);
        }
        else
        {
            node.ApplyResolution(resolution);
        }
    }

    private string GetRelativePath(string fullPath)
    {
        return RuleSet.NormalizeRelativePath(Path.GetRelativePath(ScanRoot, fullPath));
    }

    private static ScanOptions CloneScanOptions(ScanOptions source)
    {
        return new ScanOptions
        {
            IncludeAllExtensions = source.IncludeAllExtensions,
            IncludeHidden = source.IncludeHidden,
            IncludeSystem = source.IncludeSystem,
            FollowReparsePoints = source.FollowReparsePoints,
            MaxFileSizeBytes = source.MaxFileSizeBytes,
            BinaryFileMode = source.BinaryFileMode,
            RedactRootPath = source.RedactRootPath,
            IncludeFileMetadataBlocks = source.IncludeFileMetadataBlocks,
            InventoryRefreshMinutes = source.InventoryRefreshMinutes,
            GitIgnorePath = source.GitIgnorePath ?? string.Empty,
            IncludePatterns = source.IncludePatterns.ToList(),
            ExcludePatterns = source.ExcludePatterns.ToList()
        };
    }

    private static PathRuleKind GetRuleKind(FileTreeNode node)
    {
        return node.IsDirectory ? PathRuleKind.Directory : PathRuleKind.File;
    }

    private static string GetModeText(CollectionMode mode)
    {
        return mode switch
        {
            CollectionMode.Full => "Full",
            CollectionMode.Signatures => "Signatures",
            CollectionMode.Listed => "Listed",
            CollectionMode.Excluded => "Excluded",
            _ => throw new ArgumentOutOfRangeException(nameof(mode), mode, null)
        };
    }

    private bool IsSnapshotForCurrentRoot([NotNullWhen(true)] FileInventorySnapshot? snapshot)
    {
        return snapshot is not null &&
            !string.IsNullOrWhiteSpace(snapshot.RootPath) &&
            !string.IsNullOrWhiteSpace(ScanRoot) &&
            string.Equals(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(snapshot.RootPath)),
                Path.TrimEndingDirectorySeparator(ScanRoot),
                StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Cancels a running inventory refresh and stops the inventory monitor (file system
    /// watcher and periodic refresh), so nothing refreshes a root that is no longer scanned.
    /// </summary>
    private void StopInventoryMonitoring()
    {
        // A new generation makes the cancelled run finish silently.
        _inventoryRefreshGeneration++;
        _inventoryRefreshCancellation?.Cancel();
        _inventoryRefreshCancellation = null;
        IsRefreshingInventory = false;
        _contentProbeCancellation?.Cancel();
        _contentProbeCancellation = null;
        _inventoryMonitor.Stop();
    }

    private bool IsApplicationDirectory(string rootPath)
    {
        return string.Equals(
            Path.TrimEndingDirectorySeparator(rootPath),
            Path.TrimEndingDirectorySeparator(_appPaths.ApplicationDirectory),
            StringComparison.OrdinalIgnoreCase);
    }

    private sealed record PresetState(
        CollectionMode GlobalMode,
        string ScanRootPath,
        Guid? PrefixPresetId,
        IReadOnlyList<ExtensionRule> ExtensionRules,
        IReadOnlyList<PathRule> PathRules,
        bool IncludeAllExtensions,
        bool IncludeHidden,
        bool IncludeSystem,
        bool FollowReparsePoints,
        long MaxFileSizeBytes,
        CollectionMode BinaryFileMode,
        bool RedactRootPath,
        bool IncludeFileMetadataBlocks,
        int InventoryRefreshMinutes,
        string GitIgnorePath,
        IReadOnlyList<string> IncludePatterns,
        IReadOnlyList<string> ExcludePatterns);
}
