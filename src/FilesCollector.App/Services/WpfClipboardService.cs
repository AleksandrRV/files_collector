using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using FilesCollector.Presentation.Services;

namespace FilesCollector.App.Services;

/// <summary>
/// The Windows clipboard, written with the Win32 clipboard functions: one quick attempt
/// that fails at once when another program (a clipboard manager, a remote desktop client)
/// holds the clipboard. The caller waits and tries again without blocking the window
/// (<see cref="FilesCollector.Presentation.ReportClipboard"/>).
/// </summary>
/// <remarks>
/// WPF's <see cref="Clipboard.SetText(string)"/> retries internally for about a second on
/// the UI thread, so a busy clipboard froze the window; it is used only when the main
/// window has no handle yet. The text is handed to Windows as <c>CF_UNICODETEXT</c>, which
/// Windows converts for programs that ask for ANSI text; it stays on the clipboard after
/// the program exits.
/// </remarks>
internal sealed class WpfClipboardService : IClipboardService
{
    private const int CopyChunkLength = 1 << 16;

    public bool TrySetText(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        var owner = GetOwnerWindowHandle();
        if (owner == IntPtr.Zero)
        {
            return TrySetTextWithWpf(text);
        }

        var memory = CopyToGlobalMemory(text);
        if (memory == IntPtr.Zero)
        {
            return false;
        }

        if (!NativeMethods.OpenClipboard(owner))
        {
            _ = NativeMethods.GlobalFree(memory);
            return false;
        }

        try
        {
            if (!NativeMethods.EmptyClipboard() || NativeMethods.SetClipboardData(NativeMethods.CfUnicodeText, memory) == IntPtr.Zero)
            {
                _ = NativeMethods.GlobalFree(memory);
                return false;
            }

            // The memory belongs to the system now.
            return true;
        }
        finally
        {
            _ = NativeMethods.CloseClipboard();
        }
    }

    /// <summary>
    /// The clipboard must be opened for a window: with no window, Windows lets the copy
    /// fail after the clipboard has been emptied.
    /// </summary>
    private static IntPtr GetOwnerWindowHandle()
    {
        return Application.Current?.MainWindow is { } window ? new WindowInteropHelper(window).Handle : IntPtr.Zero;
    }

    /// <summary>The text with a terminating NUL in movable global memory; zero when there is not enough memory.</summary>
    private static IntPtr CopyToGlobalMemory(string text)
    {
        var byteCount = checked(((long)text.Length + 1) * sizeof(char));
        var memory = NativeMethods.GlobalAlloc(NativeMethods.GmemMoveable, checked((nuint)byteCount));
        if (memory == IntPtr.Zero)
        {
            return IntPtr.Zero;
        }

        var pointer = NativeMethods.GlobalLock(memory);
        if (pointer == IntPtr.Zero)
        {
            _ = NativeMethods.GlobalFree(memory);
            return IntPtr.Zero;
        }

        try
        {
            // In chunks: a whole copy of a large report as a char array would double the memory.
            var buffer = new char[Math.Min(text.Length, CopyChunkLength)];
            for (var offset = 0; offset < text.Length; offset += buffer.Length)
            {
                var count = Math.Min(buffer.Length, text.Length - offset);
                text.CopyTo(offset, buffer, 0, count);
                Marshal.Copy(buffer, 0, IntPtr.Add(pointer, checked(offset * sizeof(char))), count);
            }

            Marshal.WriteInt16(pointer, checked(text.Length * sizeof(char)), 0);
        }
        finally
        {
            // False with no error once the lock count reaches zero; nothing to handle.
            _ = NativeMethods.GlobalUnlock(memory);
        }

        return memory;
    }

    private static bool TrySetTextWithWpf(string text)
    {
        try
        {
            Clipboard.SetText(text);
            return true;
        }
        catch (ExternalException)
        {
            return false;
        }
    }
}
