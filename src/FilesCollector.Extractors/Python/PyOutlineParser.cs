using System.Text;

namespace FilesCollector.Extractors.Python;

/// <summary>
/// The outline of a Python file from its logical lines, in the form of a stub (<c>.pyi</c>):
/// imports, classes with their members (methods nested in their class), functions,
/// decorators, module and class attributes — without bodies, in source order.
/// </summary>
/// <remarks>
/// <para>
/// Blocks follow indentation: a line ending with <c>:</c> opens a block of the lines indented
/// deeper. Bodies of functions are never read, so nested functions and locals never reach
/// the outline. <c>if</c>/<c>elif</c>/<c>else</c> and <c>try</c>/<c>except</c>/<c>else</c>/<c>finally</c>
/// chains of the module and class level (<c>if TYPE_CHECKING:</c>, <c>try: import ujson</c>)
/// are kept when a clause declares something; <c>if __name__ == "__main__":</c> is not.
/// </para>
/// <para>
/// For valid input the outline is valid Python: a function is <c>def f(a, b=...) -> R: ...</c>,
/// an empty class <c>class A(B): ...</c>, long values and defaults <c>...</c>,
/// <c>Callee(...)</c>, <c>[...]</c>, <c>{...}</c>, <c>lambda x: ...</c>.
/// </para>
/// <para>
/// Names starting with <c>_</c> (not dunders such as <c>__init__</c>) are private: shown only
/// with <see cref="FilesCollector.Core.Signatures.SignatureOptions.IncludePrivateMembers"/>.
/// </para>
/// </remarks>
internal sealed class PyOutlineParser
{
    private const string Indent = "    ";
    private const int MaxLineLength = 100;
    private const int MaxValueLength = 60;
    private const int MaxDefaultLength = 40;
    private const int MaxDecoratorLength = 100;

    // Classes and if/try chains are read recursively; deeper ones (never in real code) are
    // shown without their contents.
    private const int MaxDepth = 32;

    private readonly bool _includePrivate;
    private int _depth;

    private PyOutlineParser(bool includePrivate)
    {
        _includePrivate = includePrivate;
    }

    /// <summary>The outline as lines ("\n"), empty when the file declares nothing it shows.</summary>
    public static string Parse(IReadOnlyList<PyLine> lines, bool includePrivate)
    {
        var root = BuildTree(lines);
        var parser = new PyOutlineParser(includePrivate);
        var output = Format(parser.Scope(root.Children, isClass: false));
        return output.Count == 0 ? string.Empty : string.Join('\n', output) + "\n";
    }

    // ---------------------------------------------------------------- tree

    private sealed class Node(PyLine? line)
    {
        public PyLine? Line { get; } = line;

        public List<Node> Children { get; } = [];

        public IReadOnlyList<PyToken> Tokens => Line?.Tokens ?? [];
    }

    /// <summary>
    /// The block tree: each line is a child of the nearest line before it that is indented
    /// less and ends with <c>:</c>. Inconsistent dedents attach to the nearest such block.
    /// </summary>
    private static Node BuildTree(IReadOnlyList<PyLine> lines)
    {
        var root = new Node(null);
        var stack = new Stack<(int Indent, Node Node)>();
        stack.Push((-1, root));
        foreach (var line in lines)
        {
            while (stack.Peek().Indent >= line.Indent)
            {
                stack.Pop();
            }

            var node = new Node(line);
            stack.Peek().Node.Children.Add(node);
            if (line.Tokens[^1].Is(":"))
            {
                stack.Push((line.Indent, node));
            }
        }

        return root;
    }

    // ---------------------------------------------------------------- scopes

    private enum ItemKind
    {
        Import,
        Other
    }

    private sealed record Item(List<string> Lines, ItemKind Kind);

    /// <summary>Items with a blank line between imports and the rest and around blocks (imports stay together).</summary>
    private static List<string> Format(List<Item> items)
    {
        var lines = new List<string>();
        for (var index = 0; index < items.Count; index++)
        {
            var item = items[index];
            if (index > 0)
            {
                var previous = items[index - 1];
                var bothImports = previous.Kind == ItemKind.Import && item.Kind == ItemKind.Import;
                if (previous.Kind != item.Kind || (!bothImports && (previous.Lines.Count > 1 || item.Lines.Count > 1)))
                {
                    lines.Add(string.Empty);
                }
            }

            lines.AddRange(item.Lines);
        }

        return lines;
    }

