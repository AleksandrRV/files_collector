using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Services;
using FilesCollector.Presentation.Session;

namespace FilesCollector.Presentation;

/// <summary>
/// The main window: puts the view models of its parts together, keeps them in step, and
/// owns the scan root bar (choose, refresh tree, refresh inventory) and closing.
/// </summary>
/// <remarks>
/// Each part has its own view model, bound as <c>Presets.…</c>, <c>Filters.…</c> and so on.
/// They share <see cref="SessionState"/>, the inventory and the plan; the changes one part
/// makes that concern the others arrive here as events and are passed on:
/// <list type="bullet">
/// <item>scan options, formats and path rules changed → the preset may be dirty, the plan is recalculated;</item>
/// <item>another preset is activated → filters and formats show it, the tree follows;</item>
/// <item>the scan root changes → tree, .gitignore rules, inventory and plan start over.</item>
/// </list>
/// </remarks>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly SessionState _session;
    private readonly InventoryService _inventory;
    private readonly PlanService _plan;
    private readonly IAppPaths _appPaths;
    private readonly IScanRootProvider _scanRootProvider;
    private readonly UiServices _ui;
    private bool _isShutDown;

    public MainWindowViewModel(
        SessionState session,
        InventoryService inventory,
        PlanService plan,
        PresetsViewModel presets,
        PrefixPresetsViewModel prefixPresets,
        FiltersViewModel filters,
        FormatsViewModel formats,
        TreeViewModel tree,
        SearchViewModel search,
        QuickReportViewModel quickReport,
        PlanSummaryViewModel planSummary,
        HistoryViewModel history,
        ExportViewModel export,
        SettingsViewModel settings,
        ToastViewModel toast,
        IAppPaths appPaths,
        IScanRootProvider scanRootProvider,
        UiServices ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _session = session;
        _inventory = inventory;
        _plan = plan;
        _appPaths = appPaths;
        _scanRootProvider = scanRootProvider;
        _ui = ui;
        Presets = presets;
        PrefixPresets = prefixPresets;
        Filters = filters;
        Formats = formats;
        Tree = tree;
        Search = search;
        QuickReport = quickReport;
        Plan = planSummary;
        History = history;
        Export = export;
        Settings = settings;
        Toast = toast;

        _session.PropertyChanged += OnSessionPropertyChanged;
        _inventory.PropertyChanged += OnInventoryPropertyChanged;
        Presets.ActivePresetChanged += (_, _) => ShowActivePreset();
        Presets.ScanRootRequested += (_, rootPath) => SetRoot(rootPath);
        Presets.PropertyChanged += OnPresetsPropertyChanged;
        Filters.Changed += (_, _) => OnPresetContentChanged();
        Filters.TreeRebuildRequired += (_, _) => Tree.Rebuild();
        // Other .gitignore rules: the tree hides other folders, the plan collects other files.
        Filters.GitIgnore.FilterChanged += (_, _) =>
        {
            Tree.Rebuild();
            _plan.Invalidate();
        };
        Filters.FollowReparsePointsChanged += (_, value) => _inventory.OnFollowReparsePointsChanged(value);
        Filters.InventoryRefreshMinutesChanged += (_, minutes) => _inventory.SetPeriodicInterval(minutes);
        Formats.Changed += (_, _) => OnPresetContentChanged();
        Tree.RulesChanged += (_, _) => OnPresetContentChanged();

        Presets.Initialize();
        var savedRoot = _session.ActivePreset.ScanRootPath;
        SetRoot(!string.IsNullOrWhiteSpace(savedRoot) && Directory.Exists(savedRoot) ? savedRoot : _scanRootProvider.GetDefaultRoot());
        History.Load();
        Presets.ResetDirtyState();
    }

    public PresetsViewModel Presets { get; }

    public PrefixPresetsViewModel PrefixPresets { get; }

    public FiltersViewModel Filters { get; }

    public FormatsViewModel Formats { get; }

    public TreeViewModel Tree { get; }

    /// <summary>The search of the "File tree" tab: a flat list instead of the tree while the field is not empty.</summary>
    public SearchViewModel Search { get; }

    /// <summary>The "Quick report" window: a report of files and folders listed one per line.</summary>
    public QuickReportViewModel QuickReport { get; }

    /// <summary>Raised when the "Quick report" window must be shown (or brought to the front).</summary>
    public event EventHandler? QuickReportRequested;

    public PlanSummaryViewModel Plan { get; }

    public HistoryViewModel History { get; }

    public ExportViewModel Export { get; }

    /// <summary>Application-wide settings (the "Settings" tab); not part of the preset.</summary>
    public SettingsViewModel Settings { get; }

    /// <summary>The notice in the corner of the window, shared by the export and the history.</summary>
    public ToastViewModel Toast { get; }

    /// <summary>The inventory status and progress (shown in the "Filters" tab).</summary>
    public InventoryService Inventory => _inventory;

    public IReadOnlyList<CollectionMode> CollectionModes { get; } = Enum.GetValues<CollectionMode>();

    public string ScanRoot => _session.ScanRoot;

    public string StatusText => _session.StatusText;

    /// <summary>The version of the running application (the executable; this assembly when there is none, as in tests).</summary>
    public static string ApplicationVersion =>
        (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(MainWindowViewModel).Assembly).GetName().Version?.ToString(3) ?? "1.0.0";

    public string ApplicationDirectory => _appPaths.ApplicationDirectory;

    public string StorageMode => _appPaths.IsPortableMode ? "Portable" : "Local application data";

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
            _session.StatusText = "The selected scan root does not exist.";
            return;
        }

        var isProgramDirectory = _scanRootProvider.IsProgramDirectory(normalizedRootPath);
        if (_session.IsCurrentRoot(normalizedRootPath) && !isProgramDirectory)
        {
            ReloadCurrentRoot();
            return;
        }

        _session.ScanRoot = normalizedRootPath;
        Presets.UpdateDirtyState();
        Tree.Clear();

        if (isProgramDirectory)
        {
            // The program directory, its data directory and every folder inside them hold
            // earlier reports, the inventory cache, logs and, in the portable mode, presets.
            // Everything that still describes the previous root (inventory, plan, refresh) is
            // dropped; otherwise "Create report" would write the old root's files under the
            // new root's name.
            _session.ExcludedDirectories = [normalizedRootPath];
            Filters.GitIgnore.Reload();
            _inventory.CloseForProgramDirectory();
            _plan.Invalidate();
            _session.StatusText = "The folders of Files Collector itself cannot be scanned. Choose another folder.";
            return;
        }

        // Program folders inside the root are left out of the tree, the inventory and the report.
        _session.ExcludedDirectories = _scanRootProvider.GetExcludedDirectories(normalizedRootPath);
        // The .gitignore files are found again for every root (before the tree is shown, so
        // the rules of the previous root never apply here).
        Filters.GitIgnore.Reload();
        _inventory.OpenRoot();
        Tree.Load();
        _plan.Invalidate();
        _session.StatusText = $"Scan root loaded: {normalizedRootPath}";
    }

    /// <summary>
    /// Called before the main window closes. Asks about a running report and about unsaved
    /// preset and prefix changes; returns <c>false</c> when closing must be cancelled.
    /// </summary>
    public bool ConfirmShutdown()
    {
        if (Export.IsGeneratingReport)
        {
            if (!_ui.Dialogs.Confirm("Report generation in progress", "A report is being generated. Cancel it and exit?"))
            {
                return false;
            }

            Export.CancelCommand.Execute(null);
        }

        return Presets.ConfirmLeavingActivePreset() && PrefixPresets.ConfirmLeavingCurrent();
    }

    /// <summary>Same as <see cref="Shutdown"/>; the container calls it when the application exits.</summary>
    public void Dispose()
    {
        Shutdown();
    }

    /// <summary>
    /// Stops background work (inventory refresh and monitoring, content checks, timers).
    /// Called when the main window closes; calling it again does nothing more.
    /// </summary>
    public void Shutdown()
    {
        if (_isShutDown)
        {
            return;
        }

        _isShutDown = true;
        // The list of an open quick report window is kept like when the window closes.
        if (QuickReport.IsOpen)
        {
            QuickReport.Save();
        }

        QuickReport.Dispose();
        Filters.GitIgnore.Dispose();
        _inventory.Dispose();
        _plan.Dispose();
        Search.Dispose();
        Filters.Dispose();
        // A report still being written is abandoned; its target removes the partial file.
        Export.CancelCommand.Execute(null);
        Toast.Dispose();
    }

    /// <summary>Opens the "Quick report" window (Ctrl+R), or brings it to the front.</summary>
    [RelayCommand]
    private void OpenQuickReport()
    {
        QuickReport.Open();
        QuickReportRequested?.Invoke(this, EventArgs.Empty);
    }

    [RelayCommand]
    private void ShowAbout()
    {
        _ui.Dialogs.ShowMessage(
            "About Files Collector",
            $"Files Collector{Environment.NewLine}Version {ApplicationVersion}{Environment.NewLine}Storage mode: {StorageMode}{Environment.NewLine}{Environment.NewLine}Application folder:{Environment.NewLine}{ApplicationDirectory}",
            DialogSeverity.Information);
    }

    [RelayCommand]
    private void RequestRootChange()
    {
        var folder = _ui.FilePicker.PickFolder("Select the scan root.", ScanRoot);
        if (!string.IsNullOrWhiteSpace(folder))
        {
            SetRoot(folder);
        }
    }

    /// <summary>
    /// F5 / "Refresh tree": reads the tree again. The inventory is not walked again: the
    /// watcher keeps it up to date, and "Refresh inventory" walks the disk on request.
    /// </summary>
    [RelayCommand]
    private void Reload()
    {
        if (_session.HasScanRoot)
        {
            SetRoot(ScanRoot);
        }
    }

    [RelayCommand(CanExecute = nameof(CanRefreshInventory), IncludeCancelCommand = true)]
    private Task RefreshInventory(CancellationToken cancellationToken)
    {
        return _inventory.RefreshAsync(cancellationToken);
    }

    private bool CanRefreshInventory()
    {
        return _inventory.CanRefresh;
    }

    /// <summary>
    /// The scan root stays: the tree is read again and the plan is recalculated, but the disk
    /// is walked only when the inventory needs it.
    /// </summary>
    private void ReloadCurrentRoot()
    {
        Presets.UpdateDirtyState();
        // F5 also reads the .gitignore files again (an edit is normally picked up by itself).
        Filters.GitIgnore.Reload();
        if (Tree.RootNodes.Count == 0)
        {
            Tree.Load();
        }
        else
        {
            Tree.Rebuild();
        }

        _plan.Invalidate();
        _inventory.EnsureCurrent();
        _session.StatusText = $"Tree reloaded: {ScanRoot}";
    }

    /// <summary>The working preset changed (scan options, formats, path rules).</summary>
    private void OnPresetContentChanged()
    {
        Presets.UpdateDirtyState();
        _plan.Invalidate();
    }

    /// <summary>
    /// Runs while a preset is activated: the tabs show its settings, and the tree and the
    /// plan follow its rules. Other .gitignore rules rebuild the tree
    /// (<see cref="GitIgnoreService.FilterChanged"/>). The plan is always recalculated: the
    /// new preset (created, discarded, imported, the default one after a delete) may collect
    /// other files than the previous one.
    /// </summary>
    private void ShowActivePreset()
    {
        var preset = _session.ActivePreset;
        Filters.Load(preset);
        Formats.Load(preset);
        Tree.OnRulesReplaced();
        Filters.GitIgnore.Reload();
        // The rules show at once; the outcome of the new plan follows when it is in.
        Tree.RefreshRulePresentation();
        _plan.Invalidate();
    }

    private void OnSessionPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        switch (e.PropertyName)
        {
            case nameof(SessionState.ScanRoot):
                OnPropertyChanged(nameof(ScanRoot));
                RefreshInventoryCommand.NotifyCanExecuteChanged();
                break;
            case nameof(SessionState.StatusText):
                OnPropertyChanged(nameof(StatusText));
                break;
        }
    }

    private void OnInventoryPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(InventoryService.IsRefreshing))
        {
            RefreshInventoryCommand.NotifyCanExecuteChanged();
        }
    }

    private void OnPresetsPropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The preview names the preset.
        if (e.PropertyName == nameof(PresetsViewModel.ActiveName))
        {
            Plan.UpdatePreview();
        }
    }
}
