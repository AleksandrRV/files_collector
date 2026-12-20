using System.Text;
using FilesCollector.Core;
using FilesCollector.Core.Signatures;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using static Microsoft.CodeAnalysis.CSharp.SyntaxFactory;

namespace FilesCollector.Extractors;

/// <summary>
/// The signatures of a C# file: its declarations without bodies, built from the Roslyn
/// syntax tree.
/// </summary>
/// <remarks>
/// <para>
/// Every declaration is rebuilt from its syntax nodes: a method keeps its attributes,
/// modifiers, type parameters, parameters (with default values) and constraints and loses
/// its body; a property or event keeps its accessors without their bodies; a field keeps
/// its value only when it is a constant. Nothing is cut out of the text, so a <c>{</c> in an
/// attribute (<c>[HttpGet("{id}")]</c>) or a default value (<c>"{0}"</c>) stays as written.
/// Comments and preprocessor lines are left out; the result is formatted the same way
/// whatever the formatting of the file.
/// </para>
/// <para>
/// Visibility follows the language: a member without an access modifier gets the default
/// of its place — public in an interface or enum, internal for a type of a namespace,
/// private in a class, struct or record. Private members (and file-local types, static
/// constructors and finalizers) are left out unless
/// <see cref="SignatureOptions.IncludePrivateMembers"/> is set; explicit interface
/// implementations belong to the interface and are kept. Accessors are shown as declared
/// (<c>{ get; private set; }</c>).
/// </para>
/// <para>
/// Of the top-level statements of a program, the endpoints of a minimal API
/// (<c>app.MapGet(...)</c> and the other <c>Map…</c> calls, with their chained calls) are
/// kept, with the bodies of their handlers left out; local functions keep their
/// signatures. A file with syntax errors gives the declarations Roslyn could read, with
/// <see cref="ReasonCodes.SignatureSyntaxWarning"/>.
/// </para>
/// </remarks>
public sealed partial class CSharpSignatureExtractor : ISignatureExtractor
{
    /// <summary>Names the extractor and its output format in the report and the manifest.</summary>
    public const string ExtractorId = "csharp-roslyn-v2";

    private const string IndentUnit = "    ";

    // The newest syntax: a file of a new project must not read as broken.
    private static readonly CSharpParseOptions ParseOptions = CSharpParseOptions.Default
        .WithLanguageVersion(LanguageVersion.Preview)
        .WithDocumentationMode(DocumentationMode.None);

    private static readonly SyntaxToken Semicolon = Token(SyntaxKind.SemicolonToken);

    public bool CanHandle(string extension)
    {
        return string.Equals(extension, ".cs", StringComparison.OrdinalIgnoreCase);
    }

