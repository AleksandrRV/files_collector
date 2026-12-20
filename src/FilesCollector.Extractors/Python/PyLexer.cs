namespace FilesCollector.Extractors.Python;

internal enum PyTokenKind
{
    Name,
    Number,

    /// <summary>A whole string literal with its prefix: triple-quoted strings and f-strings (with their <c>{…}</c> fields) included.</summary>
    String,
    Operator
}

/// <summary>A token of a Python file.</summary>
internal sealed record PyToken(PyTokenKind Kind, string Text, int Start, int End)
{
    public bool Is(string text)
    {
        return Kind is PyTokenKind.Operator or PyTokenKind.Name && string.Equals(Text, text, StringComparison.Ordinal);
    }

    public bool IsName(string text)
    {
        return Kind == PyTokenKind.Name && string.Equals(Text, text, StringComparison.Ordinal);
    }
}

/// <summary>A logical line: physical lines joined inside brackets and after <c>\</c>.</summary>
/// <param name="Indent">The column of its first token (a tab advances to the next multiple of 8).</param>
/// <param name="Line">The number (from 1) of its first physical line.</param>
internal sealed record PyLine(int Indent, IReadOnlyList<PyToken> Tokens, int Line);

/// <summary>
/// The logical lines of a Python file. Comments and blank lines are skipped; strings
/// (single-, triple-quoted, with any prefix) are single tokens, f-strings and t-strings
/// with their replacement fields read as code — nested strings, even with the same quotes
/// (PEP 701), and format specs (<c>{x:'^{width}}</c>) included — so nothing in a string is
/// taken for code.
/// </summary>
/// <remarks>
/// Never fails: an unterminated string ends at the end of its line (a triple-quoted one at
/// the end of the file), and a bracket left open ends at the next line that starts at column
/// 0 with <c>def</c>, <c>class</c>, <c>import</c>, <c>from</c> or a decorator — words that
/// cannot stand inside brackets — so one error does not swallow the rest of the file. Each
/// sets <see cref="HasErrors"/>.
/// </remarks>
internal sealed class PyLexer
{
    // Longest first.
    private static readonly string[] Operators =
    [
        "**=", "//=", ">>=", "<<=", "...", "->", ":=", "**", "//", "<<", ">>", "<=", ">=", "==", "!=",
        "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "@="
    ];

    // Replacement fields of f-strings are read recursively; deeper than this (never in
    // real code) the rest of the file is given up instead of the stack.
    private const int MaxNesting = 200;

    private readonly string _source;
    private readonly List<PyLine> _lines = [];
    private List<PyToken> _tokens = [];
    private int _position;
    private int _depth;
    private int _lineNumber = 1;
    private int _nesting;

    private PyLexer(string source)
    {
        _source = source;
    }

    public bool HasErrors { get; private set; }

    public static (IReadOnlyList<PyLine> Lines, bool HasErrors) Tokenize(string source)
    {
        var lexer = new PyLexer(source);
        lexer.Run();
        return (lexer._lines, lexer.HasErrors);
    }

    private char Peek(int offset)
    {
        var index = _position + offset;
        return index < _source.Length ? _source[index] : '\0';
    }

    private void Run()
    {
        if (_source.Length > 0 && _source[0] == '\uFEFF')
        {
            _position = 1;
        }

        while (_position < _source.Length)
        {
            // The start of a physical line: its indentation.
            var indent = MeasureIndent();
            if (_position >= _source.Length)
            {
                break;
            }

            var c = _source[_position];
            if (c is '\n' or '\r')
            {
                SkipNewline();
                continue;
            }

            if (c == '#')
            {
                SkipToEndOfLine();
                continue;
            }

            ReadLogicalLine(indent);
        }
    }

    private int MeasureIndent()
    {
        var column = 0;
        while (_position < _source.Length)
        {
            switch (_source[_position])
            {
                case ' ':
                    column++;
                    break;
                case '\t':
                    column = (column / 8 + 1) * 8;
                    break;
                case '\f':
                    column = 0;
                    break;
                default:
                    return column;
            }

            _position++;
        }

        return column;
    }

    private void SkipNewline()
    {
        if (_source[_position] == '\r' && Peek(1) == '\n')
        {
            _position++;
        }

        _position++;
        _lineNumber++;
    }

    private void SkipToEndOfLine()
    {
        while (_position < _source.Length && _source[_position] is not ('\n' or '\r'))
        {
            _position++;
        }
    }

