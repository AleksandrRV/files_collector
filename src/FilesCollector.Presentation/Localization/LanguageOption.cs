using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Localization;

namespace FilesCollector.Presentation.Localization;

/// <summary>
/// A choice of "Interface language": the stored value (<see cref="UiCulture.SystemLanguage"/>,
/// <c>en</c> or <c>ru</c>) and its name. English and Russian are named in their own language,
/// as language lists usually do; the Windows choice names the language it gives.
/// </summary>
public sealed class LanguageOption : ObservableObject
{
    private readonly Func<string> _systemLanguage;

    internal LanguageOption(string value, Func<string> systemLanguage)
    {
        Value = value;
        _systemLanguage = systemLanguage;
    }

    /// <summary>The stored value: empty for the language of Windows, otherwise <c>en</c> or <c>ru</c>.</summary>
    public string Value { get; }

    public string Name => Value switch
    {
        UiCulture.English => UiText.LanguageEnglish,
        UiCulture.Russian => UiText.LanguageRussian,
        _ => UiText.LanguageSystem(NameOf(_systemLanguage()))
    };

    /// <summary>The name of <paramref name="language"/> (<c>en</c> or <c>ru</c>) in its own language.</summary>
    public static string NameOf(string language)
    {
        return language == UiCulture.Russian ? UiText.LanguageRussian : UiText.LanguageEnglish;
    }

    /// <summary>The language changed: <see cref="Name"/> is read again.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(Name));
    }

    public override string ToString()
    {
        return Name;
    }
}