    public SignatureExtractionResult Extract(string path, string source, SignatureOptions options)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(options);
        try
        {
            var tree = CSharpSyntaxTree.ParseText(source, ParseOptions, path);
            var root = tree.GetCompilationUnitRoot();
            var content = new SignatureWriter(options.IncludePrivateMembers).Write(root);
            if (content.Length == 0)
            {
                return new SignatureExtractionResult(false, null, ExtractorId, ReasonCodes.SignatureEmpty);
            }

            var hasErrors = tree.GetDiagnostics().Any(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error);
            return new SignatureExtractionResult(true, content, ExtractorId, hasErrors ? ReasonCodes.SignatureSyntaxWarning : null);
        }
        catch (Exception exception) when (exception is not OutOfMemoryException)
        {
            // A file Roslyn cannot handle is listed instead of failing the report.
            return new SignatureExtractionResult(false, null, ExtractorId, ReasonCodes.SignatureExtractionFailed);
        }
    }

    /// <summary>Turns a compilation unit into the text of its signatures.</summary>
    private sealed class SignatureWriter(bool includePrivate)
    {
        private readonly StringBuilder _text = new();

        public string Write(CompilationUnitSyntax root)
        {
            // Extern aliases, usings and assembly attributes, as one block.
            var header = root.WithMembers(default).WithEndOfFileToken(Token(SyntaxKind.EndOfFileToken));
            WriteBlock(Format(header), string.Empty);
            WriteMembers(root.Members, string.Empty);
            return _text.Length == 0 ? string.Empty : _text.ToString().TrimEnd('\n') + "\n";
        }

        /// <summary>The members of a compilation unit, a namespace or a type, a blank line between declarations.</summary>
        private void WriteMembers(SyntaxList<MemberDeclarationSyntax> members, string indent)
        {
            var statements = new List<MemberDeclarationSyntax>();
            foreach (var member in members)
            {
                if (member is GlobalStatementSyntax statement)
                {
                    if (TransformStatement(statement) is { } kept)
                    {
                        statements.Add(kept);
                    }

                    continue;
                }

                // The top-level statements kept so far, as one group.
                WriteStatements(statements, indent);
                switch (member)
                {
                    case FileScopedNamespaceDeclarationSyntax fileScoped:
                        WriteBlock($"namespace {Format(fileScoped.Name)};", indent);
                        WriteBlock(Format(UsingsOf(fileScoped)), indent);
                        WriteMembers(fileScoped.Members, indent);
                        break;
                    case NamespaceDeclarationSyntax block:
                        WriteNamespace(block, indent);
                        break;
                    default:
                        if (Transform(member) is { } declaration)
                        {
                            WriteBlock(Format(declaration), indent);
                        }

                        break;
                }
            }

            WriteStatements(statements, indent);
        }

        private void WriteNamespace(NamespaceDeclarationSyntax block, string indent)
        {
            var inner = new SignatureWriter(includePrivate);
            inner.WriteBlock(Format(UsingsOf(block)), string.Empty);
            inner.WriteMembers(block.Members, string.Empty);
            if (inner._text.Length == 0)
            {
                // Nothing to show inside: the namespace is left out.
                return;
            }

            var body = inner._text.ToString().TrimEnd('\n');
            var lines = new StringBuilder();
            lines.Append("namespace ").Append(Format(block.Name)).Append('\n').Append("{\n");
            foreach (var line in body.Split('\n'))
            {
                lines.Append(line.Length == 0 ? string.Empty : IndentUnit + line).Append('\n');
            }

            lines.Append('}');
            WriteBlock(lines.ToString(), indent);
        }

        private void WriteStatements(List<MemberDeclarationSyntax> statements, string indent)
        {
            if (statements.Count == 0)
            {
                return;
            }

            WriteBlock(string.Join('\n', statements.Select(Format)), indent);
            statements.Clear();
        }

        /// <summary>Adds a block of lines, indented, after a blank line.</summary>
        private void WriteBlock(string block, string indent)
        {
            if (string.IsNullOrWhiteSpace(block))
            {
                return;
            }

            if (_text.Length > 0)
            {
                _text.Append('\n');
            }

            foreach (var line in block.Split('\n'))
            {
                _text.Append(line.Length == 0 ? string.Empty : indent + line).Append('\n');
            }
        }

        /// <summary>The usings of a namespace as their own lines (empty when there are none).</summary>
        private static CompilationUnitSyntax UsingsOf(BaseNamespaceDeclarationSyntax namespaceDeclaration)
        {
            return CompilationUnit()
                .WithExterns(namespaceDeclaration.Externs)
                .WithUsings(namespaceDeclaration.Usings);
        }

        /// <summary>The declaration without bodies, or null when it is not shown.</summary>
        private MemberDeclarationSyntax? Transform(MemberDeclarationSyntax member)
        {
            if (member is IncompleteMemberSyntax || !IsShown(member))
            {
                return null;
            }

            return member switch
            {
                TypeDeclarationSyntax type => type.WithMembers(List(type.Members.Select(Transform).OfType<MemberDeclarationSyntax>())),
                EnumDeclarationSyntax or DelegateDeclarationSyntax => member,
                MethodDeclarationSyntax method => method.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon),
                ConstructorDeclarationSyntax constructor => constructor.WithInitializer(null).WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon),
                DestructorDeclarationSyntax destructor => destructor.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon),
                OperatorDeclarationSyntax @operator => @operator.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon),
                ConversionOperatorDeclarationSyntax conversion => conversion.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon),
                PropertyDeclarationSyntax property => property.ExpressionBody is null
                    ? property.WithAccessorList(StripAccessors(property.AccessorList)).WithInitializer(null).WithSemicolonToken(default)
                    : property.WithExpressionBody(null).WithSemicolonToken(default).WithAccessorList(GetOnly()),
                IndexerDeclarationSyntax indexer => indexer.ExpressionBody is null
                    ? indexer.WithAccessorList(StripAccessors(indexer.AccessorList))
                    : indexer.WithExpressionBody(null).WithSemicolonToken(default).WithAccessorList(GetOnly()),
                EventDeclarationSyntax @event => @event.WithAccessorList(StripAccessors(@event.AccessorList)),
                EventFieldDeclarationSyntax eventField => eventField.WithDeclaration(WithoutValues(eventField.Declaration)),
                FieldDeclarationSyntax field => field.Modifiers.Any(SyntaxKind.ConstKeyword) ? field : field.WithDeclaration(WithoutValues(field.Declaration)),
                _ => null
            };
        }

        /// <summary>
        /// The visibility policy: everything that is not private, by the language's defaults
        /// for members written without an access modifier; with private members, everything.
        /// </summary>
        private bool IsShown(MemberDeclarationSyntax member)
        {
            if (includePrivate)
            {
                return true;
            }

            var modifiers = member.Modifiers;
            if (modifiers.Any(SyntaxKind.PublicKeyword) || modifiers.Any(SyntaxKind.ProtectedKeyword) || modifiers.Any(SyntaxKind.InternalKeyword))
            {
                // Also "protected internal" and "private protected": derived types see them.
                return true;
            }

            if (modifiers.Any(SyntaxKind.PrivateKeyword) || modifiers.Any(SyntaxKind.FileKeyword))
            {
                return false;
            }

            return member switch
            {
                EnumMemberDeclarationSyntax => true,
                // A static constructor and a finalizer have no access: the runtime calls them.
                ConstructorDeclarationSyntax constructor when constructor.Modifiers.Any(SyntaxKind.StaticKeyword) => false,
                DestructorDeclarationSyntax => false,
                // Interface members are public by default.
                _ when member.Parent is InterfaceDeclarationSyntax => true,
                // A type of a namespace is internal by default; a nested type is private.
                BaseTypeDeclarationSyntax or DelegateDeclarationSyntax => member.Parent is BaseNamespaceDeclarationSyntax or CompilationUnitSyntax,
                // An explicit interface implementation is reached through its interface.
                MethodDeclarationSyntax { ExplicitInterfaceSpecifier: not null } => true,
                BasePropertyDeclarationSyntax { ExplicitInterfaceSpecifier: not null } => true,
                _ => false
            };
        }

        /// <summary>
        /// A top-level statement kept in the signatures: an endpoint of a minimal API (a
        /// <c>Map…</c> call) with the bodies of its handlers left out, or a local function
        /// without its body. Null for any other statement.
        /// </summary>
        private static GlobalStatementSyntax? TransformStatement(GlobalStatementSyntax statement)
        {
            switch (statement.Statement)
            {
                case LocalFunctionStatementSyntax function:
                    return statement.WithStatement(function.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon));
                case ExpressionStatementSyntax or LocalDeclarationStatementSyntax when MapsEndpoint(statement.Statement):
                    return (GlobalStatementSyntax)new HandlerBodyRemover().Visit(statement);
                default:
                    return null;
            }
        }

        private static bool MapsEndpoint(StatementSyntax statement)
        {
            return statement.DescendantNodes(node => node is not AnonymousFunctionExpressionSyntax)
                .OfType<InvocationExpressionSyntax>()
                .Any(invocation => invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: var name } &&
                    name.StartsWith("Map", StringComparison.Ordinal));
        }

        private static AccessorListSyntax? StripAccessors(AccessorListSyntax? accessors)
        {
            return accessors?.WithAccessors(List(accessors.Accessors.Select(accessor =>
                accessor.WithBody(null).WithExpressionBody(null).WithSemicolonToken(Semicolon))));
        }

        /// <summary><c>{ get; }</c>, for a property or indexer written as <c>=> expression</c>.</summary>
        private static AccessorListSyntax GetOnly()
        {
            return AccessorList(SingletonList(AccessorDeclaration(SyntaxKind.GetAccessorDeclaration).WithSemicolonToken(Semicolon)));
        }

        private static VariableDeclarationSyntax WithoutValues(VariableDeclarationSyntax declaration)
        {
            return declaration.WithVariables(SeparatedList(declaration.Variables.Select(variable => variable.WithInitializer(null))));
        }

        /// <summary>
        /// The node as text: without comments and preprocessor lines, with uniform spacing,
        /// without blank lines (Roslyn puts them after some members only), an empty body as
        /// <c>{ }</c>, lines ending in "\n".
        /// </summary>
        private static string Format(SyntaxNode node)
        {
            var withoutTrivia = node.ReplaceTokens(node.DescendantTokens(), (_, token) => token.WithLeadingTrivia().WithTrailingTrivia());
            var text = withoutTrivia.NormalizeWhitespace(IndentUnit, "\n").ToFullString().Trim();
            text = BlankLines().Replace(text, "\n");
            text = ConversionOperatorSpace().Replace(text, "$1(");
            return EmptyBody().Replace(text, " { }");
        }
    }

    [GeneratedRegex(@"\n[ ]*\n")]
    private static partial Regex BlankLines();

    /// <summary>Roslyn writes "operator string (": the parameter list belongs to the name.</summary>
    [GeneratedRegex(@"(\boperator [^\s(]+) \(")]
    private static partial Regex ConversionOperatorSpace();

    /// <summary>An opening brace on its own line and the closing one right below it.</summary>
    [GeneratedRegex(@"\n([ ]*)\{\n\1\}")]
    private static partial Regex EmptyBody();

    /// <summary>Leaves out the bodies of the handlers of an endpoint: <c>(int id) => …</c>.</summary>
    private sealed class HandlerBodyRemover : CSharpSyntaxRewriter
    {
        private static readonly ExpressionSyntax Elided = IdentifierName(Identifier("…"));

        public override SyntaxNode? VisitParenthesizedLambdaExpression(ParenthesizedLambdaExpressionSyntax node)
        {
            return node.WithBlock(null).WithExpressionBody(Elided);
        }

        public override SyntaxNode? VisitSimpleLambdaExpression(SimpleLambdaExpressionSyntax node)
        {
            return node.WithBlock(null).WithExpressionBody(Elided);
        }

        public override SyntaxNode? VisitAnonymousMethodExpression(AnonymousMethodExpressionSyntax node)
        {
            return node.WithBlock(Block());
        }
    }
}
