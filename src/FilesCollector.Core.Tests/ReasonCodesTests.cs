using System.Reflection;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Reason codes are part of the report and manifest format.</summary>
public sealed class ReasonCodesTests
{
    private static readonly Dictionary<string, string> AllCodes = typeof(ReasonCodes)
        .GetFields(BindingFlags.Public | BindingFlags.Static)
        .Where(field => field.IsLiteral && field.FieldType == typeof(string))
        .ToDictionary(field => field.Name, field => (string)field.GetRawConstantValue()!);

    [Fact]
    public void Published_values_do_not_change()
    {
        // Reports and manifests written by earlier versions contain these values.
        AllCodes.Should().BeEquivalentTo(new Dictionary<string, string>
        {
            [nameof(ReasonCodes.VcsMetadata)] = "vcs_metadata",
            [nameof(ReasonCodes.ExcludedPattern)] = "excluded_pattern",
            [nameof(ReasonCodes.NotIncludedPattern)] = "not_included_pattern",
            [nameof(ReasonCodes.HiddenFile)] = "hidden_file",
            [nameof(ReasonCodes.SystemFile)] = "system_file",
            [nameof(ReasonCodes.ExtensionDisabled)] = "extension_disabled",
            [nameof(ReasonCodes.FileUnavailable)] = "file_unavailable",
            [nameof(ReasonCodes.FileLink)] = "file_link",
            [nameof(ReasonCodes.SizeLimit)] = "size_limit",
            [nameof(ReasonCodes.BinaryExtension)] = "binary_extension",
            [nameof(ReasonCodes.BinaryFile)] = "binary_file",
            [nameof(ReasonCodes.CollectionModeExcluded)] = "collection_mode_excluded",
            [nameof(ReasonCodes.ContentOmitted)] = "content_omitted",
            [nameof(ReasonCodes.ReadFailed)] = "read_failed",
            [nameof(ReasonCodes.AccessDenied)] = "access_denied",
            [nameof(ReasonCodes.DecodeFailed)] = "decode_failed",
            [nameof(ReasonCodes.SignatureExtractorUnavailable)] = "signature_extractor_unavailable",
            [nameof(ReasonCodes.SignatureExtractionFailed)] = "signature_extraction_failed",
            [nameof(ReasonCodes.SignatureSyntaxWarning)] = "signature_syntax_warning",
            [nameof(ReasonCodes.SignatureEmpty)] = "signature_empty",
            [nameof(ReasonCodes.DirectoryNotFound)] = "directory_not_found",
            [nameof(ReasonCodes.DirectoryReadFailed)] = "directory_read_failed",
            [nameof(ReasonCodes.InvalidPath)] = "invalid_path",
            [nameof(ReasonCodes.PossibleSecret)] = "possible_secret",
        });
    }

    [Fact]
    public void Values_are_unique_snake_case()
    {
        AllCodes.Values.Should().OnlyHaveUniqueItems();
        AllCodes.Values.Should().AllSatisfy(code => code.Should().MatchRegex("^[a-z]+(_[a-z]+)*$"));
    }

    [Fact]
    public void Every_code_has_a_sentence_and_unknown_codes_get_the_general_one()
    {
        var general = ReasonCodes.Describe("something_new");

        ReasonCodes.Describe(null).Should().Be(general);
        AllCodes.Values.Should().AllSatisfy(code => ReasonCodes.Describe(code).Should().EndWith("."));
        AllCodes.Values.Where(code => code != ReasonCodes.CollectionModeExcluded)
            .Should().AllSatisfy(code => ReasonCodes.Describe(code).Should().NotBe(general, $"'{code}' needs its own explanation"));
        ReasonCodes.Describe(ReasonCodes.BinaryFile).Should().Be("The file contains binary data.");
    }
}
