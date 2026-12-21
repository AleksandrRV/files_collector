using System.Globalization;

namespace FilesCollector.Core.Localization;

/// <summary>
/// The language of the interface: English or Russian (decision 3). The text of reports stays
/// English whatever is chosen (decision 9); numbers and dates keep the format of Windows.
/// </summary>
/// <remarks>
/// <see cref="Current"/> starts as English, so code that never sets a language (tests, tools)
/// gets the English texts. The application sets it once at startup and again when the user
/// changes the language in Settings.
/// </remarks>
public static class UiCulture
{
    /// <summary>The stored value meaning "the language of Windows".</summary>
    public const string SystemLanguage = "";

    public const string English = "en";

    public const string Russian = "ru";

    private static volatile CultureInfo _current = CultureInfo.GetCultureInfo(English);

    /// <summary>The languages of the interface, in the order of the setting.</summary>
    public static IReadOnlyList<string> SupportedLanguages { get; } = [English, Russian];

    /// <summary>The culture the interface texts are read in.</summary>
    public static CultureInfo Current => _current;

    /// <summary>Raised on the thread that changed the language, after the change.</summary>
    public static event EventHandler? Changed;

    /// <summary>
    /// The language for a stored setting: <c>en</c> or <c>ru</c> as stored; anything else (the
    /// default, an empty or unknown value) follows Windows — Russian for a Russian Windows,
    /// English for every other.
    /// </summary>
    public static string Resolve(string? setting, CultureInfo windowsUiCulture)
    {
        ArgumentNullException.ThrowIfNull(windowsUiCulture);
        var stored = setting?.Trim().ToLowerInvariant();
        if (stored is English or Russian)
        {
            return stored;
        }

        return string.Equals(windowsUiCulture.TwoLetterISOLanguageName, Russian, StringComparison.OrdinalIgnoreCase) ? Russian : English;
    }

    /// <summary>Switches the interface to <paramref name="language"/> (<c>en</c> or <c>ru</c>).</summary>
    /// <returns>Whether the language changed.</returns>
    public static bool Set(string language)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        if (!SupportedLanguages.Contains(language))
        {
            throw new ArgumentOutOfRangeException(nameof(language), language, "The language is not supported.");
        }

        if (string.Equals(_current.Name, language, StringComparison.Ordinal))
        {
            return false;
        }

        _current = CultureInfo.GetCultureInfo(language);
        Changed?.Invoke(null, EventArgs.Empty);
        return true;
    }
}
