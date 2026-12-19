using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation;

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

    private void OnToggleThemeClick(object sender, RoutedEventArgs e)
    {
        ThemeManager.Toggle();
        ThemeToggleButton.ToolTip = ThemeManager.IsDark
            ? "Switch to light theme"
            : "Switch to dark theme";
    }

    private void OnSelectedItemChanged(object sender, RoutedPropertyChangedEventArgs<object> e)
    {
        _viewModel.Tree.SelectedNode = e.NewValue as FileTreeNode;
    }

    private void OnTreeViewItemExpanded(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is TreeViewItem { DataContext: FileTreeNode node })
        {
            _viewModel.Tree.LoadChildren(node);
        }
    }

    private void OnTreeViewPreviewMouseRightButtonDown(object sender, System.Windows.Input.MouseButtonEventArgs e)
    {
        if (FindVisualParent<TreeViewItem>(e.OriginalSource as DependencyObject) is { } treeViewItem)
        {
            treeViewItem.IsSelected = true;
            treeViewItem.Focus();
        }
    }

    private void OnApplyModeMenuItemClick(object sender, RoutedEventArgs e)
    {
        if (sender is MenuItem { Tag: string modeName } && Enum.TryParse<CollectionMode>(modeName, out var mode))
        {
            _viewModel.Tree.ApplyMode(mode);
        }
    }

    private void OnResetLocalRuleMenuItemClick(object sender, RoutedEventArgs e)
    {
        _viewModel.Tree.ResetLocalRuleCommand.Execute(null);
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

    /// <summary>Keys of the search list: 1–4 set a mode, 0 resets the rule, Ctrl+C copies the paths, Esc clears the search.</summary>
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

        CollectionMode? mode = e.Key switch
        {
            Key.D1 or Key.NumPad1 => CollectionMode.Full,
            Key.D2 or Key.NumPad2 => CollectionMode.Signatures,
            Key.D3 or Key.NumPad3 => CollectionMode.Listed,
            Key.D4 or Key.NumPad4 => CollectionMode.Excluded,
            _ => null
        };
        if (mode is { } selectedMode)
        {
            if (search.ApplyModeCommand.CanExecute(selectedMode))
            {
                search.ApplyModeCommand.Execute(selectedMode);
            }

            e.Handled = true;
        }
        else if (e.Key is Key.D0 or Key.NumPad0)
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
