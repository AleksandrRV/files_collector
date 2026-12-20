namespace FilesCollector.Extractors.Structured;

/// <summary>
/// The shapes of the documents of a YAML file, read structurally without a YAML library:
/// block mappings and sequences by indentation (a sequence may stand at the indentation of
/// its key, as in Kubernetes files), several documents (<c>---</c>, <c>...</c>), flow
/// collections (<c>[a, b]</c>, <c>{a: 1}</c>, also across lines), single- and double-quoted
/// scalars (also across lines), multi-line plain scalars, block scalars (<c>|</c>, <c>&gt;</c>,
/// skipped), comments, tags (<c>!Ref</c>, ignored), anchors and aliases (<c>&amp;a</c>,
/// <c>*a</c>) with merge keys (<c>&lt;&lt;: *a</c>). Plain scalars get the YAML 1.2 core types.
/// </summary>
/// <remarks>
/// Never fails: a line that fits no structure (indented deeper than anything expects, a bare
/// scalar among keys), an unterminated quote or flow collection, a tab in indentation set
/// <see cref="HasErrors"/>, and the rest is still read.
/// </remarks>
internal sealed partial class YamlShapeReader
{
    // Nodes are read recursively; deeper than this (never in real files) a node is skipped.
    private const int MaxDepth = 200;

    // Shapes and keys that copies of anchors may take in one file: past it, aliases are not
    // resolved (a chain of merge keys grows quadratically).
    private const long AnchorBudget = 1_000_000;

    private readonly string _s;
    private readonly List<int> _lineStart = [];
    private readonly List<int> _lineEnd = [];
    private readonly Dictionary<string, DataShape> _anchors = new(StringComparer.Ordinal);
    private int _line;

    // A node that starts inside a line (after "- " or properties): the line counts as
    // indented to that column while it is read.
    private int _overrideLine = -1;
    private int _overrideColumn;
    private int _depth;
    private long _anchorBudget = AnchorBudget;

    private YamlShapeReader(string source)
    {
        _s = source;
        var start = source.Length > 0 && source[0] == '\uFEFF' ? 1 : 0;
        for (var index = start; index <= source.Length; index++)
        {
            if (index == source.Length || source[index] is '\n' or '\r')
            {
                _lineStart.Add(start);
                _lineEnd.Add(index);
                if (index < source.Length && source[index] == '\r' && index + 1 < source.Length && source[index + 1] == '\n')
                {
                    index++;
                }

                start = index + 1;
            }
        }
    }

    public bool HasErrors { get; private set; }

    private int LineCount => _lineStart.Count;

    /// <summary>The shapes of the non-empty documents, in order.</summary>
    public static (IReadOnlyList<DataShape> Documents, bool HasErrors) Read(string source)
    {
        var reader = new YamlShapeReader(source);
        var documents = reader.ReadDocuments();
        return (documents, reader.HasErrors);
    }

    // ---------------------------------------------------------------- lines

    private char At(int position)
    {
        return position >= 0 && position < _s.Length ? _s[position] : '\0';
    }

    private int Indent(int line)
    {
        if (line == _overrideLine)
        {
            return _overrideColumn;
        }

        var start = _lineStart[line];
        var position = start;
        var tab = false;
        while (position < _lineEnd[line] && _s[position] is ' ' or '\t')
        {
            tab |= _s[position] == '\t';
            position++;
        }

        if (tab && position < _lineEnd[line] && _s[position] != '#')
        {
            // Tabs are not allowed in indentation.
            HasErrors = true;
        }

        return position - start;
    }

    private int Position(int line)
    {
        return _lineStart[line] + Indent(line);
    }

    /// <summary>Whitespace only, or a comment.</summary>
    private bool IsBlank(int line)
    {
        var position = Position(line);
        while (position < _lineEnd[line] && _s[position] is ' ' or '\t')
        {
            position++;
        }

        return position >= _lineEnd[line] || _s[position] == '#';
    }

