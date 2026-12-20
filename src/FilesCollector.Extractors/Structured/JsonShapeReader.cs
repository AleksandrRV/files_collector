namespace FilesCollector.Extractors.Structured;

/// <summary>
/// The shape of a JSON file. Tolerant: comments (<c>//</c>, <c>/* */</c>), trailing commas,
/// single-quoted strings and unquoted keys (JSONC, JSON5) are read without a warning in any
/// file; anything else that is not JSON — a missing comma, an unterminated string, a bracket
/// left open, text after the value — sets <see cref="HasErrors"/>, and what could be read is
/// still shaped. Several values one after another (JSON lines) merge into one shape.
/// </summary>
internal sealed class JsonShapeReader
{
    // Values are read recursively; deeper than this (never in real files) a value is
    // skipped by counting brackets, without recursion.
    private const int MaxDepth = 200;

    private readonly string _s;
    private int _p;
    private int _depth;

    private JsonShapeReader(string source)
    {
        _s = source;
    }

    public bool HasErrors { get; private set; }

    /// <summary>The shape of the file, or null when it holds no value (empty, comments only).</summary>
    public static (DataShape? Shape, bool HasErrors) Read(string source)
    {
        var reader = new JsonShapeReader(source);
        var shape = reader.ReadAll();
        return (shape, reader.HasErrors);
    }

    private DataShape? ReadAll()
    {
        if (_s.Length > 0 && _s[0] == '\uFEFF')
        {
            _p = 1;
        }

        DataShape? shape = null;
        while (true)
        {
            SkipTrivia();
            if (_p >= _s.Length)
            {
                return shape;
            }

            if (_s[_p] is ',' or ']' or '}' or ':')
            {
                // Stray punctuation between values.
                HasErrors = true;
                _p++;
                continue;
            }

            var value = ReadValue();
            if (shape is null)
            {
                shape = value;
            }
            else
            {
                // A second value: JSON lines, or junk after the value.
                HasErrors = true;
                if (shape.IsArray && !value.IsArray && shape.Object is null)
                {
                    shape.AddItem(value);
                }
                else
                {
                    shape.Merge(value);
                }
            }
        }
    }

