namespace FilesCollector.Core.Presets;

/// <param name="CodePage">The Windows code page; <see cref="LegacyTextEncodings.SystemDefault"/> for the system setting.</param>
/// <param name="DisplayName">The name shown in the preset settings.</param>
public sealed record LegacyTextEncodingOption(int CodePage, string DisplayName);

/// <summary>
/// Code pages for text files that are neither UTF-8 nor UTF-16 (files written by older
/// Windows programs). The report writer tries UTF-8 first and uses the code page of the
/// preset only for files that are not valid UTF-8.
/// </summary>
public static class LegacyTextEncodings
{
    /// <summary>
    /// The ANSI code page of Windows (the "language for non-Unicode programs" setting):
    /// Windows-1251 on a Russian system, Windows-1252 on a Western European one.
    /// </summary>
    public const int SystemDefault = 0;

    public static IReadOnlyList<LegacyTextEncodingOption> Options { get; } =
    [
        new(SystemDefault, "System default"),
        new(1251, "Cyrillic (Windows-1251)"),
        new(866, "Cyrillic DOS (CP866)"),
        new(20866, "Cyrillic (KOI8-R)"),
        new(1252, "Western European (Windows-1252)"),
        new(1250, "Central European (Windows-1250)"),
        new(1253, "Greek (Windows-1253)"),
        new(1254, "Turkish (Windows-1254)"),
        new(1255, "Hebrew (Windows-1255)"),
        new(1256, "Arabic (Windows-1256)"),
        new(1257, "Baltic (Windows-1257)"),
        new(1258, "Vietnamese (Windows-1258)"),
        new(874, "Thai (Windows-874)"),
        new(932, "Japanese (Shift_JIS)"),
        new(936, "Chinese Simplified (GBK)"),
        new(949, "Korean (Windows-949)"),
        new(950, "Chinese Traditional (Big5)"),
        new(437, "OEM United States (CP437)")
    ];

    public static bool IsSupported(int codePage)
    {
        return Options.Any(option => option.CodePage == codePage);
    }
}