    private bool IsDocumentMarker(int line)
    {
        if (line == _overrideLine)
        {
            return false;
        }

        var start = _lineStart[line];
        var length = _lineEnd[line] - start;
        if (length < 3 || !(_s.AsSpan(start, 3) is "---" or "..."))
        {
            return false;
        }

        return length == 3 || _s[start + 3] is ' ' or '\t';
    }

    private bool AtEnd => _line >= LineCount || IsDocumentMarker(_line);

    private void SkipBlank()
    {
        while (_line < LineCount && !IsDocumentMarker(_line) && IsBlank(_line))
        {
            _line++;
        }
    }

    private int SkipSpaces(int position, int line)
    {
        while (position < _lineEnd[line] && _s[position] is ' ' or '\t')
        {
            position++;
        }

        return position;
    }

    private bool IsRestBlank(int position, int line)
    {
        position = SkipSpaces(position, line);
        return position >= _lineEnd[line] || _s[position] == '#';
    }

    private int LineOf(int position)
    {
        var index = _lineStart.BinarySearch(position);
        return index >= 0 ? index : Math.Max(0, ~index - 1);
    }

    private void StartInside(int line, int position)
    {
        _overrideLine = line;
        _overrideColumn = position - _lineStart[line];
    }

    // ---------------------------------------------------------------- documents

    private List<DataShape> ReadDocuments()
    {
        var documents = new List<DataShape>();
        while (_line < LineCount)
        {
            var start = _lineStart[_line];
            if (_line != _overrideLine && At(start) == '%')
            {
                // A directive.
                _line++;
                continue;
            }

            if (IsDocumentMarker(_line))
            {
                var isStart = _s[start] == '-';
                var content = SkipSpaces(start + 3, _line);
                if (isStart && !IsRestBlank(content, _line))
                {
                    // "--- value" or "--- !tag": the document starts on the marker line.
                    StartInside(_line, content);
                }
                else
                {
                    _line++;
                    continue;
                }
            }

            _anchors.Clear();
            var shape = ReadDocument();
            if (shape is not null)
            {
                documents.Add(shape);
            }
        }

        return documents;
    }

    /// <summary>The nodes up to the next document marker; more than one top-level node is an error, merged.</summary>
    private DataShape? ReadDocument()
    {
        DataShape? shape = null;
        while (true)
        {
            SkipBlank();
            if (AtEnd)
            {
                return shape;
            }

            var line = _line;
            var node = ParseNode(Indent(_line), -1);
            if (shape is null)
            {
                shape = node;
            }
            else
            {
                HasErrors = true;
                shape.Merge(node);
            }

            if (_line == line)
            {
                // Never stay on a line.
                HasErrors = true;
                _line++;
            }
        }
    }

    // ---------------------------------------------------------------- block nodes

    /// <summary>The node on the following lines indented deeper than <paramref name="parent"/>; null when there is none.</summary>
    private DataShape? ParseBlock(int parent)
    {
        SkipBlank();
        if (AtEnd)
        {
            return null;
        }

        var indent = Indent(_line);
        return indent > parent ? ParseNode(indent, parent) : null;
    }

    /// <summary>The node starting at the current line, whose content starts at column <paramref name="column"/>.</summary>
    private DataShape ParseNode(int column, int parent)
    {
        if (_depth >= MaxDepth)
        {
            SkipDeeper(parent);
            return DataShape.NewObject();
        }

        _depth++;
        try
        {
            var line = _line;
            var position = _lineStart[line] + column;
            var anchor = ReadProperties(ref position, line, out var tag);
            DataShape shape;
            if (IsRestBlank(position, line))
            {
                // Properties alone on their line: the node follows.
                _line++;
                shape = ParseBlock(parent) ?? DataShape.Scalar(ScalarKinds.Null);
            }
            else if (IsSequenceIndicator(position, line))
            {
                StartInside(line, position);
                shape = ParseSequence(_overrideColumn);
            }
            else if (TryReadKey(position, line, out _, out _) || IsComplexKeyIndicator(position, line))
            {
                StartInside(line, position);
                shape = ParseMapping(_overrideColumn);
            }
            else
            {
                shape = ParseInline(position, parent, tag);
            }

            Register(anchor, shape);
            return shape;
        }
        finally
        {
            _depth--;
        }
    }

