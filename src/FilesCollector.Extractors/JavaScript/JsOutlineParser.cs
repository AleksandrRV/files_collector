using System.Text;

namespace FilesCollector.Extractors.JavaScript;

/// <summary>
/// The outline of a JavaScript or TypeScript file from its tokens: the declarations of the
/// top level, of namespaces and of classes, without bodies.
/// </summary>
/// <remarks>
/// <para>
/// Brackets are matched once; a statement the outline does not show (an <c>if</c>, a loop, a
/// call) is skipped to its end — a <c>;</c>, the end of its block, or a line break where the
/// statement cannot go on — so nothing inside a body (local <c>const</c>s, nested functions)
/// reaches the outline.
/// </para>
/// <para>
/// Declarations are printed from their own tokens, joined on one line with the spacing of
/// the file, without comments. Bodies become <c>…</c>; an initializer is summed up:
/// functions as their parameters (<c>async (req, res) => …</c>), object literals as their
/// keys, long templates and arrays as <c>`…`</c> and <c>[ … ]</c>.
/// </para>
/// </remarks>
internal sealed class JsOutlineParser
{
    private const string IndentUnit = "  ";
    private const string Elided = "…";
    private const int MaxSummaryLength = 120;
    private const int MaxLineLength = 240;

    // Namespaces are read recursively; deeper ones are shown without their contents.
    private const int MaxNamespaceDepth = 32;

    // After these an operand must follow: the expression goes on after a line break.
    private static readonly HashSet<string> OperandKeywords = new(StringComparer.Ordinal)
    {
        "typeof", "new", "delete", "void", "await", "yield", "return", "throw", "in", "of", "instanceof", "extends", "implements",
        "as", "satisfies", "keyof", "case", "else", "do", "export", "import", "default", "const", "let", "var", "function", "class"
    };

    // The same in types: "void", "null" and the like end a type.
    private static readonly HashSet<string> TypeOperandKeywords = new(StringComparer.Ordinal)
    {
        "keyof", "typeof", "readonly", "infer", "is", "extends", "unique", "asserts", "new", "in", "of", "as", "satisfies"
    };

    private static readonly HashSet<string> MemberModifiers = new(StringComparer.Ordinal)
    {
        "public", "private", "protected", "static", "readonly", "abstract", "async", "override", "declare", "accessor", "get", "set"
    };

    // Calls whose statements are kept at the top level: the routes of Express-like servers.
    private static readonly HashSet<string> RouteMethods = new(StringComparer.Ordinal)
    {
        "get", "post", "put", "patch", "delete", "del", "all", "options", "head", "use", "route", "listen"
    };

    // Declarations that start a line at column 0: where an unclosed bracket is taken to end.
    private static readonly HashSet<string> RecoveryStarters = new(StringComparer.Ordinal)
    {
        "export", "import", "function", "class", "interface", "type", "enum", "const", "let", "var", "declare", "namespace", "module", "abstract", "async"
    };

    private readonly IReadOnlyList<JsToken> _t;
    private readonly int[] _match;

    // A bracket closed by recovery (or by the end of the file): its contents end before
    // _match, and there is no closing token to step over.
    private readonly bool[] _virtualClose;
    private readonly bool _includePrivate;
    private readonly int _eof;
    private int _namespaceDepth;

    private JsOutlineParser(IReadOnlyList<JsToken> tokens, bool includePrivate)
    {
        _t = tokens;
        _includePrivate = includePrivate;
        _eof = tokens.Count - 1;
        _virtualClose = new bool[tokens.Count];
        _match = MatchBrackets(null, out var unbalanced);
        if (unbalanced)
        {
            // Second pass: brackets left open by the first one end at the next declaration
            // that starts a line at column 0, so one unclosed body does not swallow the rest.
            var unclosed = new HashSet<int>(Enumerable.Range(0, _match.Length).Where(index => _virtualClose[index]));
            Array.Clear(_virtualClose);
            _match = MatchBrackets(unclosed, out _);
        }

        HasUnbalancedBrackets = unbalanced;
    }

    /// <summary>A bracket without its pair was found: the outline may miss or misplace declarations.</summary>
    public bool HasUnbalancedBrackets { get; }

    /// <summary>The outline as lines ("\n"), empty when the file declares nothing it shows.</summary>
    public static (string Text, bool HasUnbalancedBrackets) Parse(IReadOnlyList<JsToken> tokens, bool includePrivate)
    {
        var parser = new JsOutlineParser(tokens, includePrivate);
        var lines = Format(parser.ParseScope(0, parser._eof), string.Empty);
        return (lines.Count == 0 ? string.Empty : string.Join('\n', lines) + "\n", parser.HasUnbalancedBrackets);
    }