    private void ReadLogicalLine(int indent)
    {
        _tokens = [];
        _depth = 0;
        var line = _lineNumber;
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c is ' ' or '\t' or '\f')
            {
                _position++;
            }
            else if (c == '#')
            {
                SkipToEndOfLine();
            }
            else if (c == '\\' && Peek(1) is '\n' or '\r')
            {
                _position++;
                SkipNewline();
            }
            else if (c is '\n' or '\r')
            {
                SkipNewline();
                if (_depth == 0)
                {
                    break;
                }

                if (NextLineEndsOpenBrackets())
                {
                    HasErrors = true;
                    break;
                }
            }
            else
            {
                _tokens.Add(NextToken());
            }
        }

        if (_depth > 0)
        {
            HasErrors = true;
        }

        if (_tokens.Count > 0)
        {
            _lines.Add(new PyLine(indent, _tokens, line));
        }
    }

    /// <summary>A line at column 0 starting with a word that cannot stand inside brackets: they were left open by mistake.</summary>
    private bool NextLineEndsOpenBrackets()
    {
        if (_position >= _source.Length || !IsIdentifierStart(_source[_position]) && _source[_position] != '@')
        {
            return false;
        }

        if (_source[_position] == '@')
        {
            return _position + 1 < _source.Length && IsIdentifierStart(_source[_position + 1]);
        }

        var end = _position;
        while (end < _source.Length && IsIdentifierPart(_source[end]))
        {
            end++;
        }

        var word = _source[_position..end];
        var followedBySpace = end < _source.Length && _source[end] is ' ' or '\t';
        return followedBySpace && word is "def" or "class" or "import" or "from";
    }

    private PyToken NextToken()
    {
        var start = _position;
        var c = _source[_position];
        PyTokenKind kind;
        if (IsIdentifierStart(c))
        {
            while (_position < _source.Length && IsIdentifierPart(_source[_position]))
            {
                _position++;
            }

            if (_position < _source.Length && _source[_position] is '"' or '\'' && IsStringPrefix(_source.AsSpan(start, _position - start)))
            {
                ScanString(_source.AsSpan(start, _position - start));
                kind = PyTokenKind.String;
            }
            else
            {
                kind = PyTokenKind.Name;
            }
        }
        else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(1))))
        {
            ScanNumber();
            kind = PyTokenKind.Number;
        }
        else if (c is '"' or '\'')
        {
            ScanString(ReadOnlySpan<char>.Empty);
            kind = PyTokenKind.String;
        }
        else
        {
            ScanOperator();
            kind = PyTokenKind.Operator;
        }

        return new PyToken(kind, _source[start.._position], start, _position);
    }

    private static bool IsIdentifierStart(char c)
    {
        return char.IsLetter(c) || c == '_' || (c > 127 && char.GetUnicodeCategory(c) == System.Globalization.UnicodeCategory.LetterNumber);
    }

    private static bool IsIdentifierPart(char c)
    {
        return IsIdentifierStart(c) || char.IsDigit(c) ||
            (c > 127 && char.GetUnicodeCategory(c) is System.Globalization.UnicodeCategory.NonSpacingMark or System.Globalization.UnicodeCategory.SpacingCombiningMark or System.Globalization.UnicodeCategory.ConnectorPunctuation);
    }

    /// <summary>r, b, u, f, t and their pairs (rb, br, fr, rf, tr, rt) in any case.</summary>
    private static bool IsStringPrefix(ReadOnlySpan<char> prefix)
    {
        if (prefix.Length is 0 or > 2)
        {
            return false;
        }

        var letters = prefix.ToString().ToLowerInvariant();
        return letters is "r" or "b" or "u" or "f" or "t" or "rb" or "br" or "fr" or "rf" or "tr" or "rt";
    }

    private void ScanNumber()
    {
        var isHex = _source[_position] == '0' && (Peek(1) | 0x20) is 'x' or 'b' or 'o';
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (char.IsAsciiLetterOrDigit(c) || c is '_' or '.')
            {
                _position++;
            }
            else if (c is '+' or '-' && !isHex && (_source[_position - 1] | 0x20) == 'e')
            {
                _position++;
            }
            else
            {
                return;
            }
        }
    }

    private void ScanOperator()
    {
        foreach (var op in Operators)
        {
            if (string.CompareOrdinal(_source, _position, op, 0, op.Length) == 0)
            {
                _position += op.Length;
                return;
            }
        }

        var c = _source[_position++];
        if (c is '(' or '[' or '{')
        {
            _depth++;
        }
        else if (c is ')' or ']' or '}')
        {
            if (_depth == 0)
            {
                HasErrors = true;
            }

            _depth = Math.Max(0, _depth - 1);
        }
    }

    /// <summary>A string from its opening quote (the prefix already read).</summary>
    private void ScanString(ReadOnlySpan<char> prefix)
    {
        var quote = _source[_position];
        var triple = Peek(1) == quote && Peek(2) == quote;
        var isFormatted = prefix.IndexOfAny("fFtT") >= 0;
        _position += triple ? 3 : 1;
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c == '\\')
            {
                // An escape, or a line continued inside the string; in raw strings a quote
                // after a backslash does not end the string either.
                if (Peek(1) is '\n' or '\r')
                {
                    _position++;
                    SkipNewline();
                }
                else if (isFormatted && Peek(1) is '{' or '}')
                {
                    // A backslash does not escape a brace of an f-string: "\{x}" has a field.
                    _position++;
                }
                else
                {
                    _position += 2;
                }
            }
            else if (c == quote && (!triple || (Peek(1) == quote && Peek(2) == quote)))
            {
                _position += triple ? 3 : 1;
                return;
            }
            else if (c is '\n' or '\r')
            {
                if (!triple)
                {
                    HasErrors = true;
                    return;
                }

                SkipNewline();
            }
            else if (isFormatted && c == '{')
            {
                if (Peek(1) == '{')
                {
                    _position += 2;
                }
                else
                {
                    _position++;
                    if (!ScanReplacementField(quote, triple))
                    {
                        // The string ended inside the field: at its closing quote (consumed), at
                        // the end of the line or of the file.
                        if (_position < _source.Length && _source[_position] == quote && !triple)
                        {
                            _position++;
                        }

                        return;
                    }
                }
            }
            else
            {
                _position++;
            }
        }

        _position = Math.Min(_position, _source.Length);
        HasErrors = true;
    }

    /// <summary>
    /// The code of a replacement field after its <c>{</c>, through its <c>}</c>. False when the
    /// string ends inside it (a line break in a single-quoted f-string outside brackets).
    /// </summary>
    private bool ScanReplacementField(char quote, bool triple)
    {
        if (_nesting >= MaxNesting)
        {
            HasErrors = true;
            _position = _source.Length;
            return false;
        }

        _nesting++;
        try
        {
            var depth = 0;
            while (_position < _source.Length)
            {
                var c = _source[_position];
                if (c is '\n' or '\r')
                {
                    if (!triple && depth == 0)
                    {
                        HasErrors = true;
                        return false;
                    }

                    SkipNewline();
                }
                else if (c == '#' && (triple || depth > 0))
                {
                    SkipToEndOfLine();
                }
                else if (c is '"' or '\'')
                {
                    ScanString(ReadOnlySpan<char>.Empty);
                }
                else if (IsIdentifierStart(c))
                {
                    var start = _position;
                    while (_position < _source.Length && IsIdentifierPart(_source[_position]))
                    {
                        _position++;
                    }

                    if (_position < _source.Length && _source[_position] is '"' or '\'' && IsStringPrefix(_source.AsSpan(start, _position - start)))
                    {
                        ScanString(_source.AsSpan(start, _position - start));
                    }
                }
                else if (c is '(' or '[' or '{')
                {
                    depth++;
                    _position++;
                }
                else if (c is ')' or ']')
                {
                    depth = Math.Max(0, depth - 1);
                    _position++;
                }
                else if (c == '}')
                {
                    _position++;
                    if (depth == 0)
                    {
                        return true;
                    }

                    depth--;
                }
                else if (c == ':' && depth == 0 && Peek(1) != '=')
                {
                    _position++;
                    return ScanFormatSpec(quote, triple);
                }
                else if (c == '\\' && Peek(1) is '\n' or '\r')
                {
                    _position++;
                    SkipNewline();
                }
                else
                {
                    _position++;
                }
            }

            HasErrors = true;
            return false;
        }
        finally
        {
            _nesting--;
        }
    }

    /// <summary>A format spec after <c>:</c>: literal text with nested replacement fields, through the field's <c>}</c>.</summary>
    private bool ScanFormatSpec(char quote, bool triple)
    {
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c == '}')
            {
                _position++;
                return true;
            }

            if (c == '{')
            {
                _position++;
                if (!ScanReplacementField(quote, triple))
                {
                    return false;
                }
            }
            else if (c is '\n' or '\r' || (c == quote && !triple))
            {
                // The string ends inside the field.
                HasErrors = true;
                return false;
            }
            else
            {
                _position++;
            }
        }

        HasErrors = true;
        return false;
    }
}
