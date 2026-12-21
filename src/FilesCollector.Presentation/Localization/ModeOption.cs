using CommunityToolkit.Mvvm.ComponentModel;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Rules;

namespace FilesCollector.Presentation.Localization;

/// <summary>
/// A collection mode as a choice of a drop-down list: the value and its name in the interface
/// language. The name follows a change of the language.
/// </summary>
public sealed class ModeOption : ObservableObject
{
    static ModeOption()
    {
        UiCulture.Changed += (_, _) =>
        {
            foreach (var option in All)
            {
                option.OnPropertyChanged(nameof(Name));
            }
        };
    }

    private ModeOption(CollectionMode mode)
    {
        Mode = mode;
    }

    /// <summary>Every mode, in the order of the enumeration (Full, Signatures, Listed, Excluded).</summary>
    public static IReadOnlyList<ModeOption> All { get; } = Enum.GetValues<CollectionMode>().Select(mode => new ModeOption(mode)).ToList();

    public CollectionMode Mode { get; }

    public string Name => UiText.ModeName(Mode);

    public override string ToString()
    {
        return Name;
    }
}
