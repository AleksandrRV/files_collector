using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Presets;

namespace FilesCollector.Presentation.Localization;

/// <summary>
/// A choice of "Encoding of non-UTF-8 text": the code page and its name in the interface
/// language. The same objects stay in the list when the language changes, so the selection
/// of the drop-down list is kept; only <see cref="DisplayName"/> is read again.
/// </summary>
public sealed class EncodingChoice : ObservableObject
{
    private readonly int _systemCodePage;

    private EncodingChoice(int codePage, int systemCodePage)
    {
        CodePage = codePage;
        _systemCodePage = systemCodePage;
    }

    public int CodePage { get; }

    /// <summary>The name of the encoding; the first choice names the code page of this system.</summary>
    public string DisplayName => CodePage == LegacyTextEncodings.SystemDefault
        ? UiText.SystemDefaultEncoding(NameOf(_systemCodePage) ?? UiText.CodePageName(_systemCodePage))
        : NameOf(CodePage) ?? UiText.CodePageName(CodePage);

    /// <summary>Every supported encoding, the system default first.</summary>
    public static IReadOnlyList<EncodingChoice> Create(int systemCodePage)
    {
        return LegacyTextEncodings.Options.Select(option => new EncodingChoice(option.CodePage, systemCodePage)).ToList();
    }

    /// <summary>The language changed: <see cref="DisplayName"/> is read again.</summary>
    public void RefreshTexts()
    {
        OnPropertyChanged(nameof(DisplayName));
    }

    public override string ToString()
    {
        return DisplayName;
    }

    private static string? NameOf(int codePage)
    {
        return LegacyTextEncodings.Options.FirstOrDefault(option => option.CodePage == codePage)?.DisplayName;
    }
}
