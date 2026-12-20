using System.Text;

namespace FilesCollector.Extractors.Structured;

[Flags]
internal enum ScalarKinds
{
    None = 0,
    String = 1,
    Number = 2,
    Boolean = 4,
    Null = 8,

    /// <summary>A YAML alias whose anchor is not known.</summary>
    Alias = 16
}

/// <summary>
/// The shape of a JSON or YAML value without the value: scalar kinds, the keys of objects,
/// the merged shape of array items. Merging the items of an array into one shape keeps the
/// outline small for any number of items (and defeats alias bombs in YAML): an array of a
/// million records has the shape of one record, with keys that some records lack marked
/// optional.
/// </summary>
internal sealed class DataShape
{
    public ScalarKinds Scalars { get; private set; }

    /// <summary>The keys of the objects merged into this shape; null when no object was.</summary>
    public DataObject? Object { get; private set; }

    public bool IsArray { get; private set; }

    /// <summary>The merged shape of the items of the arrays merged into this shape; null when they had none.</summary>
    public DataShape? Item { get; private set; }

    public static DataShape Scalar(ScalarKinds kind)
    {
        return new DataShape { Scalars = kind };
    }

    public static DataShape NewObject()
    {
        return new DataShape { Object = new DataObject() };
    }

    public static DataShape NewArray()
    {
        return new DataShape { IsArray = true };
    }

    /// <summary>Adds an item to this array shape; <paramref name="item"/> is consumed.</summary>
    public void AddItem(DataShape item)
    {
        if (Item is null)
        {
            Item = item;
        }
        else
        {
            Item.Merge(item);
        }
    }

    /// <summary>Merges <paramref name="other"/> into this shape; <paramref name="other"/> is consumed (its parts may be taken over).</summary>
    public void Merge(DataShape other)
    {
        if (ReferenceEquals(this, other))
        {
            return;
        }

        Scalars |= other.Scalars;
        if (other.Object is not null)
        {
            if (Object is null)
            {
                Object = other.Object;
            }
            else
            {
                Object.Merge(other.Object);
            }
        }

        if (other.IsArray)
        {
            IsArray = true;
            if (other.Item is not null)
            {
                AddItem(other.Item);
            }
        }
    }

    public DataShape Clone()
    {
        return new DataShape
        {
            Scalars = Scalars,
            Object = Object?.Clone(),
            IsArray = IsArray,
            Item = Item?.Clone()
        };
    }

    /// <summary>
    /// A copy, or null when it would take more than <paramref name="budget"/> shapes and
    /// keys (each takes one from it): copies of YAML anchors are bounded, so a chain of merge
    /// keys cannot grow the outline beyond any size.
    /// </summary>
    public DataShape? CloneWithin(ref long budget)
    {
        if (--budget < 0)
        {
            return null;
        }

        var copy = new DataShape { Scalars = Scalars, IsArray = IsArray };
        if (Item is not null)
        {
            copy.Item = Item.CloneWithin(ref budget);
            if (copy.Item is null)
            {
                return null;
            }
        }

        if (Object is not null)
        {
            copy.Object = Object.CloneWithin(ref budget);
            if (copy.Object is null)
            {
                return null;
            }
        }

        return copy;
    }
}

/// <summary>The keys of one or more merged objects, in order of first appearance.</summary>
internal sealed class DataObject
{
    private readonly Dictionary<string, Entry> _entries = new(StringComparer.Ordinal);
    private readonly List<string> _keys = [];

    /// <summary>How many objects were merged into this one: a key seen in fewer is optional.</summary>
    public int Count { get; private set; } = 1;

    public IReadOnlyList<string> Keys => _keys;

    public Entry this[string key] => _entries[key];

    public bool Contains(string key)
    {
        return _entries.ContainsKey(key);
    }

    /// <summary>Adds a key of this (single) object; a repeated key merges its shapes. <paramref name="shape"/> is consumed.</summary>
    public void Add(string key, DataShape shape)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            entry.Shape.Merge(shape);
            return;
        }

        _entries[key] = new Entry(shape, Count);
        _keys.Add(key);
    }

    /// <summary>Sets the shape of a key, replacing the one it had (a key of a YAML mapping over one merged in by <c>&lt;&lt;</c>).</summary>
    public void Set(string key, DataShape shape)
    {
        if (_entries.TryGetValue(key, out var entry))
        {
            _entries[key] = new Entry(shape, entry.Count);
            return;
        }

        Add(key, shape);
    }

    /// <summary>Merges another object (another item of the same array); <paramref name="other"/> is consumed.</summary>
    public void Merge(DataObject other)
    {
        Count += other.Count;
        foreach (var key in other._keys)
        {
            var source = other._entries[key];
            if (_entries.TryGetValue(key, out var entry))
            {
                entry.Shape.Merge(source.Shape);
                entry.Count += source.Count;
            }
            else
            {
                _entries[key] = source;
                _keys.Add(key);
            }
        }
    }

    public DataObject? CloneWithin(ref long budget)
    {
        var copy = new DataObject { Count = Count };
        foreach (var key in _keys)
        {
            var entry = _entries[key];
            var shape = entry.Shape.CloneWithin(ref budget);
            if (shape is null || --budget < 0)
            {
                return null;
            }

            copy._entries[key] = new Entry(shape, entry.Count);
            copy._keys.Add(key);
        }

        return copy;
    }

    public DataObject Clone()
    {
        var copy = new DataObject { Count = Count };
        foreach (var key in _keys)
        {
            var entry = _entries[key];
            copy._entries[key] = new Entry(entry.Shape.Clone(), entry.Count);
            copy._keys.Add(key);
        }

        return copy;
    }

    internal sealed class Entry(DataShape shape, int count)
    {
        public DataShape Shape { get; } = shape;

        /// <summary>In how many of the merged objects the key is present.</summary>
        public int Count { get; set; } = count;
    }
}