    private List<Item> Scope(List<Node> statements, bool isClass)
    {
        var items = new List<Item>();
        if (_depth >= MaxDepth)
        {
            return items;
        }

        _depth++;
        try
        {
            ScopeItems(statements, isClass, items);
        }
        finally
        {
            _depth--;
        }

        return items;
    }

    private void ScopeItems(List<Node> statements, bool isClass, List<Item> items)
    {
        var decorators = new List<Node>();
        for (var index = 0; index < statements.Count; index++)
        {
            var node = statements[index];
            var t = node.Tokens;
            if (t[0].Is("@"))
            {
                decorators.Add(node);
                continue;
            }

            var pending = decorators;
            decorators = [];
            var first = t[0];
            if (first.IsName("def") || (first.IsName("async") && t.Count > 1 && t[1].IsName("def")))
            {
                AddIfAny(items, Function(node, pending), ItemKind.Other);
            }
            else if (first.IsName("class") && t.Count > 1 && t[1].Kind == PyTokenKind.Name)
            {
                AddIfAny(items, Class(node, pending), ItemKind.Other);
            }
            else if (first.IsName("import") || (first.IsName("from") && t.Any(token => token.IsName("import"))))
            {
                items.Add(new Item(Import(t), ItemKind.Import));
            }
            else if (first.IsName("if") || first.IsName("try"))
            {
                var chainEnd = ChainEnd(statements, index);
                if (!IsMainGuard(t))
                {
                    AddIfAny(items, Chain(statements, index, chainEnd, isClass), ItemKind.Other);
                }

                index = chainEnd - 1;
            }
            else if (first.IsName("type") && t.Count > 2 && t[1].Kind == PyTokenKind.Name && (t[2].Is("=") || t[2].Is("[")))
            {
                // type Alias[T] = … (Python 3.12).
                if (IsShown(t[1].Text))
                {
                    items.Add(new Item([Assignment(t, 0)], ItemKind.Other));
                }
            }
            else if (AssignmentTargets(t) is { } targets)
            {
                if (targets.Any(IsShown))
                {
                    items.Add(new Item([Assignment(t, 0)], ItemKind.Other));
                }
            }
        }
    }

    private static void AddIfAny(List<Item> items, List<string>? lines, ItemKind kind)
    {
        if (lines is { Count: > 0 })
        {
            items.Add(new Item(lines, kind));
        }
    }

    private bool IsShown(string name)
    {
        return _includePrivate || !name.StartsWith('_') || IsDunder(name);
    }

    private static bool IsDunder(string name)
    {
        return name.Length > 4 && name.StartsWith("__", StringComparison.Ordinal) && name.EndsWith("__", StringComparison.Ordinal);
    }

    /// <summary><c>if __name__ == "__main__":</c> — the script part of a module.</summary>
    private static bool IsMainGuard(IReadOnlyList<PyToken> t)
    {
        return t.Count >= 4 && t[1].IsName("__name__") && t[2].Is("==") && t[3].Kind == PyTokenKind.String && t[3].Text.Contains("__main__", StringComparison.Ordinal);
    }

    /// <summary>The index after the clauses that continue the <c>if</c> or <c>try</c> at <paramref name="index"/>.</summary>
    private static int ChainEnd(List<Node> statements, int index)
    {
        var isIf = statements[index].Tokens[0].IsName("if");
        var end = index + 1;
        while (end < statements.Count)
        {
            var first = statements[end].Tokens[0];
            var continues = isIf
                ? first.IsName("elif") || first.IsName("else")
                : first.IsName("except") || first.IsName("else") || first.IsName("finally");
            if (!continues)
            {
                break;
            }

            end++;
        }

        return end;
    }

    /// <summary>The clauses of an <c>if</c> or <c>try</c> chain, when one of them declares something; an empty clause gets <c>...</c>.</summary>
    private List<string>? Chain(List<Node> statements, int start, int end, bool isClass)
    {
        var bodies = new List<List<string>>();
        for (var index = start; index < end; index++)
        {
            var node = statements[index];
            bodies.Add(node.Tokens[^1].Is(":") ? Format(Scope(node.Children, isClass)) : []);
        }

        if (bodies.All(body => body.Count == 0))
        {
            return null;
        }

        var lines = new List<string>();
        for (var index = start; index < end; index++)
        {
            var tokens = statements[index].Tokens;
            var header = HeaderColon(tokens, 0);
            lines.Add(Render(tokens, 0, header) + ":");
            var body = bodies[index - start];
            lines.AddRange(body.Count == 0 ? [Indent + "..."] : body.Select(line => line.Length == 0 ? line : Indent + line));
        }

        return lines;
    }

