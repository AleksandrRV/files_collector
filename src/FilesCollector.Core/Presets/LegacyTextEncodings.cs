using FilesCollector.Core.Localization;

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

    private static readonly int[] CodePages = [SystemDefault, 1251, 866, 20866, 1252, 1250, 1253, 1254, 1255, 1256, 1257, 1258, 874, 932, 936, 949, 950, 437];

    /// <summary>The code pages with their names in the interface language (read again after a change of the language).</summary>
    public static IReadOnlyList<LegacyTextEncodingOption> Options =>
    [
        new(SystemDefault, CoreText.EncodingSystemDefault),
        new(1251, CoreText.EncodingCyrillicWindows),
        new(866, CoreText.EncodingCyrillicDos),
        new(20866, CoreText.EncodingCyrillicKoi8),
        new(1252, CoreText.EncodingWesternEuropean),
        new(1250, CoreText.EncodingCentralEuropean),
        new(1253, CoreText.EncodingGreek),
        new(1254, CoreText.EncodingTurkish),
        new(1255, CoreText.EncodingHebrew),
        new(1256, CoreText.EncodingArabic),
        new(1257, CoreText.EncodingBaltic),
        new(1258, CoreText.EncodingVietnamese),
        new(874, CoreText.EncodingThai),
        new(932, CoreText.EncodingJapanese),
        new(936, CoreText.EncodingChineseSimplified),
        new(949, CoreText.EncodingKorean),
        new(950, CoreText.EncodingChineseTraditional),
        new(437, CoreText.EncodingOemUnitedStates)
    ];

    public static bool IsSupported(int codePage)
    {
        return CodePages.Contains(codePage);
    }
}