    private void SkipDeeper(int parent)
    {
        _line++;
        while (_line < LineCount && !IsDocumentMarker(_line) && (IsBlank(_line) || Indent(_line) > parent))
        {
            _line++;
        }
    }

    private bool IsComplexKeyIndicator(int position, int line)
    {
        return At(position) == '?' && (position + 1 >= _lineEnd[line] || _s[position + 1] is ' ' or '\t');
    }

    private bool IsSequenceIndicator(int position, int line)
    {
        return At(position) == '-' && (position + 1 >= _lineEnd[line] || _s[position + 1] is ' ' or '\t');
    }

    private DataShape ParseSequence(int column)
    {
        var shape = DataShape.NewArray();
        while (true)
        {
            SkipBlank();
            if (AtEnd)
            {
                break;
            }

            var indent = Indent(_line);
            if (indent < column)
            {
                break;
            }

            var line = _line;
            var position = Position(line);
            if (indent > column)
            {
                HasErrors = true;
                _line++;
                continue;
            }

            if (!IsSequenceIndicator(position, line))
            {
                break;
            }

            var content = SkipSpaces(position + 1, line);
            DataShape item;
            if (IsRestBlank(content, line))
            {
                _line++;
                item = ParseBlock(column) ?? DataShape.Scalar(ScalarKinds.Null);
            }
            else
            {
                StartInside(line, content);
                item = ParseNode(_overrideColumn, column);
            }

            shape.AddItem(item);
        }

        return shape;
    }

    private DataShape ParseMapping(int column)
    {
        var shape = DataShape.NewObject();

        // Keys merged in by "<<": a key of the mapping itself replaces them, wherever it stands.
        var merged = new HashSet<string>(StringComparer.Ordinal);

        // "? key" (a complex key): its value is on a following ": value" line, if any.
        string? complexKey = null;
        while (true)
        {
            SkipBlank();
            if (AtEnd)
            {
                break;
            }

            var indent = Indent(_line);
            if (indent < column)
            {
                break;
            }

            var line = _line;
            var position = Position(line);
            if (indent > column)
            {
                HasErrors = true;
                _line++;
                continue;
            }

            if (complexKey is not null && At(position) == ':' && (position + 1 >= _lineEnd[line] || _s[position + 1] is ' ' or '\t'))
            {
                // ": value" may hold a block collection on its line, as "- " does.
                var content = SkipSpaces(position + 1, line);
                DataShape complexValue;
                if (IsRestBlank(content, line))
                {
                    _line++;
                    complexValue = ParseValueBelow(column) ?? DataShape.Scalar(ScalarKinds.Null);
                }
                else
                {
                    StartInside(line, content);
                    complexValue = ParseNode(_overrideColumn, column);
                }

                shape.Object!.Add(complexKey, complexValue);
                complexKey = null;
                continue;
            }

            if (complexKey is not null)
            {
                shape.Object!.Add(complexKey, DataShape.Scalar(ScalarKinds.Null));
                complexKey = null;
            }

            if (IsComplexKeyIndicator(position, line))
            {
                // The key as written on its line; lines indented deeper belong to it.
                complexKey = _s[SkipSpaces(position + 1, line).._lineEnd[line]].Trim();
                _line++;
                while (_line < LineCount && !IsDocumentMarker(_line) && (IsBlank(_line) || Indent(_line) > column))
                {
                    _line++;
                }

                continue;
            }

            if (!TryReadKey(position, line, out var key, out var afterColon))
            {
                HasErrors = true;
                _line++;
                continue;
            }

            var value = ParseEntryValue(afterColon, line, column);
            if (key == "<<")
            {
                MergeKeys(shape, value, merged);
            }
            else if (merged.Remove(key))
            {
                shape.Object!.Set(key, value);
            }
            else
            {
                shape.Object!.Add(key, value);
            }
        }

        if (complexKey is not null)
        {
            shape.Object!.Add(complexKey, DataShape.Scalar(ScalarKinds.Null));
        }

        return shape;
    }