    /// <summary>
    /// The index of the closing bracket of each opening one (the end of the file when it does
    /// not close). With <paramref name="recover"/>, those of its brackets still open at a
    /// declaration starting a line at column 0 end there.
    /// </summary>
    private int[] MatchBrackets(HashSet<int>? recover, out bool unbalanced)
    {
        unbalanced = false;
        var match = new int[_t.Count];
        Array.Fill(match, -1);
        var stack = new Stack<int>();
        for (var index = 0; index < _eof; index++)
        {
            var token = _t[index];
            if (recover is not null && token.StartsLine && (token.IsPunctuator("@") || (token.Kind == JsTokenKind.Identifier && RecoveryStarters.Contains(token.Text))))
            {
                while (stack.Count > 0 && recover.Contains(stack.Peek()))
                {
                    var open = stack.Pop();
                    match[open] = index;
                    _virtualClose[open] = true;
                }
            }

            if (token.Kind != JsTokenKind.Punctuator)
            {
                continue;
            }

            switch (token.Text)
            {
                case "(" or "[" or "{":
                    stack.Push(index);
                    break;
                case ")" or "]" or "}":
                    var opener = token.Text switch { ")" => "(", "]" => "[", _ => "{" };
                    if (!stack.Any(open => _t[open].Text == opener))
                    {
                        unbalanced = true;
                        break;
                    }

                    // Brackets left open inside this pair end here.
                    while (_t[stack.Peek()].Text != opener)
                    {
                        unbalanced = true;
                        match[stack.Pop()] = index;
                    }

                    match[stack.Pop()] = index;
                    break;
            }
        }

        while (stack.Count > 0)
        {
            unbalanced = true;
            var open = stack.Pop();
            match[open] = _eof;
            _virtualClose[open] = true;
        }

        return match;
    }

    private enum ItemKind
    {
        Import,
        Declaration,
        Route
    }

    private sealed record Item(List<string> Lines, ItemKind Kind);

    /// <summary>The items of a scope with a blank line between groups (imports, declarations, routes) and around blocks.</summary>
    private static List<string> Format(List<Item> items, string indent)
    {
        var lines = new List<string>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (index > 0)
            {
                var previous = items[index - 1];
                if (previous.Kind != item.Kind || previous.Lines.Count > 1 || item.Lines.Count > 1)
                {
                    lines.Add(string.Empty);
                }
            }

            lines.AddRange(item.Lines.Select(line => line.Length == 0 ? line : indent + line));
        }

