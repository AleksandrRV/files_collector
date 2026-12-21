using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation;
using FilesCollector.Presentation.Localization;

namespace FilesCollector.App;

/// <summary>
/// The main window. Dialogs, file pickers, the shell and the clipboard are reached by the
/// view model through services (see <c>Services</c>); this class only connects the view to
/// it: closing, the theme button and tree events that have no command.
/// </summary>
public partial class MainWindow : Window
{
    private const int MaxSelectionKeptOnNewResults = 1000;

    private readonly MainWindowViewModel _viewModel;
    private bool _closeConfirmed;
    private QuickReportWindow? _quickReportWindow;

    public MainWindow(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = _viewModel;
        // A very large selection is dropped before the search list gets other rows: finding
        // thousands of selected rows again in a new list would freeze the window.
        _viewModel.Search.ResultsReplacing += (_, _) =>
        {
            if (SearchResultsGrid.SelectedItems.Count > MaxSelectionKeptOnNewResults)
            {
                SearchResultsGrid.UnselectAll();
            }
        };
        Loaded += (_, _) => UpdateSortGlyphs();
        // Changes of the Windows theme and of high contrast reach the program through this window.
        SourceInitialized += (_, _) => ThemeManager.WatchSystemChanges(this);
        UpdateThemeButton();
        ThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ThemeManager.ThemeChanged -= OnThemeChanged;
        // The texts set from code (the theme tooltip) follow a change of the interface language;
        // the texts of the XAML follow it by their bindings.
        UiCulture.Changed += OnInterfaceLanguageChanged;
        Closed += (_, _) => UiCulture.Changed -= OnInterfaceLanguageChanged;
        _viewModel.QuickReportRequested += (_, _) => ShowQuickReportWindow();
        // Numeric fields apply their value when they lose the focus; a keyboard shortcut
        // (Ctrl+S, F5) leaves the focus where it is, so the value is applied first.
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5 || Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
            {
                CommitFocusedTextBox();
            }
        };
        KeyDown += OnWindowKeyDown;
    }

    /// <summary>
    /// Ctrl+Z undoes the last rule change, Ctrl+Y and Ctrl+Shift+Z redo it. The keys reach the
    /// window only when nothing handled them; in a text box they stay the box's own undo, even
    /// when the box has nothing to undo.
    /// </summary>
    private void OnWindowKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || Keyboard.FocusedElement is TextBoxBase or PasswordBox)
        {
            return;
        }

        var tree = _viewModel.Tree;
        var command = (Keyboard.Modifiers, e.Key) switch
        {
            (ModifierKeys.Control, Key.Z) => tree.UndoRuleChangeCommand,
            (ModifierKeys.Control, Key.Y) or (ModifierKeys.Control | ModifierKeys.Shift, Key.Z) => tree.RedoRuleChangeCommand,
            _ => null
        };
        if (command is null)
        {
            return;
        }

        if (command.CanExecute(null))
        {
            command.Execute(null);
        }

        e.Handled = true;
    }

    /// <summary>Keys of the tree: 1–4 set a mode on the selected item, Del (or 0) resets its rule.</summary>
    private void OnTreeViewPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.None || _viewModel.Tree.SelectedNode is not { IsPlaceholder: false })
        {
            return;
        }

        CollectionMode? mode = ToCollectionMode(e.Key);
        if (mode is { } selectedMode)
        {
            _viewModel.Tree.ApplyMode(selectedMode);
            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.D0 or Key.NumPad0)
        {
            if (_viewModel.Tree.ResetLocalRuleCommand.CanExecute(null))
            {
                _viewModel.Tree.ResetLocalRuleCommand.Execute(null);
            }

            e.Handled = true;
        }
    }

    private static CollectionMode? ToCollectionMode(Key key)
    {
        return key switch
        {
            Key.D1 or Key.NumPad1 => CollectionMode.Full,
            Key.D2 or Key.NumPad2 => CollectionMode.Signatures,
            Key.D3 or Key.NumPad3 => CollectionMode.Listed,
            Key.D4 or Key.NumPad4 => CollectionMode.Excluded,
            _ => null
        };
    }

    /// <summary>
    /// Asks about a running report and unsaved preset/prefix changes once. Also used by
    /// <see cref="App"/> when Windows ends the session, so the user is not asked twice.
    /// </summary>
    public bool ConfirmClose()
    {
        if (_closeConfirmed || App.IsFatalShutdown)
        {
            return true;
        }

        // A value typed but not applied yet counts as an unsaved change.
        CommitFocusedTextBox();
        _closeConfirmed = _viewModel.ConfirmShutdown();
        return _closeConfirmed;
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        // During Application.Shutdown WPF ignores Cancel, so the question is only asked
        // for a normal close (window button, Alt+F4) and for the end of the session.
        if (!ConfirmClose())
        {
            e.Cancel = true;
            return;
        }

        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        // Stops background work right away; the container disposes the view model again at exit.
        _viewModel.Shutdown();
        base.OnClosed(e);
    }

    private static void CommitFocusedTextBox()
    {
        if (Keyboard.FocusedElement is TextBox textBox)
        {
            InputBehaviors.CommitText(textBox);
        }
    }

    /// <summary>The theme menu: follow Windows (the default), light or dark; under high contrast the Windows colors are used.</summary>
    private void OnThemeButtonClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var (preference, header) in new[] { (ThemePreference.System, UiText.FollowWindowsMenu), (ThemePreference.Light, UiText.ThemeMenuLight), (ThemePreference.Dark, UiText.ThemeMenuDark) })
        {
            var item = new MenuItem { Header = header, IsCheckable = true, IsChecked = ThemeManager.Preference == preference };
            item.Click += (_, _) => ThemeManager.SetPreference(preference);
            menu.Items.Add(item);
        }

        if (ThemeManager.Current == ThemeVariant.HighContrast)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(new MenuItem { Header = UiText.HighContrastWindowsColorsUsed, IsEnabled = false });
        }

        menu.IsOpen = true;
    }

    /// <summary>The language menu: the language of Windows (the default), English or Russian; the window switches at once.</summary>
    private void OnLanguageButtonClick(object sender, RoutedEventArgs e)
    {
        var settings = _viewModel.Settings;
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var option in settings.LanguageOptions)
        {
            var item = new MenuItem { Header = option.Name, IsCheckable = true, IsChecked = settings.Language == option.Value };
            item.Click += (_, _) => settings.Language = option.Value;
            menu.Items.Add(item);
        }

        menu.IsOpen = true;
    }

    /// <summary>The status bar and the notification are live regions: a screen reader reads a new text.</summary>
    private void OnLiveTextChanged(object? sender, System.Windows.Data.DataTransferEventArgs e)
    {
        if (sender is UIElement element)
        {
            var peer = System.Windows.Automation.Peers.UIElementAutomationPeer.FromElement(element)
                ?? System.Windows.Automation.Peers.UIElementAutomationPeer.CreatePeerForElement(element);
            peer?.RaiseAutomationEvent(System.Windows.Automation.Peers.AutomationEvents.LiveRegionChanged);
        }
    }

    private void OnThemeChanged(object? sender, EventArgs e)
    {
        UpdateThemeButton();
    }

    private void OnInterfaceLanguageChanged(object? sender, EventArgs e)
    {
        UpdateThemeButton();
    }

    private void UpdateThemeButton()
    {
        var shown = ThemeManager.Current switch
        {
            ThemeVariant.Dark => UiText.ThemeShownDark,
            ThemeVariant.HighContrast => UiText.HighContrast,
            _ => UiText.ThemeShownLight
        };
        var chosen = ThemeManager.Preference switch
        {
            ThemePreference.Light => UiText.Light,
            ThemePreference.Dark => UiText.Dark,
            _ => UiText.FollowWindows
        };
        ThemeToggleButton.ToolTip = UiText.ThemeTooltip(chosen, shown);
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _viewModel.Tree.SelectedNode = e.NewValue as FileTreeNode;
    }

    /// <summary>A right click selects the item under the mouse (the context menu acts on it).</summary>
    private void OnTreeViewPreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject) is { } treeViewItem)
        {
            treeViewItem.IsSelected = true;
            treeViewItem.Focus();
        }
    }

    /// <summary>
    /// The menu acts on the item under the mouse, or on the selected item when it was opened
    /// from the keyboard; over empty space it does not open at all.
    /// </summary>
    private void OnTreeViewContextMenuOpening(object sender, ContextMenuEventArgs e)
    {
        var openedByKeyboard = e.CursorLeft < 0 && e.CursorTop < 0;
        var target = openedByKeyboard
            ? _viewModel.Tree.SelectedNode
            : (FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject)?.DataContext as FileTreeNode);
        if (!_viewModel.Tree.PrepareContextMenu(target))
        {
            e.Handled = true;
        }
    }

    /// <summary>A folder dragged over the window can be dropped to become the scan root; text dragged into a field is left alone.</summary>
    private void OnWindowPreviewDragOver(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Effects = MainWindowViewModel.CanOpenDroppedPaths(e.Data.GetData(DataFormats.FileDrop) as string[]) ? DragDropEffects.Link : DragDropEffects.None;
        e.Handled = true;
    }

    private void OnWindowPreviewDrop(object sender, DragEventArgs e)
    {
        if (!e.Data.GetDataPresent(DataFormats.FileDrop))
        {
            return;
        }

        e.Handled = true;
        var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
        // The drop source waits for this handler: the folder opens (and may ask) after it returns.
        Dispatcher.InvokeAsync(() =>
        {
            Activate();
            _viewModel.OpenDroppedPaths(paths);
        });
    }

    /// <summary>"Recent": the folders opened recently, and "Clear list".</summary>
    private void OnRecentRootsClick(object sender, RoutedEventArgs e)
    {
        var menu = new ContextMenu { PlacementTarget = (UIElement)sender, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        foreach (var folder in _viewModel.RecentRoots)
        {
            var item = new MenuItem { Header = folder, Command = _viewModel.OpenRecentRootCommand, CommandParameter = folder };
            menu.Items.Add(item);
        }

        if (menu.Items.Count == 0)
        {
            menu.Items.Add(new MenuItem { Header = UiText.NoFoldersYet, IsEnabled = false });
        }

        menu.Items.Add(new Separator());
        menu.Items.Add(new MenuItem { Header = UiText.ClearList, Command = _viewModel.ClearRecentRootsCommand });
        menu.IsOpen = true;
    }

    /// <summary>A folder of the "Recent folders" list on the first-run panel.</summary>
    private void OnRecentRootButtonClick(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { Tag: string folder })
        {
            _viewModel.OpenRecentRootCommand.Execute(folder);
        }
    }

    /// <summary>The "Quick report" window: one at a time, beside the main window; a second request brings it to the front.</summary>
    private void ShowQuickReportWindow()
    {
        if (_quickReportWindow is { } open)
        {
            if (open.WindowState == WindowState.Minimized)
            {
                open.WindowState = WindowState.Normal;
            }

            open.Activate();
            return;
        }

        var window = new QuickReportWindow { Owner = this, DataContext = _viewModel };
        window.Closed += (_, _) =>
        {
            _viewModel.QuickReport.Close();
            _quickReportWindow = null;
        };
        _quickReportWindow = window;
        window.Show();
    }

    /// <summary>Ctrl+F: the search field of the "File tree" tab, its text selected.</summary>
    private void OnFindExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        FileTreeTab.IsSelected = true;
        // The tab content may be created only now: focus after it is laid out.
        Dispatcher.InvokeAsync(() =>
        {
            SearchBox.Focus();
            SearchBox.SelectAll();
        }, System.Windows.Threading.DispatcherPriority.Input);
        e.Handled = true;
    }

    /// <summary>Esc clears the search; ↓ and Enter go to the list.</summary>
    private void OnSearchBoxPreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Escape when SearchBox.Text.Length > 0:
                _viewModel.Search.ClearCommand.Execute(null);
                e.Handled = true;
                break;
            case Key.Down or Key.Enter when _viewModel.Search.IsActive && SearchResultsGrid.Items.Count > 0:
                FocusSearchResults();
                e.Handled = true;
                break;
        }
    }

    /// <summary>Keys of the search list: 1–4 set a mode, Del (or 0) resets the rule, Ctrl+C copies the paths, Esc clears the search.</summary>
    private void OnSearchResultsPreviewKeyDown(object sender, KeyEventArgs e)
    {
        var search = _viewModel.Search;
        if (Keyboard.Modifiers == ModifierKeys.Control && e.Key == Key.C)
        {
            search.CopyPathsCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (Keyboard.Modifiers != ModifierKeys.None)
        {
            return;
        }

        CollectionMode? mode = ToCollectionMode(e.Key);
        if (mode is { } selectedMode)
        {
            if (search.ApplyModeCommand.CanExecute(selectedMode))
            {
                search.ApplyModeCommand.Execute(selectedMode);
            }

            e.Handled = true;
        }
        else if (e.Key is Key.Delete or Key.D0 or Key.NumPad0)
        {
            if (search.ResetRulesCommand.CanExecute(null))
            {
                search.ResetRulesCommand.Execute(null);
            }

            e.Handled = true;
        }
        else if (e.Key == Key.Escape)
        {
            search.ClearCommand.Execute(null);
            SearchBox.Focus();
            e.Handled = true;
        }
    }

    private void OnSearchResultsSelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        _viewModel.Search.SetSelection(SearchResultsGrid.SelectedItems.OfType<SearchResultItem>().ToList());
        // The event bubbles; the tab control around the list must not take it for its own.
        e.Handled = true;
    }

    /// <summary>The view model sorts (all rows, not only the shown ones); the grid only shows the arrow.</summary>
    private void OnSearchResultsSorting(object sender, DataGridSortingEventArgs e)
    {
        e.Handled = true;
        if (Enum.TryParse<SearchSortColumn>(e.Column.SortMemberPath, out var column))
        {
            _viewModel.Search.SortBy(column);
            UpdateSortGlyphs();
        }
    }

    private void UpdateSortGlyphs()
    {
        var search = _viewModel.Search;
        foreach (var column in SearchResultsGrid.Columns)
        {
            column.SortDirection = column.SortMemberPath == search.SortColumn.ToString()
                ? search.SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending
                : null;
        }
    }

    /// <summary>Moves the keyboard to the list, on the selected row or the first one, so the arrows move from there.</summary>
    private void FocusSearchResults()
    {
        if (SearchResultsGrid.SelectedIndex < 0)
        {
            SearchResultsGrid.SelectedIndex = 0;
        }

        var item = SearchResultsGrid.SelectedItem;
        var firstColumn = SearchResultsGrid.Columns[0];
        SearchResultsGrid.CurrentCell = new DataGridCellInfo(item, firstColumn);
        SearchResultsGrid.ScrollIntoView(item);
        SearchResultsGrid.UpdateLayout();
        if (SearchResultsGrid.ItemContainerGenerator.ContainerFromItem(item) is DataGridRow row &&
            firstColumn.GetCellContent(row)?.Parent is DataGridCell cell)
        {
            cell.Focus();
        }
        else
        {
            SearchResultsGrid.Focus();
        }
    }

    private static T? FindVisualParent<T>(DependencyObject? source) where T : DependencyObject
    {
        while (source is not null)
        {
            if (source is T match)
            {
                return match;
            }

            source = VisualTreeHelper.GetParent(source);
        }

        return null;
    }
}
