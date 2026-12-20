using FilesCollector.Core;
using FilesCollector.Core.Signatures;
using FilesCollector.Extractors.JavaScript;

namespace FilesCollector.Extractors;

/// <summary>
/// Signatures of JavaScript and TypeScript files (.js, .cjs, .mjs, .jsx, .ts, .mts, .cts, .tsx,
/// .d.ts): imports and exports, functions and overloads, classes with their members (methods
/// indented inside the class), arrow functions with their parameters, interfaces, types,
/// enums, namespaces, decorators, <c>module.exports</c> and Express-like routes — without
/// bodies.
/// </summary>
/// <remarks>
/// <para>
/// Built on an own lexer (<see cref="JsLexer"/>): strings, template literals, regular
/// expressions, comments and JSX are single tokens, so nothing inside them is taken for
/// code. Only the top level, namespaces and class bodies are read; locals of functions never
/// reach the output.
/// </para>
/// <para>
/// TypeScript <c>private</c> members and <c>#private</c> members are left out unless
/// <see cref="SignatureOptions.IncludePrivateMembers"/> is set, as for C#.
/// </para>
/// <para>
/// Malformed code never fails the extraction: what can be read is shown, with
/// <see cref="ReasonCodes.SignatureSyntaxWarning"/> when a string, comment or template does
/// not end or a bracket has no pair. A file that declares nothing is
/// <see cref="ReasonCodes.SignatureEmpty"/>.
/// </para>
/// </remarks>
public sealed class JavaScriptTypeScriptSignatureExtractor : ISignatureExtractor
{
    public const string ExtractorId = "javascript-typescript-v2";

    private static readonly HashSet<string> Extensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".js", ".cjs", ".mjs", ".ts", ".mts", ".cts", ".tsx", ".jsx"
    };

    public bool CanHandle(string extension)
    {
        return Extensions.Contains(extension);
    }

    public SignatureExtractionResult Extract(string path, string source, SignatureOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            var extension = Path.GetExtension(path ?? string.Empty);
            var isTypeScript = extension.ToLowerInvariant() is ".ts" or ".mts" or ".cts" or ".tsx";
            // In .ts files "<T>x" is a type assertion, never JSX.
            var allowJsx = extension.ToLowerInvariant() is not (".ts" or ".mts" or ".cts");
            var (tokens, lexerErrors) = JsLexer.Tokenize(source, allowJsx, isTypeScript);
            var (content, unbalanced) = JsOutlineParser.Parse(tokens, options.IncludePrivateMembers);
            if (content.Length == 0)
            {
                return new SignatureExtractionResult(false, null, ExtractorId, ReasonCodes.SignatureEmpty);
            }

            return new SignatureExtractionResult(true, content, ExtractorId, lexerErrors || unbalanced ? ReasonCodes.SignatureSyntaxWarning : null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            return new SignatureExtractionResult(false, null, ExtractorId, ReasonCodes.SignatureExtractionFailed);
        }
    }
}
