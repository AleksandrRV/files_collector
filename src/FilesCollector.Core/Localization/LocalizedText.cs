using System.Globalization;
using System.Resources;

namespace FilesCollector.Core.Localization;

/// <summary>
/// Reads the texts of a resource file in the language of <see cref="UiCulture"/>. Used by the
/// generated classes <c>CoreText</c> and <c>UiText</c>.
/// </summary>
/// <remarks>
/// A line break is stored as <c>\n</c> and returned as <see cref="Environment.NewLine"/>.
/// Arguments are formatted in the culture of Windows (<see cref="CultureInfo.CurrentCulture"/>),
/// like every number shown in the window; only the words follow the interface language.
/// </remarks>
public static class LocalizedText
{
    /// <summary>The text of <paramref name="key"/>; a missing text shows its key (and fails the tests).</summary>
    public static string Get(ResourceManager resources, string key)
    {
        return TryGet(resources, key) ?? key;
    }

    /// <summary>The text of <paramref name="key"/>, or <see langword="null"/> when the resources have no such text.</summary>
    public static string? TryGet(ResourceManager resources, string key)
    {
        ArgumentNullException.ThrowIfNull(resources);
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        var text = resources.GetString(key, UiCulture.Current);
        return text is null || Environment.NewLine == "\n" || !text.Contains('\n', StringComparison.Ordinal)
            ? text
            : text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace("\n", Environment.NewLine, StringComparison.Ordinal);
    }

    public static string Format(ResourceManager resources, string key, params object?[] arguments)
    {
        return string.Format(CultureInfo.CurrentCulture, Get(resources, key), arguments);
    }

    /// <summary>
    /// The plural form of <paramref name="baseKey"/> for <paramref name="count"/>: the key
    /// <c>baseKey_One</c>, <c>_Few</c>, <c>_Many</c> or <c>_Other</c>, chosen by the rules of the
    /// interface language. <c>{0}</c> in the text is the count.
    /// </summary>
    public static string Plural(ResourceManager resources, string baseKey, long count, params object?[] arguments)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        var form = PluralForm(UiCulture.Current, count);
        var key = $"{baseKey}_{form}";
        if (resources.GetString(key, UiCulture.Current) is null)
        {
            key = $"{baseKey}_Other";
        }

        return string.Format(CultureInfo.CurrentCulture, Get(resources, key), [count, .. arguments]);
    }

    /// <summary>
    /// The plural form of a whole number: English has One (1) and Other; Russian has One
    /// (1, 21, 101…), Few (2–4, 22–24…) and Many (0, 5–20, 25–30…).
    /// </summary>
    public static string PluralForm(CultureInfo culture, long count)
    {
        ArgumentNullException.ThrowIfNull(culture);
        var value = Math.Abs(count);
        if (culture.TwoLetterISOLanguageName == UiCulture.Russian)
        {
            var lastTwo = value % 100;
            var last = value % 10;
            if (last == 1 && lastTwo != 11)
            {
                return "One";
            }

            return last is >= 2 and <= 4 && lastTwo is < 12 or > 14 ? "Few" : "Many";
        }

        return value == 1 ? "One" : "Other";
    }
}
