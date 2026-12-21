using System.Resources;
using FilesCollector.Core;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Rules;

namespace FilesCollector.Presentation.Localization;

/// <summary>
/// The texts of the interface (<c>UiStrings.resx</c>, <c>UiStrings.ru.resx</c>) in the language
/// of <see cref="UiCulture"/>. The members for each text are generated into
/// <c>UiText.Generated.cs</c>; this part holds what is written by hand.
/// </summary>
public static partial class UiText
{
    public static ResourceManager Resources { get; } = new("FilesCollector.Presentation.Localization.UiStrings", typeof(UiText).Assembly);

    /// <summary>The text of <paramref name="key"/> for the window markup: an interface text, or a text of Core (such as <c>ScanRootAdvice</c>).</summary>
    public static string Get(string key)
    {
        return LocalizedText.TryGet(Resources, key) ?? LocalizedText.Get(CoreText.Resources, key);
    }

    /// <summary>The name of a collection mode as the interface shows it.</summary>
    public static string ModeName(CollectionMode mode)
    {
        return mode switch
        {
            CollectionMode.Full => ModeFull,
            CollectionMode.Signatures => ModeSignatures,
            CollectionMode.Listed => ModeListed,
            CollectionMode.Excluded => ModeExcluded,
            _ => mode.ToString()
        };
    }

    /// <summary>The name of the source of a rule (the "Source" column).</summary>
    public static string RuleSourceName(RuleSource source)
    {
        return source switch
        {
            RuleSource.System => RuleSourceSystem,
            RuleSource.Local => RuleSourceLocal,
            RuleSource.Inherited => RuleSourceInherited,
            RuleSource.Global => RuleSourceGlobal,
            _ => source.ToString()
        };
    }

    /// <summary>
    /// A sentence explaining a reason code, in the interface language. The manifest keeps
    /// the English sentences of <see cref="ReasonCodes.Describe"/> (decision 9).
    /// </summary>
    public static string ReasonDescription(string? code)
    {
        return code switch
        {
            ReasonCodes.BinaryFile => ReasonBinaryFile,
            ReasonCodes.PossibleSecret => ReasonPossibleSecret,
            ReasonCodes.ReadFailed => ReasonReadFailed,
            ReasonCodes.AccessDenied => ReasonAccessDenied,
            ReasonCodes.DecodeFailed => ReasonDecodeFailed,
            ReasonCodes.SizeLimit => ReasonSizeLimit,
            ReasonCodes.ExtensionDisabled => ReasonExtensionDisabled,
            ReasonCodes.ExcludedPattern => ReasonExcludedPattern,
            ReasonCodes.NotIncludedPattern => ReasonNotIncludedPattern,
            ReasonCodes.HiddenFile => ReasonHiddenFile,
            ReasonCodes.SystemFile => ReasonSystemFile,
            ReasonCodes.SignatureExtractorUnavailable => ReasonSignatureExtractorUnavailable,
            ReasonCodes.SignatureExtractionFailed => ReasonSignatureExtractionFailed,
            ReasonCodes.SignatureSyntaxWarning => ReasonSignatureSyntaxWarning,
            ReasonCodes.SignatureEmpty => ReasonSignatureEmpty,
            ReasonCodes.VcsMetadata => ReasonVcsMetadata,
            ReasonCodes.FileUnavailable => ReasonFileUnavailable,
            ReasonCodes.FileLink => ReasonFileLink,
            ReasonCodes.BinaryExtension => ReasonBinaryExtension,
            ReasonCodes.ContentOmitted => ReasonContentOmitted,
            ReasonCodes.DirectoryNotFound => ReasonDirectoryNotFound,
            ReasonCodes.DirectoryReadFailed => ReasonDirectoryReadFailed,
            ReasonCodes.InvalidPath => ReasonInvalidPath,
            _ => ReasonUnknown
        };
    }
}
