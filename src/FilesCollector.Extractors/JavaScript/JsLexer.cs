using System.Globalization;

namespace FilesCollector.Extractors.JavaScript;

internal enum JsTokenKind
{
    /// <summary>A name or a keyword (keywords are told apart by the parser, as many are contextual).</summary>
    Identifier,

    /// <summary><c>#name</c> of a class.</summary>
    PrivateName,
    Punctuator,
    String,

    /// <summary>A whole template literal, its <c>${}</c> parts included.</summary>
    Template,
    Regex,
    Number,

    /// <summary>A whole JSX element or fragment.</summary>
    Jsx,
    EndOfFile
}

/// <summary>A token of a JavaScript or TypeScript file.</summary>
/// <param name="NewlineBefore">A line break between the previous token and this one (for automatic semicolons).</param>
/// <param name="StartsLine">The token is the first character of its line (column 0, no indentation).</param>
internal sealed record JsToken(JsTokenKind Kind, string Text, int Start, int End, bool NewlineBefore, bool StartsLine = false)
{
    public bool Is(string text)
    {
        return (Kind is JsTokenKind.Punctuator or JsTokenKind.Identifier) && string.Equals(Text, text, StringComparison.Ordinal);
    }

    public bool IsPunctuator(string text)
    {
        return Kind == JsTokenKind.Punctuator && string.Equals(Text, text, StringComparison.Ordinal);
    }

    public bool IsIdentifier(string text)
    {
        return Kind == JsTokenKind.Identifier && string.Equals(Text, text, StringComparison.Ordinal);
    }
}

/// <summary>
/// The tokens of a JavaScript or TypeScript file. Comments are skipped; strings, template
/// literals (with nested <c>${}</c>), regular expressions and JSX elements are single tokens,
/// so nothing inside them is taken for code: <c>"src/*"</c> does not open a comment and a
/// <c>{</c> in a string does not open a block.
/// </summary>
/// <remarks>
/// Never fails: an unterminated string, template, comment, regular expression or JSX element
/// ends at the end of its line or of the file and sets <see cref="HasErrors"/>.
/// </remarks>
internal sealed class JsLexer
{
    // Longest first.
    private static readonly string[] Punctuators =
    [
        ">>>=", "...", "===", "!==", "**=", "<<=", ">>=", ">>>", "&&=", "||=", "??=",
        "=>", "==", "!=", "<=", ">=", "&&", "||", "??", "?.", "++", "--", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=", "**", "<<", ">>"
    ];

    // After these keywords an expression starts: "/" opens a regular expression, "<" may open JSX.
    private static readonly HashSet<string> ExpressionKeywords = new(StringComparer.Ordinal)
    {
        "return", "typeof", "instanceof", "in", "of", "new", "delete", "void", "throw", "case", "do", "else", "yield", "await", "extends", "default"
    };

    // Templates and JSX inside "${…}" and "{…}" are read recursively; deeper than this
    // (never in real code) the rest of the file is given up instead of the stack.
    private const int MaxNesting = 200;

    private readonly string _source;
    private readonly bool _allowJsx;
    private readonly bool _isTypeScript;
    private readonly List<JsToken> _tokens = [];
    private int _position;
    private bool _newlineBefore;
    private int _nesting;

    // The nesting limit was hit: the rest of the file is given up, never read again.
    private bool _exhausted;

    // A JSX element ran into the end of the file: "<" is an operator from here on, so an
    // unclosed element is not tried again from each of its children (linear time).
    private bool _jsxDisabled;

    // A regular expression tried before this position did not end on its line: later
    // tries on the same line would not either (linear time on long minified lines).
    private int _regexFailedUntil = -1;

    private JsLexer(string source, bool allowJsx, bool isTypeScript)
    {
        _source = source;
        _allowJsx = allowJsx;
        _isTypeScript = isTypeScript;
    }

    /// <summary>An unterminated string, template, comment, regular expression or JSX element was found.</summary>
    public bool HasErrors { get; private set; }