/// <summary>
/// The outline of shapes: one line per key, children indented by two spaces.
/// <c>name : string</c>, <c>port : number | null</c>, <c>options {}</c>, <c>ports []</c> with
/// <c>[item] : number</c> under it; <c>?</c> after a key missing from some items of an
/// array. An object with more than <see cref="MaxKeys"/> keys shows the first ones and the
/// merged shape of the rest as <c>[N more keys]</c>.
/// </summary>
internal static class DataShapeWriter
{
    public const int MaxKeys = 100;

    private static readonly JsonSerializerOptions KeyOptions = new() { Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static void Write(DataShape shape, StringBuilder output)
    {
        if (shape.Scalars == ScalarKinds.None && shape.Object is not null && !shape.IsArray)
        {
            if (shape.Object.Keys.Count == 0)
            {
                output.Append("{}\n");
                return;
            }

            WriteKeys(shape.Object, 0, output);
            return;
        }

        if (shape.Scalars == ScalarKinds.None && shape.Object is null && shape.IsArray)
        {
            if (shape.Item is null)
            {
                output.Append("[]\n");
                return;
            }

            WriteEntry("[item]", false, shape.Item, 0, output);
            return;
        }

        WriteEntry("(root)", false, shape, 0, output);
    }

    private static void WriteKeys(DataObject value, int depth, StringBuilder output)
    {
        var shown = Math.Min(value.Keys.Count, MaxKeys);
        for (var index = 0; index < shown; index++)
        {
            var key = value.Keys[index];
            var entry = value[key];
            WriteEntry(FormatKey(key), entry.Count < value.Count, entry.Shape, depth, output);
        }

        if (value.Keys.Count > shown)
        {
            var rest = value[value.Keys[shown]].Shape.Clone();
            for (var index = shown + 1; index < value.Keys.Count; index++)
            {
                rest.Merge(value[value.Keys[index]].Shape.Clone());
            }

            WriteEntry($"[{value.Keys.Count - shown} more keys]", false, rest, depth, output);
        }
    }

    private static void WriteEntry(string name, bool optional, DataShape shape, int depth, StringBuilder output)
    {
        output.Append(' ', depth * 2).Append(name);
        if (optional)
        {
            output.Append('?');
        }

        output.Append(Suffix(shape)).Append('\n');
        if (shape.Object is not null)
        {
            WriteKeys(shape.Object, depth + 1, output);
        }

        if (shape.IsArray && shape.Item is not null)
        {
            WriteEntry("[item]", false, shape.Item, depth + 1, output);
        }
    }

    /// <summary><c> : string | null</c> for scalars only; <c> {}</c>, <c> []</c>, <c> {} | null</c> otherwise.</summary>
    private static string Suffix(DataShape shape)
    {
        var parts = new List<string>();
        if (shape.Object is not null)
        {
            parts.Add("{}");
        }

        if (shape.IsArray)
        {
            parts.Add("[]");
        }

        var structural = parts.Count > 0;
        if (shape.Scalars.HasFlag(ScalarKinds.String))
        {
            parts.Add("string");
        }

        if (shape.Scalars.HasFlag(ScalarKinds.Number))
        {
            parts.Add("number");
        }

        if (shape.Scalars.HasFlag(ScalarKinds.Boolean))
        {
            parts.Add("boolean");
        }

        if (shape.Scalars.HasFlag(ScalarKinds.Null))
        {
            parts.Add("null");
        }

        if (shape.Scalars.HasFlag(ScalarKinds.Alias))
        {
            parts.Add("alias");
        }

        if (parts.Count == 0)
        {
            parts.Add("null");
        }

        return (structural ? " " : " : ") + string.Join(" | ", parts);
    }

    /// <summary>A key as written; quoted (JSON escapes) when it would be ambiguous or break the line.</summary>
    private static string FormatKey(string key)
    {
        var needsQuotes = key.Length == 0 || char.IsWhiteSpace(key[0]) || char.IsWhiteSpace(key[^1]) || key[0] is '[' or '"' or '(' ||
            key.EndsWith('?') || key.Contains(" : ", StringComparison.Ordinal) || key.Any(char.IsControl);
        return needsQuotes ? JsonSerializer.Serialize(key, KeyOptions) : key;
    }
}
