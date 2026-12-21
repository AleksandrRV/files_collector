using System.ComponentModel;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using FilesCollector.Core;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;
using FilesCollector.Presentation.Localization;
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
/// <para>
/// There is no default scan root: when the preset has no folder (a new installation), the
/// window shows the first-run panel and waits for the user to choose one — with the folder
/// picker, a recent folder or by dropping a folder onto the window. A whole drive, the user
/// folder and Downloads are opened only after a warning.
/// </para>
/// </remarks>
public sealed partial class MainWindowViewModel : ObservableObject, IDisposable
{
    private readonly SessionState _session;
    private readonly InventoryService _inventory;
    private readonly PlanService _plan;
    private readonly IAppPaths _appPaths;
    private readonly IScanRootProvider _scanRootProvider;
    private readonly IAppSessionStore _appSessionStore;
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
        IAppSessionStore appSessionStore,
        UiServices ui)
    {
        ArgumentNullException.ThrowIfNull(ui);
        _session = session;
        _inventory = inventory;
        _plan = plan;
        _appPaths = appPaths;
        _scanRootProvider = scanRootProvider;
        _appSessionStore = appSessionStore;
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
        Presets.ActivePresetChanged += (_, _) => ShowActivePreset();
        Presets.ScanRootRequested += (_, rootPath) =>
        {
            // A preset without a folder, while none is open, leaves the first-run panel in place.
            if (!string.IsNullOrWhiteSpace(rootPath))
            {
                SetRoot(rootPath);
            }
        };
        Presets.PropertyChanged += OnPresetsPropertyChanged;
        Filters.Changed += (_, _) => OnPresetContentChanged();
        // Other .gitignore rules: the tree hides other folders, the plan collects other files.
        Filters.GitIgnore.FilterChanged += (_, _) =>
        {
            Tree.Synchronize();
            _plan.Invalidate();
        };
        Filters.FollowReparsePointsChanged += (_, value) => _inventory.OnFollowReparsePointsChanged(value);
        Filters.InventoryRefreshMinutesChanged += (_, minutes) => _inventory.SetPeriodicInterval(minutes);
        Formats.Changed += (_, _) => OnPresetContentChanged();
        Tree.RulesChanged += (_, _) => OnPresetContentChanged();
        Export.SecretFilesExcluded += (_, paths) => OnSecretFilesExcluded(paths);
        Plan.FileExclusionRequested += (_, path) => OnHeavyFileExclusionRequested(path);
        Settings.InterfaceLanguageChanged += (_, _) => RefreshTexts();

        SuggestedRoot = FindSuggestedRoot();
        RecentRoots = [.. _appSessionStore.GetRecentRoots()];
        RecentRoots.CollectionChanged += (_, _) =>
        {
            OnPropertyChanged(nameof(HasRecentRoots));
            ClearRecentRootsCommand.NotifyCanExecuteChanged();
        };
        Presets.Initialize();
        // A preset that does not remember its folder opens the folder used last.
        var savedRoot = _session.ActivePreset.RememberScanRoot
            ? _session.ActivePreset.ScanRootPath
            : RecentRoots.FirstOrDefault(Directory.Exists) ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(savedRoot) && Directory.Exists(savedRoot))
        {
            SetRoot(savedRoot);
        }
        else
        {
            _session.StatusText = string.IsNullOrWhiteSpace(savedRoot)
                ? UiText.ChooseFolderCollect
                : UiText.FolderPresetNoLongerExistsChoose(savedRoot);
        }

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

    /// <summary>The modes of the drop-down lists, with their names in the interface language.</summary>
    public IReadOnlyList<ModeOption> CollectionModes { get; } = ModeOption.All;

    public string ScanRoot => _session.ScanRoot;

    /// <summary>Whether a folder is open; without one the window shows the first-run panel.</summary>
    public bool HasScanRoot => _session.HasScanRoot;

    /// <summary>The first-run panel (choose a folder, recent folders, drop a folder) replaces the tree while no folder is open.</summary>
    public bool IsFirstRunPanelVisible => !_session.HasScanRoot;

    /// <summary>Whether <see cref="RecentRoots"/> has any folder.</summary>
    public bool HasRecentRoots => RecentRoots.Count > 0;

    /// <summary>
    /// The folder that contains the program folder, offered on the first-run panel (a copy of
    /// Files Collector placed inside a project opens that project with one click). Null when
    /// that folder is risky (a whole drive, the user folder, Downloads) or a program folder.
    /// </summary>
    public string? SuggestedRoot { get; }

    public bool HasSuggestedRoot => SuggestedRoot is not null;

    /// <summary>The scan roots opened recently, the latest first (also offered on the first-run panel).</summary>
    public ObservableCollection<string> RecentRoots { get; }

    public string StatusText => _session.StatusText;

    /// <summary>The version of the running application (the executable; this assembly when there is none, as in tests).</summary>
    public static string ApplicationVersion =>
        (System.Reflection.Assembly.GetEntryAssembly() ?? typeof(MainWindowViewModel).Assembly).GetName().Version?.ToString(3) ?? "1.0.0";

    public string ApplicationDirectory => _appPaths.ApplicationDirectory;

    public string StorageMode => _appPaths.IsPortableMode ? UiText.Portable : UiText.LocalApplicationData;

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
            _session.StatusText = UiText.SelectedScanRootDoesNotExist;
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
        if (!isProgramDirectory)
        {
            RememberRecentRoot(normalizedRootPath);
        }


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
            _session.StatusText = UiText.FoldersFilesCollectorItselfCannotScanned;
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
        _session.StatusText = UiText.ScanRootLoaded(normalizedRootPath);
    }

    /// <summary>
    /// Called before the main window closes. Asks about a running report and about unsaved
    /// preset and prefix changes; returns <c>false</c> when closing must be cancelled.
    /// </summary>
    public bool ConfirmShutdown()
    {
        if (Export.IsGeneratingReport)
        {
            if (!_ui.Dialogs.Confirm(UiText.ReportGenerationProgress, UiText.ReportBeingGeneratedCancelExit))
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

    /// <summary>
    /// The interface language changed (Settings): every text the window shows is read again,
    /// in the parts that build texts from their state. Messages already shown (the status
    /// line, the outcome of an export, the descriptions of rule changes to undo) keep the
    /// language they were shown in until the next message.
    /// </summary>
    public void RefreshTexts()
    {
        Tree.RefreshTexts();
        Search.RefreshTexts();
        Formats.RefreshTexts();
        Filters.RefreshTexts();
        PrefixPresets.RefreshTexts();
        Plan.RefreshTexts();
        QuickReport.RefreshTexts();
        Export.RefreshTexts();
        Settings.RefreshTexts();
        _inventory.RefreshTexts();
        History.Load();
        OnPropertyChanged(nameof(StorageMode));
        _session.StatusText = UiText.InterfaceLanguageChanged(LanguageOption.NameOf(UiCulture.Current.Name));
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
            UiText.AboutFilesCollector,
            UiText.FilesCollectorVersionStorageModeApplication(ApplicationVersion, StorageMode, ApplicationDirectory),
            DialogSeverity.Information);
    }

    /// <summary>
    /// Opens a folder the user chose (folder picker, recent folder, dropped folder). A whole
    /// drive, the user folder and Downloads are opened only after a warning.
    /// </summary>
    /// <returns>Whether the folder is now the scan root.</returns>
    public bool OpenRoot(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);
        string fullPath;
        try
        {
            fullPath = Path.GetFullPath(folder);
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException or PathTooLongException)
        {
            _session.StatusText = UiText.NotValidFolder(folder);
            return false;
        }

        if (!Directory.Exists(fullPath))
        {
            _session.StatusText = UiText.FolderDoesNotExist(fullPath);
            ForgetRecentRoot(fullPath);
            return false;
        }

        if (!_session.IsCurrentRoot(fullPath) && _scanRootProvider.GetWarning(fullPath) is { } warning &&
            !_ui.Dialogs.Confirm(UiText.LargePrivateFolder, UiText.OpenFolderAnyway(warning.Message, ScanRootSafety.Advice), DialogSeverity.Warning))
        {
            _session.StatusText = UiText.FolderWasNotOpened;
            return false;
        }

        SetRoot(fullPath);
        return _session.IsCurrentRoot(fullPath) && !_scanRootProvider.IsProgramDirectory(fullPath);
    }

    /// <summary>Whether a drag over the window carries something that can be opened: exactly one folder.</summary>
    public static bool CanOpenDroppedPaths(IReadOnlyList<string>? paths)
    {
        return paths is [var path] && !string.IsNullOrWhiteSpace(path) && Directory.Exists(path);
    }

    /// <summary>Opens a folder dropped onto the window as the scan root.</summary>
    public void OpenDroppedPaths(IReadOnlyList<string>? paths)
    {
        if (!CanOpenDroppedPaths(paths))
        {
            _session.StatusText = UiText.DropOneFolderOntoWindowCollect;
            return;
        }

        OpenRoot(paths![0]);
    }

    [RelayCommand]
    private void RequestRootChange()
    {
        var folder = _ui.FilePicker.PickFolder(UiText.SelectScanRoot, _session.HasScanRoot ? ScanRoot : _scanRootProvider.GetHomeDirectory());
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OpenRoot(folder);
        }
    }

    /// <summary>Opens <see cref="SuggestedRoot"/>.</summary>
    [RelayCommand(CanExecute = nameof(HasSuggestedRoot))]
    private void OpenSuggestedRoot()
    {
        if (SuggestedRoot is { } folder)
        {
            OpenRoot(folder);
        }
    }

    private string? FindSuggestedRoot()
    {
        try
        {
            var parent = Directory.GetParent(_appPaths.ApplicationDirectory)?.FullName;
            return parent is not null && Directory.Exists(parent) && !_scanRootProvider.IsProgramDirectory(parent) && _scanRootProvider.GetWarning(parent) is null
                ? parent
                : null;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    /// <summary>Opens a folder of <see cref="RecentRoots"/>; a folder that no longer exists leaves the list.</summary>
    [RelayCommand]
    private void OpenRecentRoot(string? folder)
    {
        if (!string.IsNullOrWhiteSpace(folder))
        {
            OpenRoot(folder);
        }
    }

    [RelayCommand(CanExecute = nameof(HasRecentRoots))]
    private void ClearRecentRoots()
    {
        RecentRoots.Clear();
        _appSessionStore.SetRecentRoots([]);
    }

    private void RememberRecentRoot(string rootPath)
    {
        var existing = RecentRoots.FirstOrDefault(path => string.Equals(path, rootPath, StringComparison.OrdinalIgnoreCase));
        if (existing is not null && RecentRoots.IndexOf(existing) == 0 && string.Equals(existing, rootPath, StringComparison.Ordinal))
        {
            return;
        }

        if (existing is not null)
        {
            RecentRoots.Remove(existing);
        }

        RecentRoots.Insert(0, rootPath);
        while (RecentRoots.Count > IAppSessionStore.MaxRecentRoots)
        {
            RecentRoots.RemoveAt(RecentRoots.Count - 1);
        }

        _appSessionStore.SetRecentRoots([.. RecentRoots]);
    }

    private void ForgetRecentRoot(string rootPath)
    {
        var existing = RecentRoots.FirstOrDefault(path => string.Equals(Path.TrimEndingDirectorySeparator(path), Path.TrimEndingDirectorySeparator(rootPath), StringComparison.OrdinalIgnoreCase));
        if (existing is not null)
        {
            RecentRoots.Remove(existing);
            _appSessionStore.SetRecentRoots([.. RecentRoots]);
        }
    }

    /// <summary>"Exclude" next to a file of the heaviest files: a file rule, undone with Ctrl+Z.</summary>
    private void OnHeavyFileExclusionRequested(string relativePath)
    {
        if (Tree.ApplyMode([new RuleTarget(relativePath, IsDirectory: false)], CollectionMode.Excluded) > 0)
        {
            _session.StatusText = UiText.ExcludedCtrlZUndoes(relativePath);
        }
    }

    /// <summary>The user left files out of an export because they may hold secrets: they get an "Excluded" rule, so the next export leaves them out too.</summary>
    private void OnSecretFilesExcluded(IReadOnlyList<string> relativePaths)
    {
        var count = Tree.ApplyMode([.. relativePaths.Select(path => new RuleTarget(path, IsDirectory: false))], CollectionMode.Excluded);
        _session.StatusText = UiText.SecretFilesExcluded(count);
    }

    /// <summary>
    /// F5 / "Refresh", the one refresh of the window: the .gitignore files and the history are
    /// read again, the tree is brought in line at once (expanded folders and the selection
    /// stay), and the disk is walked again in the background — for changes the watcher could
    /// not see (a network drive, a folder changed while the program was closed). The tree and
    /// the plan follow the new inventory when it is in.
    /// </summary>
    /// <remarks>
    /// F5 during a walk reads the tree, the .gitignore files and the history again but does
    /// not start another walk.
    /// </remarks>
    [RelayCommand(CanExecute = nameof(CanRefresh), AllowConcurrentExecutions = true)]
    private async Task Refresh(CancellationToken cancellationToken)
    {
        if (!CanRefresh())
        {
            return;
        }

        var rootPath = ScanRoot;
        SetRoot(rootPath);
        History.Load();
        if (!_inventory.CanRefresh)
        {
            return;
        }

        _session.StatusText = UiText.Refreshing(rootPath);
        await _inventory.RefreshAsync(cancellationToken);
        if (_session.IsCurrentRoot(rootPath) && !_inventory.IsRefreshing)
        {
            _session.StatusText = UiText.Refreshed(rootPath);
        }
    }

    /// <summary>Whether there is a folder to refresh (the folders of the program are never walked).</summary>
    private bool CanRefresh()
    {
        return _session.HasScanRoot &&
            Directory.Exists(_session.ScanRoot) &&
            !_scanRootProvider.IsProgramDirectory(_session.ScanRoot);
    }

    /// <summary>
    /// The scan root stays: the tree is updated in place (it does not collapse) and the plan is
    /// recalculated, but the disk is walked only when the inventory needs it.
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
            Tree.Synchronize();
        }

        _plan.Invalidate();
        _inventory.EnsureCurrent();
        _session.StatusText = UiText.TreeReloaded(ScanRoot);
    }

    /// <summary>The working preset changed (scan options, formats, path rules).</summary>
    private void OnPresetContentChanged()
    {
        Presets.UpdateDirtyState();
        _plan.Invalidate();
    }

    /// <summary>
    /// Runs while a preset is activated: the tabs show its settings, and the tree and the
    /// plan follow its rules. Other .gitignore rules update the tree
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
                OnPropertyChanged(nameof(HasScanRoot));
                OnPropertyChanged(nameof(IsFirstRunPanelVisible));
                RefreshCommand.NotifyCanExecuteChanged();
                break;
            case nameof(SessionState.StatusText):
                OnPropertyChanged(nameof(StatusText));
                break;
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
