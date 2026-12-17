using System.Collections.Concurrent;
using System.Globalization;
using System.Runtime.InteropServices;
using FilesCollector.Core.Presets;

namespace FilesCollector.Infrastructure.Reporting;

/// <summary>
/// Turns the legacy code page of a preset (<see cref="ScanOptions.LegacyTextCodePage"/>) into
/// a strict decoder: invalid byte sequences throw instead of becoming replacement characters.
/// </summary>
public static class LegacyTextEncodingResolver
{
    private const int Utf8CodePage = 65001;
    private const int Utf16LittleEndianCodePage = 1200;
    private const int Utf16BigEndianCodePage = 1201;
    private const int WesternEuropeanCodePage = 1252;

    private static readonly ConcurrentDictionary<int, Encoding> Encodings = new();
    private static readonly Lazy<int> DetectedSystemCodePage = new(DetectSystemCodePage);

    static LegacyTextEncodingResolver()
    {
        Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
    }

    /// <summary>
    /// The ANSI code page of Windows ("language for non-Unicode programs"). When Windows uses
    /// UTF-8 for that setting (a beta option) or on other systems, the ANSI code page of the
    /// current culture is used, and Windows-1252 as the last resort.
    /// </summary>
    public static int SystemCodePage => DetectedSystemCodePage.Value;

    /// <summary>
    /// The strict encoding of <paramref name="codePage"/>; <see cref="LegacyTextEncodings.SystemDefault"/>
    /// and unsupported values mean <see cref="SystemCodePage"/>.
    /// </summary>
    public static Encoding GetEncoding(int codePage)
    {
        var effectiveCodePage = codePage != LegacyTextEncodings.SystemDefault && LegacyTextEncodings.IsSupported(codePage)
            ? codePage
            : SystemCodePage;
        return Encodings.GetOrAdd(
            effectiveCodePage,
            page => Encoding.GetEncoding(page, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback));
    }

    private static int DetectSystemCodePage()
    {
        if (OperatingSystem.IsWindows() && IsUsableLegacyCodePage(NativeMethods.GetACP()))
        {
            return NativeMethods.GetACP();
        }

        var cultureCodePage = CultureInfo.CurrentCulture.TextInfo.ANSICodePage;
        return IsUsableLegacyCodePage(cultureCodePage) ? cultureCodePage : WesternEuropeanCodePage;
    }

    private static bool IsUsableLegacyCodePage(int codePage)
    {
        if (codePage is <= 0 or Utf8CodePage or Utf16LittleEndianCodePage or Utf16BigEndianCodePage)
        {
            return false;
        }

        try
        {
            _ = Encoding.GetEncoding(codePage);
            return true;
        }
        catch (Exception exception) when (exception is ArgumentException or NotSupportedException)
        {
            return false;
        }
    }

    private static class NativeMethods
    {
        /// <summary>The ANSI code page of the system; available in every Windows version.</summary>
        [DllImport("kernel32.dll")]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        internal static extern int GetACP();
    }
}
