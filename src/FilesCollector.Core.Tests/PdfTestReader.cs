using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;

namespace FilesCollector.Core.Tests;

/// <summary>
/// Reads back what a PDF of <see cref="Infrastructure.Pdf.PdfTextDocumentWriter"/> says, the
/// way a viewer copies it: the content streams in page order, each shown string mapped to
/// Unicode through the font's ToUnicode map. Also checks the cross-reference table.
/// </summary>
internal sealed partial class PdfTestReader
{
    private readonly byte[] _pdf;
    private readonly Dictionary<int, (int Start, int End)> _objects = [];

    public PdfTestReader(byte[] pdf)
    {
        _pdf = pdf;
        var text = Encoding.Latin1.GetString(pdf);
        foreach (Match match in ObjectPattern().Matches(text))
        {
            _objects[int.Parse(match.Groups[1].Value, CultureInfo.InvariantCulture)] = (match.Index, text.IndexOf("endobj", match.Index, StringComparison.Ordinal));
        }

        Text = text;
    }

    public string Text { get; }

    /// <summary>The objects whose offsets the cross-reference table gives must start there.</summary>
    public IEnumerable<string> CheckCrossReferences()
    {
        var startXref = int.Parse(StartXrefPattern().Match(Text).Groups[1].Value, CultureInfo.InvariantCulture);
        var xref = Text[startXref..];
        if (!xref.StartsWith("xref\n", StringComparison.Ordinal))
        {
            yield return "startxref does not point to the xref table";
            yield break;
        }

        var lines = xref.Split('\n');
        var count = int.Parse(lines[1].Split(' ')[1], CultureInfo.InvariantCulture);
        for (var number = 1; number < count; number++)
        {
            var entry = lines[2 + number];
            if (!entry.EndsWith(" n ", StringComparison.Ordinal))
            {
                continue;
            }

            var offset = int.Parse(entry[..10], CultureInfo.InvariantCulture);
            if (!Text.AsSpan(offset).StartsWith($"{number} 0 obj"))
            {
                yield return $"object {number} is not at offset {offset}";
            }
        }
    }

    public int PageCount => int.Parse(PageCountPattern().Match(Text).Groups[1].Value, CultureInfo.InvariantCulture);

    /// <summary>The text lines as shown, page by page and column by column; a page break or column break is not marked.</summary>
    public List<string> ReadLines()
    {
        var toUnicode = ReadToUnicode();
        var lines = new List<string>();
        foreach (var content in Streams().Where(stream => stream.StartsWith("BT\n", StringComparison.Ordinal)))
        {
            var current = new StringBuilder();
            var hasLine = false;
            foreach (var line in content.Split('\n'))
            {
                if (line == "BT")
                {
                    hasLine = false;
                    current.Clear();
                }
                else if (line == "T*" || line == "ET")
                {
                    if (hasLine || line == "T*")
                    {
                        lines.Add(current.ToString());
                    }

                    current.Clear();
                    hasLine = line == "T*";
                }
                else if (line.StartsWith('<') && line.EndsWith("> Tj", StringComparison.Ordinal))
                {
                    var hex = line[1..^4];
                    for (var index = 0; index < hex.Length; index += 4)
                    {
                        current.Append(toUnicode[Convert.ToUInt16(hex.Substring(index, 4), 16)]);
                    }

                    hasLine = true;
                }
            }
        }

        return lines;
    }

    /// <summary>The decompressed stream of every object, in file order.</summary>
    public List<string> Streams()
    {
        return _objects.Values
            .OrderBy(range => range.Start)
            .Select(range => ReadStream(range.Start, range.End))
            .OfType<byte[]>()
            .Select(Encoding.Latin1.GetString)
            .ToList();
    }

    /// <summary>The decompressed stream of one object.</summary>
    public byte[] Stream(int objectNumber)
    {
        var (start, end) = _objects[objectNumber];
        return ReadStream(start, end) ?? throw new InvalidOperationException($"Object {objectNumber} has no stream.");
    }

    private byte[]? ReadStream(int start, int end)
    {
        var header = Text.IndexOf("stream\n", start, StringComparison.Ordinal);
        if (header < 0 || header > end)
        {
            return null;
        }

        var length = int.Parse(LengthPattern().Match(Text, start, header - start).Groups[1].Value, CultureInfo.InvariantCulture);
        using var input = new MemoryStream(_pdf, header + 7, length);
        using var zlib = new ZLibStream(input, CompressionMode.Decompress);
        using var output = new MemoryStream();
        zlib.CopyTo(output);
        return output.ToArray();
    }

    /// <summary>The Unicode text of every character ID.</summary>
    public Dictionary<ushort, string> CharacterIds => ReadToUnicode();

    private Dictionary<ushort, string> ReadToUnicode()
    {
        var cmap = Streams().Single(stream => stream.Contains("beginbfchar", StringComparison.Ordinal) || stream.Contains("begincmap", StringComparison.Ordinal));
        var map = new Dictionary<ushort, string>();
        // From the first mapping on: the code space range before it looks alike.
        foreach (Match match in BfCharPattern().Matches(cmap, Math.Max(0, cmap.IndexOf("beginbfchar", StringComparison.Ordinal))))
        {
            var units = match.Groups[2].Value;
            var text = new StringBuilder();
            for (var index = 0; index < units.Length; index += 4)
            {
                text.Append((char)Convert.ToUInt16(units.Substring(index, 4), 16));
            }

            map[Convert.ToUInt16(match.Groups[1].Value, 16)] = text.ToString();
        }

        return map;
    }

    [GeneratedRegex(@"(?m)^(\d+) 0 obj\n")]
    private static partial Regex ObjectPattern();

    [GeneratedRegex(@"startxref\n(\d+)\n%%EOF\n$")]
    private static partial Regex StartXrefPattern();

    [GeneratedRegex(@"/Type /Pages /Count (\d+)")]
    private static partial Regex PageCountPattern();

    [GeneratedRegex(@"/Length (\d+)")]
    private static partial Regex LengthPattern();

    [GeneratedRegex(@"<([0-9A-F]{4})> <([0-9A-F]+)>")]
    private static partial Regex BfCharPattern();
}