        return lines;
    }

    private JsToken T(int index)
    {
        return _t[Math.Min(index, _eof)];
    }

    private bool P(int index, string text)
    {
        return T(index).IsPunctuator(text);
    }

    private bool Id(int index, string text)
    {
        return T(index).IsIdentifier(text);
    }

    private bool IsName(int index)
    {
        return T(index).Kind == JsTokenKind.Identifier;
    }

    private bool IsOpener(int index)
    {
        return T(index).Kind == JsTokenKind.Punctuator && T(index).Text is "(" or "[" or "{";
    }

    private bool IsCloser(int index)
    {
        return T(index).Kind == JsTokenKind.Punctuator && T(index).Text is ")" or "]" or "}";
    }

    /// <summary>The index after the bracket that closes the one at <paramref name="index"/>.</summary>
    private int After(int index)
    {
        if (_match[index] < 0)
        {
            return index + 1;
        }

        return _virtualClose[index] ? _match[index] : Math.Min(_match[index] + 1, _eof);
    }

    /// <summary>The end (exclusive) of the contents of the bracket at <paramref name="index"/>.</summary>
    private int Close(int index)
    {
        return _match[index] < 0 ? _eof : _match[index];
    }

    private bool EndsOperand(int index, bool type)
    {
        var token = T(index);
        return token.Kind switch
        {
            JsTokenKind.Identifier => !(type ? TypeOperandKeywords : OperandKeywords).Contains(token.Text),
            JsTokenKind.Punctuator => token.Text is ")" or "]" or "}" or "++" or "--" || (type && token.Text is ">" or ">>" or ">>>"),
            JsTokenKind.EndOfFile => false,
            _ => true
        };
    }

    private bool StartsStatement(int index)
    {
        var token = T(index);
        return token.Kind is JsTokenKind.Identifier or JsTokenKind.PrivateName or JsTokenKind.String or JsTokenKind.Number || token.IsPunctuator("@");
    }

    /// <summary>A line break ends the statement before <paramref name="index"/> (automatic semicolon).</summary>
    private bool IsBoundary(int index, bool type)
    {
        return T(index).NewlineBefore && EndsOperand(index - 1, type) && StartsStatement(index);
    }

    /// <summary>
    /// The end of the statement or expression from <paramref name="index"/>: a <c>;</c>
    /// (not consumed), a bracket that closes an outer one, a line break where it cannot go
    /// on, or (with <paramref name="stopAtComma"/>) a <c>,</c>.
    /// </summary>
    private int ExpressionEnd(int index, int limit, bool stopAtComma = false, bool type = false, bool stopAtAssign = false)
    {
        var angle = 0;
        for (var j = index; j < limit;)
        {
            var token = _t[j];
            if (token.IsPunctuator(";") || IsCloser(j) || (j > index && IsBoundary(j, type)))
            {
                return j;
            }

            if (stopAtComma && token.IsPunctuator(",") && angle == 0)
            {
                return j;
            }

            if (stopAtAssign && token.IsPunctuator("=") && angle == 0)
            {
                return j;
            }

            if (!type && token.IsPunctuator("<") && StartsGenericArrow(j))
            {
                // <T, U>(…) => …: the commas of the type parameters do not end the expression.
                j = SkipAngle(j);
                continue;
            }

            if (type && token.Kind == JsTokenKind.Punctuator)
            {
                angle += token.Text switch { "<" => 1, ">" => -1, ">>" => -2, ">>>" => -3, _ => 0 };
                angle = Math.Max(angle, 0);
            }

            j = IsOpener(j) ? After(j) : j + 1;
        }

        return limit;
    }

    /// <summary>Type parameters of a generic arrow function at <paramref name="index"/>: <c>&lt;T, U&gt;(</c> where an operand may start.</summary>
    private bool StartsGenericArrow(int index)
    {
        var previous = T(index - 1);
        var operandPosition = index == 0 || previous.IsIdentifier("async") || previous.IsIdentifier("return") ||
            (previous.Kind == JsTokenKind.Punctuator && previous.Text is "=" or "(" or "," or "=>" or "?" or ":" or "[" or "{");
        return operandPosition && IsName(index + 1) && P(SkipAngle(index), "(");
    }

    /// <summary>
    /// The end of the rest of a statement whose declaration ends at <paramref name="index"/>:
    /// there already when a <c>;</c> or a new statement on the next line follows.
    /// </summary>
    /// <param name="afterType">The declaration ends with a type (<c>(): void</c> ends an operand, unlike the operator <c>void</c>).</param>
    private int RestEnd(int index, int limit, bool afterType)
    {
        return P(index, ";") || IsBoundary(index, afterType) ? index : ExpressionEnd(index, limit);
    }

    private int ConsumeSemicolon(int index)
    {
        return P(index, ";") ? index + 1 : index;
    }

    // ---------------------------------------------------------------- statements

    private List<Item> ParseScope(int index, int end)
    {
        var items = new List<Item>();
        while (index < end)
        {
            var next = ParseStatement(index, end, items);
            index = next > index ? next : index + 1;
        }

        return items;
    }

    private int ParseStatement(int index, int end, List<Item> items)
    {
        if (P(index, ";"))
        {
            return index + 1;
        }

        var decorators = new List<string>();
        while (P(index, "@") && index < end)
        {
            var (text, next) = ReadDecorator(index, end);
            decorators.Add(text);
            index = next;
        }

        var start = index;
        var p = index;
        var isDefault = false;
        if (Id(p, "export"))
        {
            p++;
            if (Id(p, "default"))
            {
                isDefault = true;
                p++;
            }
            else if (P(p, "{") || P(p, "*") || P(p, "=") || Id(p, "as") || Id(p, "import") || (Id(p, "type") && (P(p + 1, "{") || P(p + 1, "*"))))
            {
                // export { a } from '…', export * from '…', export = x, export as namespace X, export import A = B.
                return AddLine(items, start, ImportEnd(p, end), ItemKind.Import);
            }
        }

        while ((Id(p, "declare") || Id(p, "abstract")) && !T(p + 1).NewlineBefore)
        {
            p++;
        }

        if (Id(p, "import") && !P(p + 1, "(") && !P(p + 1, "."))
        {
            return AddLine(items, start, ImportEnd(p + 1, end), ItemKind.Import);
        }

        if (Id(p, "function") || (Id(p, "async") && Id(p + 1, "function") && !T(p + 1).NewlineBefore))
        {
            return ParseFunction(start, p, end, decorators, items);
        }

        if (Id(p, "class"))
        {
            return ParseClass(start, p, decorators, items);
        }

        if (Id(p, "interface") && IsName(p + 1))
        {
            return ParseInterface(start, p, end, items);
        }

        if (Id(p, "type") && IsName(p + 1) && (P(p + 2, "=") || P(p + 2, "<")))
        {
            return ParseTypeAlias(start, p, end, items);
        }

        if (Id(p, "enum") || (Id(p, "const") && Id(p + 1, "enum")))
        {
            return ParseEnum(start, p, end, items);
        }

        if (((Id(p, "namespace") || Id(p, "module")) && (IsName(p + 1) || T(p + 1).Kind == JsTokenKind.String) && !T(p + 1).NewlineBefore) ||
            (Id(p, "global") && P(p + 1, "{")))
        {
            return ParseNamespace(start, p, end, items);
        }

        if ((Id(p, "const") || Id(p, "let") || Id(p, "var") || Id(p, "using")) && (IsName(p + 1) || P(p + 1, "{") || P(p + 1, "[")))
        {
            return ParseVariable(start, p, end, items);
        }

        if (isDefault)
        {
            var expressionEnd = ExpressionEnd(p, end);
            items.Add(new Item([Cap($"{Render(start, p)} {Summarize(p, expressionEnd)}")], ItemKind.Declaration));
            return ConsumeSemicolon(expressionEnd);
        }

        if (CommonJsAssignment(p) is { } assignment)
        {
            var expressionEnd = ExpressionEnd(assignment + 1, end);
            items.Add(new Item([Cap($"{Render(start, assignment)} = {Summarize(assignment + 1, expressionEnd)}")], ItemKind.Declaration));
            return ConsumeSemicolon(expressionEnd);
        }

        if (IsRouteCall(p))
        {
            var expressionEnd = ExpressionEnd(p, end);
            items.Add(new Item([Cap(Summarize(start, expressionEnd))], ItemKind.Route));
            return ConsumeSemicolon(expressionEnd);
        }

        return SkipStatement(start, end);
    }

    /// <summary>The end of an import or export: <c>from</c>, <c>with</c> and <c>assert</c> on the next line go on with it.</summary>
    private int ImportEnd(int index, int end)
    {
        var importEnd = ExpressionEnd(index, end);
        while (importEnd < end && (Id(importEnd, "from") || Id(importEnd, "with") || Id(importEnd, "assert")))
        {
            importEnd = ExpressionEnd(importEnd, end);
        }

        return importEnd;
    }

    private int AddLine(List<Item> items, int start, int end, ItemKind kind)
    {
        var line = Render(start, end);
        items.Add(new Item(line.Length > MaxLineLength && kind == ItemKind.Import ? SplitImport(start, end) ?? [Cap(line)] : [Cap(line)], kind));
        return ConsumeSemicolon(end);
    }

    /// <summary>
    /// An import or export too long for one line, one specifier per line (the module path
    /// stays whole); null when it has no <c>{ … }</c>.
    /// </summary>
    private List<string>? SplitImport(int start, int end)
    {
        var open = start;
        while (open < end && !P(open, "{"))
        {
            open++;
        }

        if (open >= end)
        {
            return null;
        }

        var close = Close(open);
        var lines = new List<string> { Render(start, open + 1) };
        for (var index = open + 1; index < close;)
        {
            var specifierEnd = index;
            while (specifierEnd < close && !P(specifierEnd, ","))
            {
                specifierEnd++;
            }

            if (specifierEnd > index)
            {
                lines.Add(Cap(IndentUnit + Render(index, specifierEnd) + ","));
            }

            index = specifierEnd + 1;
        }

        lines[^1] = lines[^1].TrimEnd(',');
        lines.Add(Cap(Render(close, end)));
        return lines;
    }

    /// <summary>Skips a statement the outline does not show, with its blocks.</summary>
    private int SkipStatement(int start, int end)
    {
        for (var j = start; j < end;)
        {
            if (P(j, ";"))
            {
                return j + 1;
            }

            if (IsCloser(j) || (j > start && IsBoundary(j, type: false)))
            {
                return j;
            }

            j = IsOpener(j) ? After(j) : j + 1;
        }

        return end;
    }

    /// <summary><c>@Name</c>, <c>@a.b</c>, <c>@Name(arguments)</c> or <c>@(expression)</c>, the arguments summed up.</summary>
    private (string Text, int Next) ReadDecorator(int index, int end)
    {
        var j = index + 1;
        if (IsName(j))
        {
            j++;
            while (j < end && P(j, ".") && IsName(j + 1))
            {
                j += 2;
            }
        }

        if (P(j, "("))
        {
            j = After(j);
        }

        return (Cap("@" + Summarize(index + 1, j)), j);
    }

    private int ParseFunction(int start, int p, int end, List<string> decorators, List<Item> items)
    {
        var j = p;
        if (Id(j, "async"))
        {
            j++;
        }

        j++;
        if (P(j, "*"))
        {
            j++;
        }

        if (IsName(j))
        {
            j++;
        }

        if (P(j, "<"))
        {
            j = SkipAngle(j);
        }

        if (!P(j, "("))
        {
            return SkipStatement(start, end);
        }

        j = After(j);
        if (P(j, ":"))
        {
            j = TypeEnd(j + 1, end);
        }

        var lines = new List<string>(decorators) { Cap(Render(start, j)) };
        items.Add(new Item(lines, ItemKind.Declaration));
        // A body, or an overload / declaration ending in ";".
        return P(j, "{") ? After(j) : ConsumeSemicolon(RestEnd(j, end, afterType: true));
    }

    private int ParseClass(int start, int p, List<string> decorators, List<Item> items)
    {
        var open = BodyStart(p + 1);
        if (open < 0)
        {
            return SkipStatement(start, _eof);
        }

        var header = Cap(Render(start, open));
        var members = ParseClassBody(open + 1, Close(open));
        items.Add(new Item(Block(decorators, header, members), ItemKind.Declaration));
        return After(open);
    }

    private int ParseInterface(int start, int p, int end, List<Item> items)
    {
        var open = BodyStart(p + 1);
        if (open < 0)
        {
            return SkipStatement(start, end);
        }

        items.Add(new Item(Block([], Cap(Render(start, open)), SplitMembers(open + 1, Close(open), type: true, keepCommas: false)), ItemKind.Declaration));
        return After(open);
    }

    private int ParseTypeAlias(int start, int p, int end, List<Item> items)
    {
        var equals = p + 2;
        if (P(equals, "<"))
        {
            equals = SkipAngle(equals);
        }

        if (!P(equals, "="))
        {
            return SkipStatement(start, end);
        }

        var valueEnd = ExpressionEnd(equals + 1, end, type: true);
        var value = equals + 1;
        if (P(value, "{") && After(value) == valueEnd)
        {
            // An object type: a block like an interface.
            items.Add(new Item(Block([], Cap(Render(start, value)), SplitMembers(value + 1, Close(value), type: true, keepCommas: false)), ItemKind.Declaration));
        }
        else
        {
            items.Add(new Item([Cap(Render(start, valueEnd))], ItemKind.Declaration));
        }

        return ConsumeSemicolon(valueEnd);
    }

    private int ParseEnum(int start, int p, int end, List<Item> items)
    {
        var open = BodyStart(p + 1);
        if (open < 0)
        {
            return SkipStatement(start, end);
        }

        items.Add(new Item(Block([], Cap(Render(start, open)), SplitMembers(open + 1, Close(open), type: false, keepCommas: true)), ItemKind.Declaration));
        return After(open);
    }

    private int ParseNamespace(int start, int p, int end, List<Item> items)
    {
        var j = p + 1;
        while (j < end && !P(j, "{") && !P(j, ";") && !(j > p + 1 && IsBoundary(j, type: false)))
        {
            j++;
        }

        if (!P(j, "{"))
        {
            // declare module 'name';
            return AddLine(items, start, j, ItemKind.Declaration);
        }

        List<string> inner;
        if (_namespaceDepth >= MaxNamespaceDepth)
        {
            inner = [IndentUnit + Elided];
        }
        else
        {
            _namespaceDepth++;
            inner = Format(ParseScope(j + 1, Close(j)), IndentUnit);
            _namespaceDepth--;
        }

        var header = Cap(Render(start, j));
        var lines = inner.Count == 0 ? [header + " {}"] : new List<string> { header + " {" };
        if (inner.Count > 0)
        {
            lines.AddRange(inner);
            lines.Add("}");
        }

        items.Add(new Item(lines, ItemKind.Declaration));
        return After(j);
    }

    private int ParseVariable(int start, int p, int end, List<Item> items)
    {
        var parts = new List<string>();
        var isRequire = false;
        var initializerLast = false;
        var j = p + 1;
        while (j < end)
        {
            var declarationStart = j;
            if (P(j, "{") || P(j, "["))
            {
                j = After(j);
            }
            else if (IsName(j))
            {
                j++;
            }
            else
            {
                break;
            }

            if (P(j, "!"))
            {
                j++;
            }

            if (P(j, ":"))
            {
                j = ExpressionEnd(j + 1, end, stopAtComma: true, type: true, stopAtAssign: true);
            }

            var text = Render(declarationStart, j);
            initializerLast = P(j, "=");
            if (P(j, "="))
            {
                var initializerEnd = ExpressionEnd(j + 1, end, stopAtComma: true);
                isRequire |= Id(j + 1, "require") && P(j + 2, "(");
                if (SummarizeInitializer(j + 1, initializerEnd, MaxSummaryLength) is { } initializer)
                {
                    text += " = " + initializer;
                }

                j = initializerEnd;
            }

            parts.Add(text);
            if (!P(j, ","))
            {
                break;
            }

            j++;
        }

        if (parts.Count == 0)
        {
            return SkipStatement(start, end);
        }

        // const x = require('…') is an import of CommonJS.
        var keyword = Render(start, p + 1);
        var line = $"{keyword} {string.Join(", ", parts)}";
        if (line.Length <= MaxLineLength || parts.Count == 1)
        {
            items.Add(new Item([Cap(line)], isRequire && parts.Count == 1 ? ItemKind.Import : ItemKind.Declaration));
        }
        else
        {
            // Too long for one line: one declarator per line.
            var lines = parts.Select((part, number) => Cap((number == 0 ? keyword + " " : IndentUnit) + part + (number < parts.Count - 1 ? "," : string.Empty))).ToList();
            items.Add(new Item(lines, ItemKind.Declaration));
        }

        return ConsumeSemicolon(RestEnd(j, end, afterType: !initializerLast));
    }

    // ---------------------------------------------------------------- classes and members

    private List<string> ParseClassBody(int index, int close)
    {
        var members = new List<string>();
        while (index < close)
        {
            var next = ParseMember(index, close, members);
            index = next > index ? next : index + 1;
        }

        return members;
    }

    private int ParseMember(int index, int close, List<string> members)
    {
        if (P(index, ";") || P(index, ","))
        {
            return index + 1;
        }

        var decorators = new List<string>();
        while (P(index, "@"))
        {
            var (decorator, afterDecorator) = ReadDecorator(index, close);
            decorators.Add(decorator);
            index = afterDecorator;
        }

        if (Id(index, "static") && P(index + 1, "{"))
        {
            // A static initialization block.
            return After(index + 1);
        }

        var start = index;
        var isPrivate = false;
        while (IsName(index) && MemberModifiers.Contains(T(index).Text) && StartsMemberName(index + 1))
        {
            isPrivate |= T(index).Text == "private";
            index++;
        }

        if (P(index, "*"))
        {
            index++;
        }

        if (P(index, "["))
        {
            index = After(index);
        }
        else if (T(index).Kind is JsTokenKind.Identifier or JsTokenKind.PrivateName or JsTokenKind.String or JsTokenKind.Number)
        {
            isPrivate |= T(index).Kind == JsTokenKind.PrivateName;
            index++;
        }
        else
        {
            return SkipStatement(start, close);
        }

        if (P(index, "?") || P(index, "!"))
        {
            index++;
        }

        if (P(index, "<"))
        {
            index = SkipAngle(index);
        }

        string text;
        int next;
        if (P(index, "("))
        {
            // A method, constructor, getter or setter.
            var headerEnd = After(index);
            if (P(headerEnd, ":"))
            {
                headerEnd = TypeEnd(headerEnd + 1, close);
            }

            text = Render(start, headerEnd);
            next = P(headerEnd, "{") ? After(headerEnd) : ConsumeSemicolon(RestEnd(headerEnd, close, afterType: true));
        }
        else
        {
            // A field: name, type, value.
            var declarationEnd = P(index, ":") ? ExpressionEnd(index + 1, close, type: true, stopAtAssign: true) : index;
            text = Render(start, declarationEnd);
            if (P(declarationEnd, "="))
            {
                var initializerEnd = ExpressionEnd(declarationEnd + 1, close);
                if (SummarizeInitializer(declarationEnd + 1, initializerEnd, 40) is { } initializer)
                {
                    text += " = " + initializer;
                }

                declarationEnd = initializerEnd;
            }

            next = ConsumeSemicolon(declarationEnd);
        }

        if (_includePrivate || !isPrivate)
        {
            members.Add(Cap(string.Join(' ', decorators.Append(text))));
        }

        return next;
    }

    /// <summary>Whether a member name follows (so the word before is a modifier, not the name: <c>get()</c>, <c>static = 1</c>).</summary>
    private bool StartsMemberName(int index)
    {
        var token = T(index);
        return token.Kind is JsTokenKind.Identifier or JsTokenKind.PrivateName or JsTokenKind.String or JsTokenKind.Number ||
            token.IsPunctuator("[") || token.IsPunctuator("*");
    }

    /// <summary>
    /// The members of an interface, an object type or an enum, one per line, split at
    /// <c>;</c>, at <c>,</c> (not inside <c>&lt;…&gt;</c>) and at line breaks between members.
    /// Enum members keep their commas (a line break does not separate them).
    /// </summary>
    private List<string> SplitMembers(int index, int close, bool type, bool keepCommas)
    {
        var members = new List<string>();
        while (index < close)
        {
            if (P(index, ";") || P(index, ","))
            {
                index++;
                continue;
            }

            var end = ExpressionEnd(index, close, stopAtComma: true, type: type);
            if (end <= index)
            {
                end = index + 1;
            }

            members.Add(Cap(Render(index, end)));
            index = end;
        }

        if (keepCommas)
        {
            for (var member = 0; member < members.Count - 1; member++)
            {
                members[member] += ",";
            }
        }

        return members;
    }

    private static List<string> Block(List<string> decorators, string header, List<string> members)
    {
        var lines = new List<string>(decorators);
        if (members.Count == 0)
        {
            lines.Add(header + " {}");
            return lines;
        }

        lines.Add(header + " {");
        lines.AddRange(members.Select(member => IndentUnit + member));
        lines.Add("}");
        return lines;
    }

    /// <summary>The <c>{</c> of a class, interface or enum body after its header; -1 when there is none.</summary>
    private int BodyStart(int index)
    {
        for (var j = index; j < _eof;)
        {
            if (P(j, "{"))
            {
                // "{" right after "extends", "<", "," … is an object type of the header.
                if (!IsTypeLiteralContext(j - 1))
                {
                    return j;
                }

                j = After(j);
                continue;
            }

            if (P(j, ";") || IsCloser(j))
            {
                return -1;
            }

            j = IsOpener(j) ? After(j) : j + 1;
        }

        return -1;
    }

    private bool IsTypeLiteralContext(int index)
    {
        var token = T(index);
        return token.IsPunctuator(":") || token.IsPunctuator("|") || token.IsPunctuator("&") || token.IsPunctuator("<") || token.IsPunctuator(",") ||
            token.IsPunctuator("(") || token.IsPunctuator("=>") || token.IsPunctuator("[") || token.IsPunctuator("=") ||
            token.IsIdentifier("extends") || token.IsIdentifier("keyof") || token.IsIdentifier("typeof");
    }

    /// <summary>The end of a return type: the body's <c>{</c>, a <c>;</c>, a line break, or the end of the member.</summary>
    private int TypeEnd(int index, int limit)
    {
        var angle = 0;
        for (var j = index; j < limit;)
        {
            var token = _t[j];
            if (token.IsPunctuator("{"))
            {
                if (angle > 0 || IsTypeLiteralContext(j - 1))
                {
                    j = After(j);
                    continue;
                }

                return j;
            }

            if (token.IsPunctuator(";") || token.IsPunctuator("=") || IsCloser(j) || (j > index && IsBoundary(j, type: true)))
            {
                return j;
            }

            if (token.Kind == JsTokenKind.Punctuator)
            {
                angle = Math.Max(0, angle + token.Text switch { "<" => 1, ">" => -1, ">>" => -2, ">>>" => -3, _ => 0 });
            }

            j = IsOpener(j) ? After(j) : j + 1;
        }

        return limit;
    }

    /// <summary>The index after the <c>&gt;</c> that closes the <c>&lt;</c> at <paramref name="index"/>.</summary>
    private int SkipAngle(int index)
    {
        var depth = 0;
        for (var j = index; j < _eof;)
        {
            var token = _t[j];
            if (token.Kind == JsTokenKind.Punctuator)
            {
                depth += token.Text switch { "<" => 1, ">" => -1, ">>" => -2, ">>>" => -3, _ => 0 };
                if (depth <= 0)
                {
                    return j + 1;
                }

                if (token.Text is ";" or ")" or "]" or "}")
                {
                    break;
                }
            }

            j = IsOpener(j) ? After(j) : j + 1;
        }

        return index + 1;
    }

    // ---------------------------------------------------------------- CommonJS and routes

    /// <summary>The index of "=" of <c>module.exports = …</c>, <c>module.exports.x = …</c> or <c>exports.x = …</c>; null otherwise.</summary>
    private int? CommonJsAssignment(int index)
    {
        int j;
        if (Id(index, "module") && P(index + 1, ".") && Id(index + 2, "exports"))
        {
            j = index + 3;
        }
        else if (Id(index, "exports") && P(index + 1, "."))
        {
            j = index + 1;
        }
        else
        {
            return null;
        }

        while (P(j, ".") && IsName(j + 1))
        {
            j += 2;
        }

        return P(j, "=") ? j : null;
    }

    /// <summary><c>app.get(…)</c>, <c>router.route(…)</c>, <c>app.listen(…)</c>: a call of a route method of a name chain.</summary>
    private bool IsRouteCall(int index)
    {
        if (!IsName(index))
        {
            return false;
        }

        var j = index + 1;
        var dots = 0;
        while (P(j, ".") && IsName(j + 1))
        {
            j += 2;
            dots++;
        }

        return dots > 0 && P(j, "(") && RouteMethods.Contains(T(j - 1).Text);
    }

    // ---------------------------------------------------------------- printing

    /// <summary>An initializer summed up; null when the summary is longer than <paramref name="maxLength"/>.</summary>
    private string? SummarizeInitializer(int from, int to, int maxLength)
    {
        if (from >= to)
        {
            return null;
        }

        if (FunctionSummary(from, to) is { } function && function.End >= to)
        {
            return Cap(function.Text);
        }

        var summary = Summarize(from, to);
        // require(…) is an import: kept whole up to the line limit.
        return summary.Length <= maxLength || (Id(from, "require") && summary.Length <= MaxLineLength) ? summary : null;
    }

    /// <summary>
    /// A function expression at <paramref name="index"/>: <c>async (a, b): T => …</c>,
    /// <c>x => …</c>, <c>function name(a) { … }</c>, <c>class extends B { … }</c>; with the index
    /// after it. Null when no function starts there.
    /// </summary>
    private (string Text, int End)? FunctionSummary(int index, int limit)
    {
        var j = index;
        if (Id(j, "async") && !T(j + 1).NewlineBefore && (P(j + 1, "(") || IsName(j + 1) || P(j + 1, "<")))
        {
            j++;
        }

        if (Id(j, "function"))
        {
            var k = j + 1;
            if (P(k, "*"))
            {
                k++;
            }

            if (IsName(k))
            {
                k++;
            }

            if (P(k, "<"))
            {
                k = SkipAngle(k);
            }

            if (!P(k, "("))
            {
                return null;
            }

            k = After(k);
            if (P(k, ":"))
            {
                k = TypeEnd(k + 1, limit);
            }

            return P(k, "{") ? ($"{Render(index, k)} {{ {Elided} }}", After(k)) : null;
        }

        if (Id(j, "class"))
        {
            var open = BodyStart(j + 1);
            return open < 0 || open >= limit ? null : ($"{Render(index, open)} {{ {Elided} }}", After(open));
        }

        if (P(j, "<"))
        {
            j = SkipAngle(j);
        }

        int arrow;
        if (IsName(j) && P(j + 1, "=>"))
        {
            arrow = j + 1;
        }
        else if (P(j, "("))
        {
            arrow = After(j);
            if (P(arrow, ":"))
            {
                arrow = ArrowAfterReturnType(arrow + 1, limit);
            }

            if (arrow < 0 || !P(arrow, "=>"))
            {
                return null;
            }
        }
        else
        {
            return null;
        }

        var bodyEnd = P(arrow + 1, "{") ? After(arrow + 1) : ExpressionEnd(arrow + 1, limit, stopAtComma: true);
        return ($"{Render(index, arrow)} => {Elided}", bodyEnd);
    }

    /// <summary>The <c>=&gt;</c> after the return type of an arrow function; -1 when there is none.</summary>
    private int ArrowAfterReturnType(int index, int limit)
    {
        var angle = 0;
        for (var j = index; j < limit;)
        {
            var token = _t[j];
            if (token.IsPunctuator("=>") && angle == 0)
            {
                return j;
            }

            if (token.IsPunctuator("{") && !(angle > 0 || IsTypeLiteralContext(j - 1)))
            {
                return -1;
            }

            if (token.IsPunctuator(";") || token.IsPunctuator(",") && angle == 0 || token.IsPunctuator("=") || IsCloser(j))
            {
                return -1;
            }

            if (token.Kind == JsTokenKind.Punctuator)
            {
                angle = Math.Max(0, angle + token.Text switch { "<" => 1, ">" => -1, ">>" => -2, ">>>" => -3, _ => 0 });
            }

            j = IsOpener(j) ? After(j) : j + 1;
        }

        return -1;
    }

    /// <summary>The tokens as written, on one line, without comments.</summary>
    private string Render(int from, int to)
    {
        var text = new LineBuilder();
        for (var j = from; j < Math.Min(to, _eof); j++)
        {
            text.Append(ShortToken(_t[j]), _t[j], j > from ? _t[j - 1] : null);
        }

        return text.ToString();
    }

    /// <summary>
    /// An expression summed up: functions as <c>(params) => …</c>, object literals as their
    /// keys, long arrays as <c>[ … ]</c>.
    /// </summary>
    private string Summarize(int from, int to, int nesting = 0)
    {
        var text = new LineBuilder();
        JsToken? previous = null;
        for (var j = from; j < Math.Min(to, _eof);)
        {
            var token = _t[j];
            if (FunctionSummary(j, to) is { } function && function.End > j)
            {
                text.AppendPiece(function.Text, token, previous);
                previous = _t[Math.Max(j, function.End - 1)];
                j = function.End;
                continue;
            }

            if (token.IsPunctuator("{") && IsExpressionStart(previous))
            {
                text.AppendPiece(SummarizeObject(j, Close(j), nesting), token, previous);
                previous = T(Close(j));
                j = After(j);
                continue;
            }

            if (token.IsPunctuator("[") && IsExpressionStart(previous))
            {
                var inner = After(j) - j <= 24 ? Render(j, After(j)) : string.Empty;
                text.AppendPiece(inner.Length is > 0 and <= 40 ? inner : $"[ {Elided} ]", token, previous);
                previous = T(Close(j));
                j = After(j);
                continue;
            }

            text.Append(ShortToken(token), token, previous);
            previous = token;
            j++;
            if (text.Length > MaxLineLength)
            {
                // Longer than any line: the rest is not read.
                text.AppendPiece(Elided, token, null);
                break;
            }
        }

        return text.ToString();
    }

    private static bool IsExpressionStart(JsToken? previous)
    {
        return previous is null ||
            (previous.Kind == JsTokenKind.Punctuator && previous.Text is not (")" or "]" or "}")) ||
            (previous.Kind == JsTokenKind.Identifier && OperandKeywords.Contains(previous.Text));
    }

    /// <summary><c>{ name, method(a), key: value }</c>; <c>{ … }</c> when deeply nested or long.</summary>
    private string SummarizeObject(int open, int close, int nesting)
    {
        if (nesting >= 2)
        {
            return $"{{ {Elided} }}";
        }

        var properties = new List<string>();
        var length = 0;
        for (var index = open + 1; index < close;)
        {
            if (length > 200)
            {
                return $"{{ {Elided} }}";
            }

            if (P(index, ","))
            {
                index++;
                continue;
            }

            var end = ExpressionEnd(index, close, stopAtComma: true);
            if (end <= index)
            {
                end = index + 1;
            }

            properties.Add(SummarizeProperty(index, end, nesting));
            length += properties[^1].Length + 2;
            index = end;
        }

        if (properties.Count == 0)
        {
            return "{}";
        }

        var text = $"{{ {string.Join(", ", properties)} }}";
        return text.Length <= 200 ? text : $"{{ {Elided} }}";
    }

    private string SummarizeProperty(int start, int end, int nesting)
    {
        if (P(start, "..."))
        {
            return "..." + Summarize(start + 1, end, nesting + 1);
        }

        // A method: [async] [get|set] [*] name(params) { … }.
        var j = start;
        while (IsName(j) && T(j).Text is "async" or "get" or "set" or "static" && (IsName(j + 1) || P(j + 1, "[") || P(j + 1, "*") || T(j + 1).Kind is JsTokenKind.String))
        {
            j++;
        }

        if (P(j, "*"))
        {
            j++;
        }

        var nameEnd = P(j, "[") ? After(j) : j + 1;
        if (P(nameEnd, "("))
        {
            return Render(start, After(nameEnd));
        }

        if (P(nameEnd, ":") && nameEnd < end)
        {
            var value = Summarize(nameEnd + 1, end, nesting + 1);
            return $"{Render(start, nameEnd)}: {(value.Length <= 60 ? value : Elided)}";
        }

        return Render(start, end);
    }

    /// <summary>Long or multi-line templates and JSX are shortened.</summary>
    private static string ShortToken(JsToken token)
    {
        return token.Kind switch
        {
            JsTokenKind.Template when token.Text.Length > 60 || token.Text.AsSpan().IndexOfAny('\n', '\r') >= 0 => $"`{Elided}`",
            JsTokenKind.Jsx when token.Text.Length > 40 || token.Text.AsSpan().IndexOfAny('\n', '\r') >= 0 => $"<{Elided} />",
            _ => token.Text
        };
    }

    private static string Cap(string line)
    {
        return line.Length <= MaxLineLength ? line : line[..(MaxLineLength - 1)].TrimEnd() + Elided;
    }

    /// <summary>Joins tokens on one line, with a space where the file had space between them.</summary>
    private sealed class LineBuilder
    {
        private readonly StringBuilder _text = new();

        public int Length => _text.Length;

        public void Append(string text, JsToken token, JsToken? previous)
        {
            AppendPiece(text, token, previous);
        }

        public void AppendPiece(string text, JsToken token, JsToken? previous)
        {
            if (_text.Length == 0)
            {
                _text.Append(text);
                return;
            }

            var gap = previous is null || token.Start > previous.End;
            if (text is ")" or "]" or "}" || (text == ">" && token.NewlineBefore))
            {
                // A trailing comma before a closing bracket is left out.
                TrimEnd();
                if (_text.Length > 0 && _text[^1] == ',')
                {
                    _text.Length--;
                    TrimEnd();
                }
            }

            var last = _text[^1];
            var space = gap;
            if (text is "," or ";" or ")" or "]" || (text.StartsWith('.') && !text.StartsWith("...", StringComparison.Ordinal)) || text.StartsWith("?.", StringComparison.Ordinal) || last is '(' or '[' or '@' || EndsWith("...") || EndsWith("?.") || (last == '.' && !EndsWith("...")))
            {
                space = false;
            }

            // "name<" opens type parameters: no space after it, even when they start a new line,
            // nor before the ">" that closes them on a line of its own.
            if ((last == '<' && _text.Length >= 2 && IsWordChar(_text[^2])) || (text == ">" && token.NewlineBefore))
            {
                space = false;
            }

            if (!space && IsWordChar(last) && text.Length > 0 && IsWordChar(text[0]))
            {
                space = true;
            }

            if (space && _text[^1] != ' ')
            {
                _text.Append(' ');
            }

            _text.Append(text);
        }

        public override string ToString()
        {
            return _text.ToString().Trim();
        }

        private bool EndsWith(string value)
        {
            return _text.Length >= value.Length && _text.ToString(_text.Length - value.Length, value.Length) == value;
        }

        private void TrimEnd()
        {
            while (_text.Length > 0 && _text[^1] == ' ')
            {
                _text.Length--;
            }
        }

        private static bool IsWordChar(char c)
        {
            return char.IsLetterOrDigit(c) || c is '_' or '$' or '#';
        }
    }
}
