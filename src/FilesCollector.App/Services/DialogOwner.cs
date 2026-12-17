using System.Windows;

namespace FilesCollector.App.Services;

/// <summary>Chooses the window that owns a modal dialog, so the dialog opens over it and blocks it.</summary>
internal static class DialogOwner
{
    /// <summary>
    /// The active window of the application (for example the main window, or a dialog that
    /// is already open), otherwise the main window; <see langword="null"/> when no window is
    /// visible yet. A window that has not been shown cannot own another one.
    /// </summary>
    public static Window? Find()
    {
        var application = Application.Current;
        if (application is null)
        {
            return null;
        }

        var active = application.Windows.OfType<Window>().FirstOrDefault(window => window.IsActive && window.IsVisible);
        if (active is not null)
        {
            return active;
        }

        return application.MainWindow is { IsVisible: true } mainWindow ? mainWindow : null;
    }
}
