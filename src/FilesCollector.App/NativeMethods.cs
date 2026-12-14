using System.Runtime.InteropServices;

namespace FilesCollector.App;

/// <summary>
/// Windows functions for bringing a window to the front. All of them exist in every Windows 10 and 11.
/// </summary>
internal static class NativeMethods
{
    /// <summary>ShowWindow command: restores a minimized window to its previous state, maximized included.</summary>
    internal const int SwRestore = 9;

    /// <summary>
    /// Lets the given process take the foreground. Only a process that may take the foreground
    /// itself (for example, one just started by the user) can pass the right on.
    /// </summary>
    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AllowSetForegroundWindow(int processId);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool IsIconic(IntPtr windowHandle);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool ShowWindow(IntPtr windowHandle, int command);

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool SetForegroundWindow(IntPtr windowHandle);

    /// <summary>
    /// Returns the window's most recently active owned window (an open dialog or message box),
    /// or the window itself when it owns none.
    /// </summary>
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern IntPtr GetLastActivePopup(IntPtr windowHandle);
}
