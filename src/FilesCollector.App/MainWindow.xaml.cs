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
    private readonly MainWindowViewModel _viewModel;
    private bool _closeConfirmed;

    public MainWindow(MainWindowViewModel viewModel)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        _viewModel = viewModel;
        InitializeComponent();
        DataContext = _viewModel;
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
