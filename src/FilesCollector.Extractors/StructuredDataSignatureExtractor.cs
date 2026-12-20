using System.Text;
using FilesCollector.Core;
using FilesCollector.Core.Signatures;
using FilesCollector.Extractors.Structured;

namespace FilesCollector.Extractors;

/// <summary>
/// Signatures of JSON (.json, .jsonc, .json5) and YAML (.yaml, .yml) files: the structure of
/// keys and value types, never the values (they may be secrets). The items of an array merge
/// into one shape — a key missing from some items is marked <c>?</c> — so an array of any
/// length takes a few lines. YAML documents are separated by <c>---</c>.
/// </summary>
/// <remarks>
/// <para>
/// JSON is read tolerantly: comments and trailing commas are fine in any file. YAML is read
/// structurally by an own reader (no package): mappings, sequences, several documents, flow
/// collections, anchors and merge keys; block scalars are skipped.
/// </para>
/// <para>
/// The outline is no longer JSON or YAML, so the report shows it in a <c>text</c> block.
/// Malformed content never fails the extraction: what can be read is shown, with
/// <see cref="ReasonCodes.SignatureSyntaxWarning"/>. A file without a value (empty, comments
/// only) is <see cref="ReasonCodes.SignatureEmpty"/>.
/// </para>
/// </remarks>
public sealed class StructuredDataSignatureExtractor : ISignatureExtractor
{
    public const string JsonExtractorId = "json-structure-v2";
    public const string YamlExtractorId = "yaml-structure-v2";
    public const string OutlineLanguage = "text";

    public bool CanHandle(string extension)
    {
        return IsJson(extension) || IsYaml(extension);
    }

    public SignatureExtractionResult Extract(string path, string source, SignatureOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        var isYaml = IsYaml(Path.GetExtension(path ?? string.Empty));
        var extractorId = isYaml ? YamlExtractorId : JsonExtractorId;
        try
        {
            var output = new StringBuilder();
            bool hasErrors;
            if (isYaml)
            {
                var (documents, yamlErrors) = YamlShapeReader.Read(source);
                hasErrors = yamlErrors;
                for (var index = 0; index < documents.Count; index++)
                {
                    if (index > 0)
                    {
                        output.Append("---\n");
                    }

                    DataShapeWriter.Write(documents[index], output);
                }
            }
            else
            {
                var (shape, jsonErrors) = JsonShapeReader.Read(source);
                hasErrors = jsonErrors;
                if (shape is not null)
                {
                    DataShapeWriter.Write(shape, output);
                }
            }

            if (output.Length == 0)
            {
                return new SignatureExtractionResult(false, null, extractorId, ReasonCodes.SignatureEmpty);
            }

            return new SignatureExtractionResult(true, output.ToString(), extractorId, hasErrors ? ReasonCodes.SignatureSyntaxWarning : null)
            {
                Language = OutlineLanguage
            };
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new SignatureExtractionResult(false, null, extractorId, ReasonCodes.SignatureExtractionFailed);
        }
    }

    private static bool IsJson(string extension)
    {
        return extension.ToLowerInvariant() is ".json" or ".jsonc" or ".json5";
    }

    private static bool IsYaml(string extension)
    {
        return extension.ToLowerInvariant() is ".yaml" or ".yml";
    }
}