    // ---------------------------------------------------------------- declarations

    /// <summary><c>[async] def name[T](params) -> R: ...</c> with its decorators; null when private.</summary>
    private List<string>? Function(Node node, List<Node> decorators)
    {
        var t = node.Tokens;
        var defIndex = t[0].IsName("async") ? 1 : 0;
        if (defIndex + 1 >= t.Count || t[defIndex + 1].Kind != PyTokenKind.Name || !IsShown(t[defIndex + 1].Text))
        {
            return null;
        }

        var lines = decorators.Select(Decorator).ToList();
        var match = MatchBrackets(t);
        var open = defIndex + 2;
        if (open < t.Count && t[open].Is("["))
        {
            open = match[open] + 1;
        }

        if (open >= t.Count || !t[open].Is("("))
        {
            // Malformed: the line as written, without a body.
            lines.Add(Render(t, 0, HeaderColon(t, 0)) + ": ...");
            return lines;
        }

        var close = match[open];
        var colon = HeaderColon(t, close + 1);
        var head = Render(t, 0, open);
        var parameters = Parameters(t, open + 1, close);
        var returns = colon > close + 1 ? " " + Render(t, close + 1, colon) : string.Empty;
        var oneLine = $"{head}({string.Join(", ", parameters)}){returns}: ...";
        if (oneLine.Length <= MaxLineLength || parameters.Count == 0)
        {
            lines.Add(oneLine);
        }
        else
        {
            // Too long for one line: a parameter per line, as black formats it.
            lines.Add(head + "(");
            lines.AddRange(parameters.Select(parameter => Indent + parameter + ","));
            lines.Add($"){returns}: ...");
        }

        return lines;
    }

    /// <summary>The parameters between the brackets, each with its default summed up.</summary>
    private static List<string> Parameters(IReadOnlyList<PyToken> t, int from, int to)
    {
        var match = MatchBrackets(t);
        var parameters = new List<string>();
        var start = from;
        for (var index = from; index <= to; index++)
        {
            if (index < to && !t[index].Is(","))
            {
                if (t[index].Kind == PyTokenKind.Operator && t[index].Text is "(" or "[" or "{" && match[index] > index)
                {
                    index = Math.Min(match[index], to - 1);
                }

                continue;
            }

            if (index > start)
            {
                var equals = -1;
                for (var j = start; j < index; j++)
                {
                    if (t[j].Is("="))
                    {
                        equals = j;
                        break;
                    }

                    if (t[j].Kind == PyTokenKind.Operator && t[j].Text is "(" or "[" or "{" && match[j] > j)
                    {
                        j = Math.Min(match[j], index - 1);
                    }
                }

                parameters.Add(equals < 0
                    ? Render(t, start, index)
                    : $"{Render(t, start, equals)}{(t[equals].Start > t[equals - 1].End ? " = " : "=")}{Summarize(t, equals + 1, index, MaxDefaultLength)}");
            }

            start = index + 1;
        }

        return parameters;
    }

    /// <summary><c>class Name[T](Bases):</c> with its members; <c>class Name: ...</c> when it shows none; null when private.</summary>
    private List<string>? Class(Node node, List<Node> decorators)
    {
        var t = node.Tokens;
        if (!IsShown(t[1].Text))
        {
            return null;
        }

        var lines = decorators.Select(Decorator).ToList();
        var colon = HeaderColon(t, 2);
        var header = Render(t, 0, colon);
        var members = t[^1].Is(":") && colon == t.Count - 1 ? Format(Scope(node.Children, isClass: true)) : [];
        if (members.Count == 0)
        {
            lines.Add(header + ": ...");
            return lines;
        }

        lines.Add(header + ":");
        lines.AddRange(members.Select(line => line.Length == 0 ? line : Indent + line));
        return lines;
    }