    private void SkipTrivia()
    {
        while (_p < _s.Length)
        {
            var c = _s[_p];
            if (char.IsWhiteSpace(c) || c == '\uFEFF')
            {
                _p++;
            }
            else if (c == '/' && _p + 1 < _s.Length && _s[_p + 1] == '/')
            {
                while (_p < _s.Length && _s[_p] is not ('\n' or '\r'))
                {
                    _p++;
                }
            }
            else if (c == '/' && _p + 1 < _s.Length && _s[_p + 1] == '*')
            {
                var end = _s.IndexOf("*/", _p + 2, StringComparison.Ordinal);
                if (end < 0)
                {
                    HasErrors = true;
                    _p = _s.Length;
                }
                else
                {
                    _p = end + 2;
                }
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>A value at the current position (after trivia); never fails.</summary>
    private DataShape ReadValue()
    {
        var c = _s[_p];
        switch (c)
        {
            case '{' or '[' when _depth >= MaxDepth:
                SkipNested();
                return c == '{' ? DataShape.NewObject() : DataShape.NewArray();
            case '{':
                return ReadObject();
            case '[':
                return ReadArray();
            case '"' or '\'':
                ReadString();
                return DataShape.Scalar(ScalarKinds.String);
            default:
                return ReadWord();
        }
    }

    private DataShape ReadObject()
    {
        _depth++;
        _p++;
        var shape = DataShape.NewObject();
        while (true)
        {
            SkipTrivia();
            if (_p >= _s.Length)
            {
                HasErrors = true;
                break;
            }

            var c = _s[_p];
            if (c == '}')
            {
                _p++;
                break;
            }

            if (c == ',')
            {
                _p++;
                continue;
            }

            if (c is ']' or ':')
            {
                HasErrors = true;
                _p++;
                if (c == ']')
                {
                    break;
                }

                continue;
            }

            var key = c is '"' or '\'' ? Unescape(ReadString()) : ReadBareKey();
            SkipTrivia();
            if (_p < _s.Length && _s[_p] == ':')
            {
                _p++;
                SkipTrivia();
            }
            else
            {
                HasErrors = true;
            }

            DataShape value;
            if (_p >= _s.Length || _s[_p] is ',' or '}' or ']')
            {
                HasErrors = true;
                value = DataShape.Scalar(ScalarKinds.Null);
            }
            else
            {
                value = ReadValue();
            }

            shape.Object!.Add(key, value);
            SkipTrivia();
            if (_p < _s.Length && _s[_p] is not (',' or '}'))
            {
                // A missing comma.
                HasErrors = true;
            }
        }

        _depth--;
        return shape;
    }

    private DataShape ReadArray()
    {
        _depth++;
        _p++;
        var shape = DataShape.NewArray();
        while (true)
        {
            SkipTrivia();
            if (_p >= _s.Length)
            {
                HasErrors = true;
                break;
            }

            var c = _s[_p];
            if (c == ']')
            {
                _p++;
                break;
            }

            if (c == ',')
            {
                _p++;
                continue;
            }

            if (c is '}' or ':')
            {
                HasErrors = true;
                _p++;
                if (c == '}')
                {
                    break;
                }

                continue;
            }

            shape.AddItem(ReadValue());
            SkipTrivia();
            if (_p < _s.Length && _s[_p] is not (',' or ']'))
            {
                HasErrors = true;
            }
        }

        _depth--;
        return shape;
    }

    /// <summary>A quoted string; its text (escapes kept as written). Unterminated: ends at the end of the line.</summary>
    private string ReadString()
    {
        var quote = _s[_p];
        var start = ++_p;
        while (_p < _s.Length)
        {
            var c = _s[_p];
            if (c == '\\')
            {
                _p += 2;
            }
            else if (c == quote)
            {
                var text = _s[start.._p];
                _p++;
                return text;
            }
            else if (c is '\n' or '\r')
            {
                HasErrors = true;
                return _s[start.._p];
            }
            else
            {
                _p++;
            }
        }

        HasErrors = true;
        _p = _s.Length;
        return _s[start..];
    }

    /// <summary>The value of a string from its text: JSON escapes decoded (a broken escape is kept as written).</summary>
    private static string Unescape(string text)
    {
        if (!text.Contains('\\', StringComparison.Ordinal))
        {
            return text;
        }

        var value = new System.Text.StringBuilder(text.Length);
        for (var index = 0; index < text.Length; index++)
        {
            var c = text[index];
            if (c != '\\' || index + 1 >= text.Length)
            {
                value.Append(c);
                continue;
            }

            var e = text[++index];
            if (e == 'u' && index + 4 < text.Length &&
                int.TryParse(text.AsSpan(index + 1, 4), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var code))
            {
                value.Append((char)code);
                index += 4;
                continue;
            }

            value.Append(e switch
            {
                'b' => '\b',
                'f' => '\f',
                'n' => '\n',
                'r' => '\r',
                't' => '\t',
                _ => e
            });
        }

        return value.ToString();
    }

    /// <summary>An unquoted key (JSON5): up to the colon or the end of the word.</summary>
    private string ReadBareKey()
    {
        var start = _p;
        while (_p < _s.Length && _s[_p] is not (':' or ',' or '}' or ']' or '{' or '[' or '"' or '\'') && !char.IsWhiteSpace(_s[_p]))
        {
            _p++;
        }

        if (_p == start)
        {
            _p++;
            HasErrors = true;
        }

        return _s[start.._p];
    }

    /// <summary>A number, <c>true</c>, <c>false</c>, <c>null</c> (also JSON5 <c>Infinity</c>, <c>NaN</c>); another word is a string with a warning.</summary>
    private DataShape ReadWord()
    {
        var start = _p;
        while (_p < _s.Length && (char.IsAsciiLetterOrDigit(_s[_p]) || _s[_p] is '.' or '+' or '-' or '_' or '$'))
        {
            _p++;
        }

        if (_p == start)
        {
            // A character that starts no value.
            HasErrors = true;
            _p++;
            return DataShape.Scalar(ScalarKinds.Null);
        }

        var word = _s.AsSpan(start, _p - start);
        if (word is "true" or "false")
        {
            return DataShape.Scalar(ScalarKinds.Boolean);
        }

        if (word is "null")
        {
            return DataShape.Scalar(ScalarKinds.Null);
        }

        if (char.IsAsciiDigit(word[0]) || (word.Length > 1 && word[0] is '-' or '+' or '.' && (char.IsAsciiDigit(word[1]) || word[1] is '.' or 'I' or 'N')) ||
            word is "Infinity" or "NaN" or "+Infinity" or "-Infinity")
        {
            return DataShape.Scalar(ScalarKinds.Number);
        }

        HasErrors = true;
        return DataShape.Scalar(ScalarKinds.String);
    }

    /// <summary>Skips a value nested deeper than <see cref="MaxDepth"/> by counting brackets outside strings.</summary>
    private void SkipNested()
    {
        var depth = 0;
        while (_p < _s.Length)
        {
            var c = _s[_p];
            if (c is '"' or '\'')
            {
                ReadString();
                continue;
            }

            _p++;
            if (c is '{' or '[')
            {
                depth++;
            }
            else if (c is '}' or ']' && --depth == 0)
            {
                return;
            }
        }

        HasErrors = true;
    }
}
