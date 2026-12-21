using System.Runtime.InteropServices;

namespace FilesCollector.App;

/// <summary>
/// Windows functions for bringing a window to the front, the clipboard, the title bar color
/// and the message sound. All of them exist in every Windows 10 and 11; the title bar
/// attribute is used only on builds that know it.
/// </summary>
internal static class NativeMethods
{
    /// <summary>Clipboard format: UTF-16 text ending with NUL.</summary>
    internal const uint CfUnicodeText = 13;

    /// <summary>GlobalAlloc flag: movable memory, as the clipboard requires.</summary>
    internal const uint GmemMoveable = 0x0002;

    /// <summary>MessageBeep sounds: the same as the system message boxes play.</summary>
    internal const uint MbIconError = 0x10;
    internal const uint MbIconQuestion = 0x20;
    internal const uint MbIconWarning = 0x30;
    internal const uint MbIconInformation = 0x40;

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

    /// <summary>Plays the sound of a message of this kind (<c>MB_ICON…</c>).</summary>
    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool MessageBeep(uint type);

    /// <summary>Sets a window attribute such as the dark title bar; returns an HRESULT (failures are harmless).</summary>
    [DllImport("dwmapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern int DwmSetWindowAttribute(IntPtr windowHandle, int attribute, ref int value, int size);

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

    /// <summary>Opens the clipboard for the window; fails at once while another program has it open.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool OpenClipboard(IntPtr newOwnerWindowHandle);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool CloseClipboard();

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool EmptyClipboard();

    /// <summary>Hands the memory to the clipboard; on success the system owns it.</summary>
    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern IntPtr SetClipboardData(uint format, IntPtr memoryHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern IntPtr GlobalAlloc(uint flags, UIntPtr byteCount);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern IntPtr GlobalLock(IntPtr memoryHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool GlobalUnlock(IntPtr memoryHandle);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern IntPtr GlobalFree(IntPtr memoryHandle);
}