    /// <summary><c>@name</c> or <c>@name(arguments)</c>; long arguments are summed up, a leading string (a route) kept.</summary>
    private static string Decorator(Node node)
    {
        var t = node.Tokens;
        var text = Render(t, 0, t.Count);
        if (text.Length <= MaxDecoratorLength)
        {
            return text;
        }

        var open = -1;
        for (var index = 1; index < t.Count; index++)
        {
            if (t[index].Is("("))
            {
                open = index;
                break;
            }
        }

        if (open < 0 || MatchBrackets(t)[open] != t.Count - 1)
        {
            return "@" + Summarize(t, 1, t.Count, MaxDecoratorLength);
        }

        var callee = Render(t, 0, open);
        var firstArgument = open + 1 < t.Count && t[open + 1].Kind == PyTokenKind.String && !ContainsLineBreak(t[open + 1].Text) && open + 2 < t.Count && (t[open + 2].Is(",") || t[open + 2].Is(")"))
            ? t[open + 1].Text
            : null;
        return firstArgument is null ? $"{callee}(...)" : $"{callee}({firstArgument}, ...)";
    }

    /// <summary>
    /// <c>import a, b</c>, <c>from x import a, b as c</c> on one line (parentheses dropped);
    /// longer than a line, one name per line in parentheses.
    /// </summary>
    private static List<string> Import(IReadOnlyList<PyToken> t)
    {
        var importIndex = 0;
        while (importIndex < t.Count && !t[importIndex].IsName("import"))
        {
            importIndex++;
        }

        if (t[0].IsName("import") || importIndex + 1 >= t.Count)
        {
            return [Render(t, 0, t.Count)];
        }

        var from = importIndex + 1;
        var to = t.Count;
        if (t[from].Is("("))
        {
            from++;
            to = t[^1].Is(")") ? t.Count - 1 : t.Count;
        }

        var names = new List<string>();
        var start = from;
        for (var index = from; index <= to; index++)
        {
            if (index == to || t[index].Is(","))
            {
                if (index > start)
                {
                    names.Add(Render(t, start, index));
                }

                start = index + 1;
            }
        }

        var head = Render(t, 0, importIndex + 1);
        var oneLine = $"{head} {string.Join(", ", names)}";
        if (oneLine.Length <= MaxLineLength || names.Count < 2)
        {
            return [oneLine];
        }

        var lines = new List<string> { head + " (" };
        lines.AddRange(names.Select(name => Indent + name + ","));
        lines.Add(")");
        return lines;
    }

    /// <summary>
    /// The names a statement assigns: <c>a = …</c>, <c>a = b = …</c>, <c>a, b = …</c>,
    /// <c>a: int = …</c>, <c>a: int</c>. Null when it is no assignment of names (an attribute,
    /// an item, an augmented assignment, an expression).
    /// </summary>
    private static List<string>? AssignmentTargets(IReadOnlyList<PyToken> t)
    {
        if (t[0].Kind != PyTokenKind.Name && !t[0].Is("(") && !t[0].Is("[") && !t[0].Is("*"))
        {
            return null;
        }

        // a: annotation [= value]
        if (t.Count >= 3 && t[0].Kind == PyTokenKind.Name && t[1].Is(":"))
        {
            return IsKeyword(t[0].Text) ? null : [t[0].Text];
        }

        var targets = new List<string>();
        var segmentStart = 0;
        var match = MatchBrackets(t);
        var sawEquals = false;
        for (var index = 0; index < t.Count; index++)
        {
            var token = t[index];
            if (token.Kind == PyTokenKind.Operator && token.Text is "(" or "[" or "{" && match[index] > index)
            {
                index = match[index];
                continue;
            }

            if (token.IsName("lambda"))
            {
                // The value: "=" after it is a default of the lambda.
                break;
            }

            if (!token.Is("="))
            {
                continue;
            }

            sawEquals = true;
            // The segment before "=" must be names: a, b / (a, b) / [a, *b]; not x.y, x[0] or f().
            for (var j = segmentStart; j < index; j++)
            {
                var part = t[j];
                if (part.Kind == PyTokenKind.Name && !IsKeyword(part.Text))
                {
                    if (j + 1 < index && t[j + 1].Kind == PyTokenKind.Operator && t[j + 1].Text is "." or "[" or "(")
                    {
                        return null;
                    }

                    targets.Add(part.Text);
                }
                else if (part.Kind != PyTokenKind.Operator || part.Text is not ("," or "(" or ")" or "[" or "]" or "*"))
                {
                    return null;
                }
            }

            segmentStart = index + 1;
        }

        return sawEquals && targets.Count > 0 ? targets : null;
    }

