using System.Windows;
using System.Windows.Interop;

namespace FilesCollector.App;

/// <summary>
/// Brings the main window to the front when another instance of the program is started.
/// </summary>
internal static class MainWindowActivator
{
    /// <summary>
    /// Restores the window if it is minimized and activates it, or the dialog it is showing.
    /// Must be called on the UI thread.
    /// </summary>
    public static void Activate(Window window)
    {
        ArgumentNullException.ThrowIfNull(window);

        if (!window.IsVisible)
        {
            window.Show();
        }

        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            window.Activate();
            return;
        }

        if (NativeMethods.IsIconic(handle))
        {
            // Unlike WindowState = Normal, SW_RESTORE returns a window that was maximized
            // before it was minimized to the maximized state.
            _ = NativeMethods.ShowWindow(handle, NativeMethods.SwRestore);
        }

        // With a dialog or message box open the main window is disabled; the dialog is what
        // the user has to see and answer.
        var target = NativeMethods.GetLastActivePopup(handle);
        if (target == IntPtr.Zero)
        {
            target = handle;
        }

        if (!NativeMethods.SetForegroundWindow(target))
        {
            // Windows refused the foreground change (focus-stealing prevention). Briefly making
            // the window topmost still raises it above the other windows.
            var wasTopmost = window.Topmost;
            window.Topmost = true;
            window.Topmost = wasTopmost;
        }
    }
}
