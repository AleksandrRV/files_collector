using System.Runtime.InteropServices;

namespace FilesCollector.UiTests;

/// <summary>Reads the clipboard the way another program does after "Copy to clipboard".</summary>
internal static class NativeMethods
{
    /// <summary>Clipboard format: UTF-16 text ending with NUL.</summary>
    private const uint CfUnicodeText = 13;

    /// <summary>The text on the clipboard; null when there is none or the clipboard stays busy.</summary>
    public static string? ReadClipboardText()
    {
        // Another program (the application itself, right after copying) may hold the clipboard for a moment.
        for (var attempt = 0; attempt < 20; attempt++)
        {
            if (!OpenClipboard(IntPtr.Zero))
            {
                Thread.Sleep(50);
                continue;
            }

            try
            {
                if (!IsClipboardFormatAvailable(CfUnicodeText))
                {
                    return null;
                }

                var handle = GetClipboardData(CfUnicodeText);
                var pointer = handle == IntPtr.Zero ? IntPtr.Zero : GlobalLock(handle);
                if (pointer == IntPtr.Zero)
                {
                    return null;
                }

                try
                {
                    return Marshal.PtrToStringUni(pointer);
                }
                finally
                {
                    _ = GlobalUnlock(handle);
                }
            }
            finally
            {
                _ = CloseClipboard();
            }
        }

        return null;
    }

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool OpenClipboard(IntPtr newOwner);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GetClipboardData(uint format);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern IntPtr GlobalLock(IntPtr memory);

    [DllImport("kernel32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalUnlock(IntPtr memory);
}