    private static bool IsKeyword(string name)
    {
        return name is "def" or "class" or "if" or "elif" or "else" or "for" or "while" or "try" or "except" or "finally" or "with"
            or "return" or "yield" or "import" or "from" or "raise" or "assert" or "del" or "pass" or "break" or "continue" or "global"
            or "nonlocal" or "lambda" or "not" or "and" or "or" or "in" or "is" or "await" or "async";
    }

    /// <summary>Targets and annotation as written, the value (after the last <c>=</c>) summed up.</summary>
    private static string Assignment(IReadOnlyList<PyToken> t, int start)
    {
        var match = MatchBrackets(t);
        var lastEquals = -1;
        for (var index = start; index < t.Count; index++)
        {
            if (t[index].Kind == PyTokenKind.Operator && t[index].Text is "(" or "[" or "{" && match[index] > index)
            {
                index = match[index];
            }
            else if (t[index].IsName("lambda"))
            {
                break;
            }
            else if (t[index].Is("="))
            {
                lastEquals = index;
            }
        }

        if (lastEquals < 0)
        {
            return Render(t, start, t.Count);
        }

        var spaced = t[lastEquals].Start > t[lastEquals - 1].End;
        return $"{Render(t, start, lastEquals)}{(spaced ? " = " : "=")}{Summarize(t, lastEquals + 1, t.Count, MaxValueLength)}";
    }

    // ---------------------------------------------------------------- tokens

    /// <summary>The index of the matching bracket of each bracket of the line (its own index when unmatched).</summary>
    private static int[] MatchBrackets(IReadOnlyList<PyToken> t)
    {
        var match = new int[t.Count];
        var stack = new Stack<int>();
        for (var index = 0; index < t.Count; index++)
        {
            match[index] = index;
            var token = t[index];
            if (token.Kind != PyTokenKind.Operator)
            {
                continue;
            }

            if (token.Text is "(" or "[" or "{")
            {
                stack.Push(index);
            }
            else if (token.Text is ")" or "]" or "}" && stack.Count > 0)
            {
                var open = stack.Pop();
                match[open] = index;
                match[index] = open;
            }
        }

        return match;
    }

    /// <summary>
    /// The <c>:</c> that ends a block header from <paramref name="from"/>: the first one outside
    /// brackets not taken by a <c>lambda</c>; the end of the line when there is none.
    /// </summary>
    private static int HeaderColon(IReadOnlyList<PyToken> t, int from)
    {
        var match = MatchBrackets(t);
        var lambdas = 0;
        for (var index = from; index < t.Count; index++)
        {
            var token = t[index];
            if (token.Kind == PyTokenKind.Operator && token.Text is "(" or "[" or "{" && match[index] > index)
            {
                index = match[index];
            }
            else if (token.IsName("lambda"))
            {
                lambdas++;
            }
            else if (token.Is(":"))
            {
                if (lambdas == 0)
                {
                    return index;
                }

                lambdas--;
            }
        }

        return t.Count;
    }

    /// <summary>
    /// A value summed up when longer than <paramref name="maxLength"/>: <c>lambda x: ...</c>,
    /// <c>Callee(...)</c>, <c>[...]</c>, <c>{...}</c>, <c>(...)</c> or <c>...</c>.
    /// </summary>
    private static string Summarize(IReadOnlyList<PyToken> t, int from, int to, int maxLength)
    {
        if (from >= to)
        {
            return "...";
        }

        var text = Render(t, from, to);
        if (text.Length <= maxLength)
        {
            return text;
        }

        var match = MatchBrackets(t);
        var first = t[from];
        if (first.IsName("lambda"))
        {
            var colon = HeaderColon(t, from + 1);
            return colon < to ? $"{Render(t, from, colon)}: ..." : "...";
        }

        if (first.Kind == PyTokenKind.Operator && first.Text is "(" or "[" or "{" && match[from] == to - 1)
        {
            return first.Text switch { "(" => "(...)", "[" => "[...]", _ => "{...}" };
        }

        if (first.Kind == PyTokenKind.Name && t[to - 1].Is(")"))
        {
            // A call: a dotted name, then the arguments.
            var index = from + 1;
            while (index + 1 < to && t[index].Is(".") && t[index + 1].Kind == PyTokenKind.Name)
            {
                index += 2;
            }

            if (t[index].Is("(") && match[index] == to - 1)
            {
                var callee = Render(t, from, index);
                if (callee.Length <= maxLength)
                {
                    // A short first positional argument says most: ForeignKey(User, ...).
                    var argument = FirstPositionalArgument(t, index, to - 1);
                    return argument is not null && callee.Length + argument.Length <= maxLength
                        ? $"{callee}({argument}, ...)"
                        : callee + "(...)";
                }
            }
        }

        return "...";
    }