    /// <param name="source">The text of the file.</param>
    /// <param name="allowJsx">Whether <c>&lt;</c> in an expression opens JSX (.jsx, .tsx and plain JavaScript).</param>
    /// <param name="isTypeScript">TypeScript: in .tsx, <c>&lt;T,&gt;</c> and <c>&lt;T extends …&gt;</c> are type parameters, not JSX.</param>
    public static (IReadOnlyList<JsToken> Tokens, bool HasErrors) Tokenize(string source, bool allowJsx, bool isTypeScript)
    {
        var lexer = new JsLexer(source, allowJsx, isTypeScript);
        lexer.Run();
        return (lexer._tokens, lexer.HasErrors);
    }

    private void Run()
    {
        if (_source.StartsWith("#!", StringComparison.Ordinal))
        {
            SkipLine();
        }

        while (NextToken() is { } token)
        {
            _tokens.Add(token);
        }

        _tokens.Add(new JsToken(JsTokenKind.EndOfFile, string.Empty, _source.Length, _source.Length, true));
    }

    /// <summary>The next token, or null at the end of the file.</summary>
    private JsToken? NextToken()
    {
        SkipTrivia();
        if (_position >= _source.Length)
        {
            return null;
        }

        var start = _position;
        var newline = _newlineBefore;
        _newlineBefore = false;
        var c = _source[_position];
        JsTokenKind kind;
        if (IsIdentifierStart(c) || (c == '\\' && Peek(1) == 'u'))
        {
            ScanIdentifier();
            kind = JsTokenKind.Identifier;
        }
        else if (c == '#' && _position + 1 < _source.Length && IsIdentifierStart(_source[_position + 1]))
        {
            _position++;
            ScanIdentifier();
            kind = JsTokenKind.PrivateName;
        }
        else if (char.IsAsciiDigit(c) || (c == '.' && char.IsAsciiDigit(Peek(1))))
        {
            ScanNumber();
            kind = JsTokenKind.Number;
        }
        else if (c is '"' or '\'')
        {
            ScanString(c);
            kind = JsTokenKind.String;
        }
        else if (c == '`')
        {
            ScanTemplate();
            kind = JsTokenKind.Template;
        }
        else if (c == '/' && ExpressionMayStart() && TryScanRegex())
        {
            kind = JsTokenKind.Regex;
        }
        else if (c == '<' && _allowJsx && !_jsxDisabled && ExpressionMayStart() && LooksLikeJsx() && TryScanJsx())
        {
            kind = JsTokenKind.Jsx;
        }
        else
        {
            ScanPunctuator();
            kind = JsTokenKind.Punctuator;
        }

        var startsLine = start == 0 || _source[start - 1] is '\n' or '\r';
        return new JsToken(kind, _source[start.._position], start, _position, newline, startsLine);
    }

    private char Peek(int offset)
    {
        var index = _position + offset;
        return index < _source.Length ? _source[index] : '\0';
    }

