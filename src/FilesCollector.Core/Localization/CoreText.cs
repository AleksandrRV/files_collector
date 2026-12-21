using System.Resources;

namespace FilesCollector.Core.Localization;

/// <summary>
/// The texts of Core shown in the interface (<c>CoreStrings.resx</c>, <c>CoreStrings.ru.resx</c>):
/// validation messages, warnings about a scan root, descriptions of secrets, names of code
/// pages. The text of reports and manifests stays English and is not here (decision 9). The
/// members for each text are generated into <c>CoreText.Generated.cs</c>.
/// </summary>
public static partial class CoreText
{
    public static ResourceManager Resources { get; } = new("FilesCollector.Core.Localization.CoreStrings", typeof(CoreText).Assembly);
}