    /// <summary>The first argument of a call when it is positional, short and a name, a dotted name, a string or a call of one string (<c>_("name")</c>); null otherwise.</summary>
    private static string? FirstPositionalArgument(IReadOnlyList<PyToken> t, int open, int close)
    {
        var end = open + 1;
        var match = MatchBrackets(t);
        while (end < close && !t[end].Is(","))
        {
            end = t[end].Kind == PyTokenKind.Operator && t[end].Text is "(" or "[" or "{" && match[end] > end ? match[end] + 1 : end + 1;
        }

        if (end == open + 1 || end >= close || (end > open + 2 && t[open + 2].Is("=")) || t[open + 1].Is("*") || t[open + 1].Is("**"))
        {
            return null;
        }

        var simple = true;
        for (var index = open + 1; index < end && simple; index++)
        {
            var token = t[index];
            simple = (token.Kind == PyTokenKind.Name && !IsKeyword(token.Text) && token.Text is not ("None" or "True" or "False" or "if" or "else")) ||
                (token.Kind == PyTokenKind.String && !ContainsLineBreak(token.Text)) || token.Is(".") || token.Is("(") || token.Is(")");
        }

        var text = simple ? Render(t, open + 1, end) : null;
        return text is { Length: <= 30 } ? text : null;
    }

    private static bool ContainsLineBreak(string text)
    {
        return text.AsSpan().IndexOfAny('\n', '\r') >= 0;
    }

    /// <summary>
    /// The tokens on one line, with a space where the source had space (line breaks inside
    /// brackets become spaces), none after an opening bracket or before a closing one, and the
    /// trailing comma of a bracket with several items left out. A string spanning lines is <c>"..."</c>.
    /// </summary>
    private static string Render(IReadOnlyList<PyToken> t, int from, int to)
    {
        var text = new StringBuilder();
        var commas = new Stack<int>();
        to = Math.Min(to, t.Count);
        for (var index = from; index < to; index++)
        {
            var token = t[index];
            var piece = token.Kind == PyTokenKind.String && ContainsLineBreak(token.Text) ? ElidedString(token.Text) : token.Text;
            var isCloser = token.Kind == PyTokenKind.Operator && token.Text is ")" or "]" or "}";
            if (isCloser)
            {
                var count = commas.Count > 0 ? commas.Pop() : 0;
                TrimEnd(text);
                if (count >= 2 && text.Length > 0 && text[^1] == ',')
                {
                    text.Length--;
                }
            }
            else if (index > from)
            {
                var previous = t[index - 1];
                var gap = token.Start > previous.End;
                var afterOpener = previous.Kind == PyTokenKind.Operator && previous.Text is "(" or "[" or "{";
                if (gap && !afterOpener && !token.Is(","))
                {
                    text.Append(' ');
                }
                else if (!gap && NeedsSpace(previous, token))
                {
                    text.Append(' ');
                }
            }

            if (token.Is(",") && commas.Count > 0)
            {
                commas.Push(commas.Pop() + 1);
            }

            text.Append(piece);
            if (token.Kind == PyTokenKind.Operator && token.Text is "(" or "[" or "{")
            {
                commas.Push(0);
            }
        }

        return text.ToString();
    }

    /// <summary>
    /// A string spanning lines as <c>"..."</c> with its prefix (f and t dropped: no fields are
    /// left), so it stays a string wherever it stood: <c>"...".split()</c>.
    /// </summary>
    private static string ElidedString(string text)
    {
        var quote = text.IndexOfAny(['"', '\'']);
        var prefix = quote > 0 ? new string([.. text[..quote].Where(letter => letter is not ('f' or 'F' or 't' or 'T'))]) : string.Empty;
        return prefix + "\"...\"";
    }

    /// <summary>Two words never touch (they could only be joined across a removed comment or line break).</summary>
    private static bool NeedsSpace(PyToken previous, PyToken token)
    {
        static bool IsWord(PyToken value) => value.Kind is PyTokenKind.Name or PyTokenKind.Number;
        return IsWord(previous) && IsWord(token);
    }

    private static void TrimEnd(StringBuilder text)
    {
        while (text.Length > 0 && text[^1] == ' ')
        {
            text.Length--;
        }
    }
}