    private void SkipTrivia()
    {
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c is '\n' or '\r' or '\u2028' or '\u2029')
            {
                _newlineBefore = true;
                _position++;
            }
            else if (char.IsWhiteSpace(c) || c == '\uFEFF')
            {
                _position++;
            }
            else if (c == '/' && Peek(1) == '/')
            {
                SkipLine();
            }
            else if (c == '/' && Peek(1) == '*')
            {
                var end = _source.IndexOf("*/", _position + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    HasErrors = true;
                    end = _source.Length - 2;
                }

                if (_source.AsSpan(_position, end + 2 - _position).IndexOfAny('\n', '\r') >= 0)
                {
                    _newlineBefore = true;
                }

                _position = end + 2;
            }
            else
            {
                return;
            }
        }
    }

    private void SkipLine()
    {
        while (_position < _source.Length && _source[_position] is not ('\n' or '\r'))
        {
            _position++;
        }
    }

    private static bool IsIdentifierStart(char c)
    {
        return char.IsLetter(c) || c is '_' or '$' || CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.LetterNumber;
    }

    private static bool IsIdentifierPart(char c)
    {
        return IsIdentifierStart(c) || char.IsDigit(c) || c is '\u200C' or '\u200D' ||
            CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.ConnectorPunctuation;
    }

    private void ScanIdentifier()
    {
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (IsIdentifierPart(c))
            {
                _position++;
            }
            else if (c == '\\' && Peek(1) == 'u')
            {
                _position += 2;
            }
            else
            {
                return;
            }
        }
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

    /// <summary>A string ends at its quote, or (unterminated) at the end of the line.</summary>
    private void ScanString(char quote)
    {
        _position++;
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c == '\\')
            {
                _position += 2;
            }
            else if (c == quote)
            {
                _position++;
                return;
            }
            else if (c is '\n' or '\r')
            {
                HasErrors = true;
                return;
            }
            else
            {
                _position++;
            }
        }

        _position = Math.Min(_position, _source.Length);
        HasErrors = true;
    }

    /// <summary>A template literal, its <c>${…}</c> parts read as code (with nested strings and templates).</summary>
    private void ScanTemplate()
    {
        _position++;
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c == '\\')
            {
                _position += 2;
            }
            else if (c == '`')
            {
                _position++;
                return;
            }
            else if (c == '$' && Peek(1) == '{')
            {
                _position += 2;
                SkipCodeUntilClosingBrace();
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
    /// Reads code tokens until the <c>}</c> that closes the brace just opened. The tokens are
    /// kept while reading (the previous token decides between a regular expression and a
    /// division) and dropped afterwards: they belong to the template or JSX token.
    /// </summary>
    private void SkipCodeUntilClosingBrace()
    {
        if (_nesting >= MaxNesting || _exhausted)
        {
            HasErrors = true;
            _exhausted = true;
            _position = _source.Length;
            return;
        }

        _nesting++;
        var saved = _tokens.Count;
        var savedNewline = _newlineBefore;
        _tokens.Add(new JsToken(JsTokenKind.Punctuator, "{", _position, _position, false));
        try
        {
            var depth = 1;
            while (NextToken() is { } token)
            {
                _tokens.Add(token);
                if (token.IsPunctuator("{"))
                {
                    depth++;
                }
                else if (token.IsPunctuator("}") && --depth == 0)
                {
                    return;
                }
            }

            HasErrors = true;
        }
        finally
        {
            TrimTokens(saved);
            _newlineBefore = savedNewline;
            _nesting--;
        }
    }

    /// <summary>Whether an operand may start here (so "/" is a regular expression and "&lt;" may be JSX).</summary>
    private bool ExpressionMayStart()
    {
        if (_tokens.Count == 0)
        {
            return true;
        }

        var previous = _tokens[^1];
        return previous.Kind switch
        {
            JsTokenKind.Punctuator => previous.Text is not (")" or "]" or "}" or "++" or "--"),
            JsTokenKind.Identifier => ExpressionKeywords.Contains(previous.Text),
            _ => false
        };
    }

    /// <summary>A regular expression literal; false (nothing read) when the line ends first.</summary>
    private bool TryScanRegex()
    {
        var start = _position;
        if (start < _regexFailedUntil)
        {
            return false;
        }

        _position++;
        var inClass = false;
        while (_position < _source.Length)
        {
            var c = _source[_position];
            if (c is '\n' or '\r')
            {
                break;
            }

            if (c == '\\')
            {
                _position += 2;
                continue;
            }

            if (c == '[')
            {
                inClass = true;
            }
            else if (c == ']')
            {
                inClass = false;
            }
            else if (c == '/' && !inClass)
            {
                _position++;
                while (_position < _source.Length && IsIdentifierPart(_source[_position]))
                {
                    _position++;
                }

                return true;
            }

            _position++;
        }

        _regexFailedUntil = _position;
        _position = start;
        return false;
    }

    /// <summary>
    /// "&lt;Tag", "&lt;&gt;" or "&lt;/": JSX. In TypeScript, "&lt;T," and "&lt;T extends" open type
    /// parameters of a generic arrow function instead.
    /// </summary>
    private bool LooksLikeJsx()
    {
        var next = Peek(1);
        if (next == '>')
        {
            return true;
        }

        if (!IsIdentifierStart(next))
        {
            return false;
        }

        if (!_isTypeScript)
        {
            return true;
        }

        var index = _position + 1;
        while (index < _source.Length && IsIdentifierPart(_source[index]))
        {
            index++;
        }

        while (index < _source.Length && _source[index] is ' ' or '\t')
        {
            index++;
        }

        return !(index < _source.Length && (_source[index] == ',' || _source.AsSpan(index).StartsWith("extends ", StringComparison.Ordinal)));
    }

    /// <summary>A whole JSX element with its children; false (nothing read) when it does not close.</summary>
    private bool TryScanJsx()
    {
        var start = _position;
        var savedTokens = _tokens.Count;
        var savedErrors = HasErrors;
        var savedNewline = _newlineBefore;
        var depth = 0;
        while (_position < _source.Length)
        {
            if (_source[_position] != '<')
            {
                // Text between tags: no strings, no code.
                if (_source[_position] == '{')
                {
                    _position++;
                    SkipCodeUntilClosingBrace();
                }
                else
                {
                    _position++;
                }

                continue;
            }

            _position++;
            if (Peek(0) == '/')
            {
                // A closing tag.
                var close = _source.IndexOf('>', _position);
                if (close < 0)
                {
                    _position = _source.Length;
                    break;
                }

                _position = close + 1;
                if (--depth <= 0)
                {
                    TrimTokens(savedTokens);
                    return true;
                }

                continue;
            }

            // An opening tag: its name, then attributes.
            while (_position < _source.Length && (IsIdentifierPart(_source[_position]) || _source[_position] is '.' or ':' or '-'))
            {
                _position++;
            }

            var selfClosing = false;
            var closed = false;
            while (_position < _source.Length && !closed)
            {
                var c = _source[_position];
                if (c == '{')
                {
                    _position++;
                    SkipCodeUntilClosingBrace();
                }
                else if (c is '"' or '\'')
                {
                    ScanString(c);
                }
                else if (c == '/' && Peek(1) == '>')
                {
                    _position += 2;
                    selfClosing = true;
                    closed = true;
                }
                else if (c == '>')
                {
                    _position++;
                    closed = true;
                }
                else if (IsIdentifierPart(c) || char.IsWhiteSpace(c) || c is '=' or '-' or ':' or '.')
                {
                    _position++;
                }
                else
                {
                    // Not an attribute ("a <b;", "<T>(x)"): not JSX.
                    break;
                }
            }

            if (!closed)
            {
                break;
            }

            if (selfClosing)
            {
                if (depth == 0)
                {
                    TrimTokens(savedTokens);
                    return true;
                }
            }
            else
            {
                depth++;
            }
        }

        if (_exhausted)
        {
            // The nesting limit was hit inside: the element takes the rest of the file.
            TrimTokens(savedTokens);
            return true;
        }

        // Not JSX after all ("<" read as an operator), or never closed: where an operand
        // starts, "<Tag" can only be JSX, so one that runs into the end of the file is an error.
        var unclosed = _position >= _source.Length;
        _jsxDisabled |= unclosed;
        _position = start;
        TrimTokens(savedTokens);
        HasErrors = savedErrors || unclosed;
        _newlineBefore = savedNewline;
        return false;
    }

    /// <summary>Tokens read inside JSX expressions are part of the JSX token, not of the list.</summary>
    private void TrimTokens(int count)
    {
        if (_tokens.Count > count)
        {
            _tokens.RemoveRange(count, _tokens.Count - count);
        }
    }

    private void ScanPunctuator()
    {
        foreach (var punctuator in Punctuators)
        {
            if (string.CompareOrdinal(_source, _position, punctuator, 0, punctuator.Length) == 0)
            {
                // "?." followed by a digit is "?" then a number ("a?.5:b").
                if (punctuator == "?." && char.IsAsciiDigit(Peek(2)))
                {
                    break;
                }

                _position += punctuator.Length;
                return;
            }
        }

        _position++;
    }
}
