using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Markup;
using FilesCollector.Core.Localization;
using FilesCollector.Presentation.Localization;

namespace FilesCollector.App;

/// <summary>
/// The interface texts for the window markup: <c>LocalizedStrings.Instance["Key"]</c>, read in
/// the language of <see cref="UiCulture"/>. When the language changes, every binding to it is
/// updated at once (the indexer reports a change).
/// </summary>
public sealed class LocalizedStrings : INotifyPropertyChanged
{
    private LocalizedStrings()
    {
        UiCulture.Changed += (_, _) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs("Item[]"));
    }

    public static LocalizedStrings Instance { get; } = new();

    public event PropertyChangedEventHandler? PropertyChanged;

    /// <summary>The text of <paramref name="key"/> from the interface texts (or those of Core).</summary>
    public string this[string key] => UiText.Get(key);
}

/// <summary>
/// <c>{app:Loc Key}</c> in XAML: a one-way binding to the text <c>Key</c> of the interface, so
/// the text follows a change of the language without a restart.
/// </summary>
[MarkupExtensionReturnType(typeof(object))]
public sealed class LocExtension : MarkupExtension
{
    public LocExtension()
    {
    }

    public LocExtension(string key)
    {
        Key = key;
    }

    [ConstructorArgument("key")]
    public string Key { get; set; } = string.Empty;

    public override object ProvideValue(IServiceProvider serviceProvider)
    {
        var binding = new Binding($"[{Key}]") { Source = LocalizedStrings.Instance, Mode = BindingMode.OneWay };
        return binding.ProvideValue(serviceProvider);
    }
}
