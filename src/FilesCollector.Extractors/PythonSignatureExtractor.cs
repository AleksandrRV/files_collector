using FilesCollector.Core;
using FilesCollector.Core.Signatures;
using FilesCollector.Extractors.Python;

namespace FilesCollector.Extractors;

/// <summary>
/// Signatures of Python files (.py, .pyi, .pyw) in the form of a stub: imports (multi-line
/// ones on one line), classes with their methods nested inside, functions with decorators,
/// <c>async def</c> and multi-line signatures, module and class attributes — without bodies,
/// in source order.
/// </summary>
/// <remarks>
/// <para>
/// Built on an own lexer (<see cref="PyLexer"/>): strings (triple-quoted, f-strings with
/// their fields), comments and line continuations are read as Python reads them, blocks
/// follow indentation. Function bodies are never read: nested functions and locals do not
/// reach the output.
/// </para>
/// <para>
/// Names starting with <c>_</c> (not dunders: <c>__init__</c> is shown) are left out unless
/// <see cref="SignatureOptions.IncludePrivateMembers"/> is set, as for C# and TypeScript.
/// </para>
/// <para>
/// Malformed code never fails the extraction: what can be read is shown, with
/// <see cref="ReasonCodes.SignatureSyntaxWarning"/> when a string does not end or a bracket
/// has no pair. A file that declares nothing it shows is <see cref="ReasonCodes.SignatureEmpty"/>.
/// </para>
/// </remarks>
public sealed class PythonSignatureExtractor : ISignatureExtractor
{
    public const string ExtractorId = "python-v2";

    public bool CanHandle(string extension)
    {
        return extension.ToLowerInvariant() is ".py" or ".pyi" or ".pyw";
    }

    public SignatureExtractionResult Extract(string path, string source, SignatureOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            var (lines, hasErrors) = PyLexer.Tokenize(source);
            var content = PyOutlineParser.Parse(lines, options.IncludePrivateMembers);
            if (content.Length == 0)
            {
                return new SignatureExtractionResult(false, null, ExtractorId, ReasonCodes.SignatureEmpty);
            }

            return new SignatureExtractionResult(true, content, ExtractorId, hasErrors ? ReasonCodes.SignatureSyntaxWarning : null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new SignatureExtractionResult(false, null, ExtractorId, ReasonCodes.SignatureExtractionFailed);
        }
    }
}