    /// <summary>The value after "key:": on the same line, or the block below (a sequence may stand at the key's indentation).</summary>
    private DataShape ParseEntryValue(int afterColon, int line, int column)
    {
        var position = SkipSpaces(afterColon, line);
        var anchor = ReadProperties(ref position, line, out var tag);
        DataShape value;
        if (IsRestBlank(position, line))
        {
            _line = line + 1;
            value = ParseValueBelow(column) ?? DataShape.Scalar(ScalarKinds.Null);
        }
        else
        {
            value = ParseInline(position, column, tag);
        }

        Register(anchor, value);
        return value;
    }

    private DataShape? ParseValueBelow(int column)
    {
        SkipBlank();
        if (AtEnd)
        {
            return null;
        }

        var indent = Indent(_line);
        if (indent > column)
        {
            return ParseNode(indent, column);
        }

        return indent == column && IsSequenceIndicator(Position(_line), _line) ? ParseSequence(column) : null;
    }

    /// <summary><c>&lt;&lt;: *defaults</c> or <c>&lt;&lt;: [*a, *b]</c>: the keys of the mappings, unless the mapping has them.</summary>
    /// <param name="merged">Receives the keys merged in, so that a key of the mapping written later replaces them.</param>
    private static void MergeKeys(DataShape shape, DataShape value, HashSet<string>? merged = null)
    {
        var sources = value.Object is not null ? [value] : value.Item is { Object: not null } item ? new List<DataShape> { item } : [];
        if (sources.Count == 0)
        {
            shape.Object!.Add("<<", value);
            return;
        }

        foreach (var source in sources)
        {
            foreach (var key in source.Object!.Keys)
            {
                if (!shape.Object!.Contains(key))
                {
                    shape.Object.Add(key, source.Object[key].Shape);
                    merged?.Add(key);
                }
            }
        }
    }

    /// <summary>
    /// A key at <paramref name="position"/>: plain (up to ": "), quoted, or a flow collection,
    /// followed by a colon and a space or the end of the line.
    /// </summary>
    private bool TryReadKey(int position, int line, out string key, out int afterColon)
    {
        key = string.Empty;
        afterColon = -1;
        var end = _lineEnd[line];
        var c = At(position);
        int keyEnd;
        if (c is '"' or '\'')
        {
            var close = ScanQuotedOnLine(position, end);
            if (close < 0)
            {
                return false;
            }

            key = Unquote(_s.AsSpan(position, close + 1 - position));
            keyEnd = SkipSpaces(close + 1, line);
        }
        else if (c is '[' or '{')
        {
            var close = ScanFlowOnLine(position, end);
            if (close < 0)
            {
                return false;
            }

            key = _s[position..(close + 1)];
            keyEnd = SkipSpaces(close + 1, line);
        }
        else
        {
            if (IsSequenceIndicator(position, line))
            {
                return false;
            }

            for (var index = position; index < end; index++)
            {
                var ch = _s[index];
                if (ch == ':' && (index + 1 >= end || _s[index + 1] is ' ' or '\t'))
                {
                    key = _s[position..index].TrimEnd();
                    afterColon = index + 1;
                    return key.Length > 0;
                }

                if (ch == '#' && index > position && _s[index - 1] is ' ' or '\t')
                {
                    return false;
                }
            }

            return false;
        }

        if (At(keyEnd) == ':' && (keyEnd + 1 >= end || _s[keyEnd + 1] is ' ' or '\t'))
        {
            afterColon = keyEnd + 1;
            return true;
        }

        return false;
    }

