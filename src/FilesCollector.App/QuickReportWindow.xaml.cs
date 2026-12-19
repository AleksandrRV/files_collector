using System.Windows;

namespace FilesCollector.App;

/// <summary>
/// The "Quick report" window. Its data context is the main window's view model, so it shows
/// <c>QuickReport</c> and the shared export status; the main window opens it and tells the
/// view model when it closes.
/// </summary>
public partial class QuickReportWindow : Window
{
    public QuickReportWindow()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            LinesBox.Focus();
            LinesBox.CaretIndex = LinesBox.Text.Length;
        };
    }

    private void OnCloseClick(object sender, RoutedEventArgs e)
    {
        Close();
    }
}