    private int ScanQuotedOnLine(int position, int end)
    {
        var quote = _s[position];
        for (var index = position + 1; index < end; index++)
        {
            if (quote == '"' && _s[index] == '\\')
            {
                index++;
            }
            else if (_s[index] == quote)
            {
                if (quote == '\'' && index + 1 < end && _s[index + 1] == '\'')
                {
                    index++;
                    continue;
                }

                return index;
            }
        }

        return -1;
    }

    private int ScanFlowOnLine(int position, int end)
    {
        var depth = 0;
        for (var index = position; index < end; index++)
        {
            var ch = _s[index];
            if (ch is '"' or '\'')
            {
                var close = ScanQuotedOnLine(index, end);
                if (close < 0)
                {
                    return -1;
                }

                index = close;
            }
            else if (ch is '[' or '{')
            {
                depth++;
            }
            else if (ch is ']' or '}' && --depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    /// <summary>Anchors (<c>&amp;name</c>) and tags (<c>!tag</c>) before a node; returns the anchor.</summary>
    private string? ReadProperties(ref int position, int line, out string? tag)
    {
        string? anchor = null;
        tag = null;
        while (true)
        {
            position = SkipSpaces(position, line);
            var c = At(position);
            if (position >= _lineEnd[line] || c is not ('&' or '!'))
            {
                return anchor;
            }

            var start = position + 1;
            position = start;
            while (position < _lineEnd[line] && !char.IsWhiteSpace(_s[position]) && (c == '!' || _s[position] is not (',' or '[' or ']' or '{' or '}')))
            {
                position++;
            }

            if (c == '&')
            {
                anchor = _s[start..position];
            }
            else
            {
                tag = _s[(start - 1)..position];
            }
        }
    }

    /// <summary>
    /// The kind of a tagged scalar: the standard tags say it (<c>!!str 123</c> is a string,
    /// <c>!!int "3"</c> a number); any other tag constructs the value from its text, a string.
    /// </summary>
    private static ScalarKinds TaggedKind(string tag, ScalarKinds resolved)
    {
        return tag switch
        {
            "!" or "!!str" or "!!binary" or "!!timestamp" or "tag:yaml.org,2002:str" => ScalarKinds.String,
            "!!int" or "!!float" or "tag:yaml.org,2002:int" or "tag:yaml.org,2002:float" => ScalarKinds.Number,
            "!!bool" or "tag:yaml.org,2002:bool" => ScalarKinds.Boolean,
            "!!null" or "tag:yaml.org,2002:null" => ScalarKinds.Null,
            _ when tag.StartsWith("!!", StringComparison.Ordinal) => resolved,
            _ => ScalarKinds.String
        };
    }

    private void Register(string? anchor, DataShape shape)
    {
        if (!string.IsNullOrEmpty(anchor))
        {
            // A copy: the shape itself is merged into its parent later.
            var copy = shape.CloneWithin(ref _anchorBudget);
            if (copy is null)
            {
                HasErrors = true;
                _anchors.Remove(anchor);
            }
            else
            {
                _anchors[anchor] = copy;
            }
        }
    }

    private DataShape Alias(string name)
    {
        if (_anchors.TryGetValue(name, out var shape))
        {
            if (shape.CloneWithin(ref _anchorBudget) is { } copy)
            {
                return copy;
            }

            // Too many copies of anchors: the outline stays bounded, and incomplete.
            HasErrors = true;
            return DataShape.Scalar(ScalarKinds.Alias);
        }

        // An alias without its anchor (in this document).
        HasErrors = true;
        return DataShape.Scalar(ScalarKinds.Alias);
    }

    // ---------------------------------------------------------------- scalars

    /// <summary>
    /// A node that starts inside a line and is no block collection: an alias, a flow
    /// collection, a quoted, block or plain scalar. Reads to its end; the current line is then
    /// the one after it.
    /// </summary>
    private DataShape ParseInline(int position, int parent, string? tag = null)
    {
        var shape = ParseUntagged(position, parent);
        if (tag is not null && shape.Object is null && !shape.IsArray)
        {
            return DataShape.Scalar(TaggedKind(tag, shape.Scalars));
        }

        return shape;
    }

    private DataShape ParseUntagged(int position, int parent)
    {
        var line = _line;
        var c = At(position);
        switch (c)
        {
            case '*':
                var start = position + 1;
                var end = start;
                while (end < _lineEnd[line] && !char.IsWhiteSpace(_s[end]) && _s[end] is not (',' or ']' or '}'))
                {
                    end++;
                }

                _line = line + 1;
                return Alias(_s[start..end]);
            case '[' or '{':
                var flowEnd = position;
                var flow = ParseFlow(ref flowEnd);
                var last = LineOf(Math.Max(position, flowEnd - 1));
                if (flowEnd <= _lineEnd[last] && !IsRestBlank(flowEnd, last))
                {
                    HasErrors = true;
                }

                _line = last + 1;
                return flow;
            case '"' or '\'':
                var quoteEnd = ScanQuoted(position);
                _line = LineOf(Math.Max(position, quoteEnd - 1)) + 1;
                return DataShape.Scalar(ScalarKinds.String);
            case '|' or '>':
                _line = line + 1;
                while (_line < LineCount && !IsDocumentMarker(_line) && (IsWhitespaceOnly(_line) || Indent(_line) > parent))
                {
                    _line++;
                }

                return DataShape.Scalar(ScalarKinds.String);
            default:
                return ParsePlain(position, parent);
        }
    }

    private bool IsWhitespaceOnly(int line)
    {
        for (var position = _lineStart[line]; position < _lineEnd[line]; position++)
        {
            if (_s[position] is not (' ' or '\t'))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>A plain scalar, with its continuation lines (indented deeper than the parent).</summary>
    private DataShape ParsePlain(int position, int parent)
    {
        var line = _line;
        var end = position;
        while (end < _lineEnd[line] && !(_s[end] == '#' && end > position && _s[end - 1] is ' ' or '\t'))
        {
            end++;
        }

        var kind = Resolve(_s.AsSpan(position, end - position).Trim());
        if (TryReadKey(position, line, out _, out _))
        {
            // "key: value: more": a mapping cannot start inside a value.
            HasErrors = true;
        }

        _line = line + 1;
        while (true)
        {
            var next = _line;
            while (next < LineCount && IsWhitespaceOnly(next))
            {
                next++;
            }

            if (next >= LineCount || IsDocumentMarker(next) || IsBlank(next) || Indent(next) <= parent)
            {
                return DataShape.Scalar(kind);
            }

            // A continuation line: the scalar spans lines, so it is a string. ": " cannot stand
            // in a plain scalar: a key there is misplaced.
            if (TryReadKey(Position(next), next, out _, out _))
            {
                HasErrors = true;
            }

            kind = ScalarKinds.String;
            _line = next + 1;
        }
    }

    /// <summary>
    /// A quoted scalar from its opening quote, across lines; the position after the closing
    /// quote. Never closed: it ends at the end of its first line, so the rest is still read.
    /// </summary>
    private int ScanQuoted(int position)
    {
        var quote = _s[position];
        for (var index = position + 1; index < _s.Length; index++)
        {
            if (quote == '"' && _s[index] == '\\')
            {
                index++;
            }
            else if (_s[index] == quote)
            {
                if (quote == '\'' && index + 1 < _s.Length && _s[index + 1] == '\'')
                {
                    index++;
                    continue;
                }

                return index + 1;
            }
        }

        HasErrors = true;
        return _lineEnd[LineOf(position)];
    }

    /// <summary>The YAML 1.2 core type of a plain scalar.</summary>
    private static ScalarKinds Resolve(ReadOnlySpan<char> text)
    {
        if (text.Length == 0 || text is "~" or "null" or "Null" or "NULL")
        {
            return ScalarKinds.Null;
        }

        if (text is "true" or "True" or "TRUE" or "false" or "False" or "FALSE")
        {
            return ScalarKinds.Boolean;
        }

        return NumberPattern().IsMatch(text) ? ScalarKinds.Number : ScalarKinds.String;
    }

    [GeneratedRegex(@"^(?:[-+]?[0-9]+|0o[0-7]+|0x[0-9a-fA-F]+|[-+]?(?:\.[0-9]+|[0-9]+(?:\.[0-9]*)?)(?:[eE][-+]?[0-9]+)?|[-+]?\.(?:inf|Inf|INF)|\.(?:nan|NaN|NAN))$", RegexOptions.CultureInvariant)]
    private static partial Regex NumberPattern();

    // ---------------------------------------------------------------- flow collections

    /// <summary>A flow collection from its bracket at <paramref name="position"/>, across lines; <paramref name="position"/> ends after it.</summary>
    private DataShape ParseFlow(ref int position)
    {
        var open = _s[position];
        if (_depth >= MaxDepth)
        {
            SkipFlow(ref position);
            return open == '{' ? DataShape.NewObject() : DataShape.NewArray();
        }

        _depth++;
        try
        {
            position++;
            var close = open == '[' ? ']' : '}';
            var shape = open == '[' ? DataShape.NewArray() : DataShape.NewObject();
            while (true)
            {
                SkipFlowTrivia(ref position);
                if (position >= _s.Length)
                {
                    HasErrors = true;
                    return shape;
                }

                var c = _s[position];
                if (c == close)
                {
                    position++;
                    return shape;
                }

                if (c == ',')
                {
                    position++;
                    continue;
                }

                if (c is ']' or '}')
                {
                    HasErrors = true;
                    position++;
                    return shape;
                }

                var keyStart = position;
                var value = ParseFlowValue(ref position);
                var keyText = FlowKeyText(keyStart, position);
                SkipFlowTrivia(ref position);
                var isPair = At(position) == ':';
                if (isPair)
                {
                    position++;
                    SkipFlowTrivia(ref position);
                }

                if (open == '{')
                {
                    var entry = isPair && At(position) is not (',' or '}' or '\0') ? ParseFlowValue(ref position) : DataShape.Scalar(ScalarKinds.Null);
                    if (keyText == "<<")
                    {
                        MergeKeys(shape, entry);
                    }
                    else
                    {
                        shape.Object!.Add(keyText, entry);
                    }
                }
                else if (isPair)
                {
                    // [a: 1]: a single-pair mapping.
                    var pair = DataShape.NewObject();
                    pair.Object!.Add(keyText, At(position) is not (',' or ']' or '\0') ? ParseFlowValue(ref position) : DataShape.Scalar(ScalarKinds.Null));
                    shape.AddItem(pair);
                }
                else
                {
                    shape.AddItem(value);
                }
            }
        }
        finally
        {
            _depth--;
        }
    }

    private string FlowKeyText(int start, int end)
    {
        var text = _s[start..Math.Min(end, _s.Length)].Trim();
        return text.Length >= 2 && text[0] is '"' or '\'' && text[^1] == text[0] ? Unquote(text) : text;
    }

    /// <summary>The value of a quoted scalar: <c>''</c> in single quotes, escapes in double quotes.</summary>
    private static string Unquote(ReadOnlySpan<char> quoted)
    {
        var inner = quoted[1..^1];
        if (quoted[0] == '\'')
        {
            return inner.ToString().Replace("''", "'", StringComparison.Ordinal);
        }

        var text = new System.Text.StringBuilder(inner.Length);
        for (var index = 0; index < inner.Length; index++)
        {
            var c = inner[index];
            if (c != '\\' || index + 1 >= inner.Length)
            {
                text.Append(c);
                continue;
            }

            var e = inner[++index];
            var hexLength = e switch { 'x' => 2, 'u' => 4, 'U' => 8, _ => 0 };
            if (hexLength > 0 && index + hexLength < inner.Length &&
                int.TryParse(inner.Slice(index + 1, hexLength), System.Globalization.NumberStyles.HexNumber, System.Globalization.CultureInfo.InvariantCulture, out var code) &&
                code is >= 0 and <= 0x10FFFF && code is < 0xD800 or > 0xDFFF)
            {
                text.Append(char.ConvertFromUtf32(code));
                index += hexLength;
                continue;
            }

            text.Append(e switch
            {
                '0' => "\0",
                'a' => "\a",
                'b' => "\b",
                't' or '\t' => "\t",
                'n' => "\n",
                'v' => "\v",
                'f' => "\f",
                'r' => "\r",
                'e' => "\u001B",
                ' ' => " ",
                'N' => "\u0085",
                '_' => "\u00A0",
                'L' => "\u2028",
                'P' => "\u2029",
                _ => e.ToString()
            });
        }

        return text.ToString();
    }

    private DataShape ParseFlowValue(ref int position)
    {
        SkipFlowTrivia(ref position);
        string? anchor = null;
        string? tag = null;
        while (At(position) is '&' or '!')
        {
            var kind = _s[position];
            var start = ++position;
            while (position < _s.Length && !char.IsWhiteSpace(_s[position]) && _s[position] is not (',' or '[' or ']' or '{' or '}'))
            {
                position++;
            }

            if (kind == '&')
            {
                anchor = _s[start..position];
            }
            else
            {
                tag = _s[(start - 1)..position];
            }

            SkipFlowTrivia(ref position);
        }

        DataShape value;
        var c = At(position);
        if (c is '[' or '{')
        {
            value = ParseFlow(ref position);
        }
        else if (c is '"' or '\'')
        {
            position = ScanQuoted(position);
            value = DataShape.Scalar(ScalarKinds.String);
        }
        else if (c == '*')
        {
            var start = ++position;
            while (position < _s.Length && !char.IsWhiteSpace(_s[position]) && _s[position] is not (',' or ']' or '}'))
            {
                position++;
            }

            value = Alias(_s[start..position]);
        }
        else
        {
            var start = position;
            while (position < _s.Length)
            {
                var ch = _s[position];
                if (ch is ',' or '[' or ']' or '{' or '}' || (ch == ':' && (position + 1 >= _s.Length || char.IsWhiteSpace(_s[position + 1]) || _s[position + 1] is ',' or ']' or '}')) ||
                    (ch == '#' && position > start && char.IsWhiteSpace(_s[position - 1])))
                {
                    break;
                }

                position++;
            }

            var text = _s.AsSpan(start, position - start).Trim();
            value = DataShape.Scalar(text.IndexOfAny('\n', '\r') >= 0 ? ScalarKinds.String : Resolve(text));
        }

        if (tag is not null && value.Object is null && !value.IsArray)
        {
            value = DataShape.Scalar(TaggedKind(tag, value.Scalars));
        }

        Register(anchor, value);
        return value;
    }

    private void SkipFlowTrivia(ref int position)
    {
        while (position < _s.Length)
        {
            var c = _s[position];
            if (char.IsWhiteSpace(c))
            {
                position++;
            }
            else if (c == '#' && (position == 0 || char.IsWhiteSpace(_s[position - 1])))
            {
                while (position < _s.Length && _s[position] is not ('\n' or '\r'))
                {
                    position++;
                }
            }
            else
            {
                return;
            }
        }
    }

    /// <summary>Skips a flow collection nested deeper than <see cref="MaxDepth"/> by counting brackets outside quotes.</summary>
    private void SkipFlow(ref int position)
    {
        var depth = 0;
        while (position < _s.Length)
        {
            var c = _s[position];
            if (c is '"' or '\'')
            {
                position = ScanQuoted(position);
                continue;
            }

            position++;
            if (c is '[' or '{')
            {
                depth++;
            }
            else if (c is ']' or '}' && --depth == 0)
            {
                return;
            }
        }

        HasErrors = true;
    }
}
