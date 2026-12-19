using System.Buffers.Binary;

namespace FilesCollector.Infrastructure.Pdf;

/// <summary>
/// The parts of a TrueType font (<c>.ttf</c> with <c>glyf</c> outlines) a PDF needs: the
/// character map, the metrics, the embedding permissions, and a subset with only the
/// glyphs in use.
/// </summary>
/// <remarks>
/// The subset keeps every glyph number (unused glyphs become empty), so glyph numbers in
/// the PDF stay those of the original font; only the tables a PDF viewer needs for a
/// CID-keyed TrueType font are kept (head, hhea, maxp, hmtx, loca, glyf and the hinting
/// tables cvt, fpgm, prep).
/// </remarks>
public sealed class TrueTypeFont
{
    private static readonly string[] SubsetTables = ["cvt ", "fpgm", "glyf", "head", "hhea", "hmtx", "loca", "maxp", "prep"];

    private readonly byte[] _data;
    private readonly Dictionary<string, (int Offset, int Length)> _tables;
    private readonly Dictionary<int, ushort> _characterMap;
    private readonly ushort[] _advanceWidths;
    private readonly int[] _glyphOffsets;

    private TrueTypeFont(byte[] data, string filePath)
    {
        _data = data;
        FilePath = filePath;
        _tables = ReadTableDirectory(data);
        foreach (var required in new[] { "head", "hhea", "hmtx", "maxp", "loca", "glyf", "cmap" })
        {
            if (!_tables.ContainsKey(required))
            {
                throw new InvalidDataException($"The font has no '{required}' table (only TrueType outlines are supported): {filePath}");
            }
        }

        var head = Table("head");
        UnitsPerEm = BinaryPrimitives.ReadUInt16BigEndian(head.Slice(18));
        var bbox = (X0: ReadInt16(head, 36), Y0: ReadInt16(head, 38), X1: ReadInt16(head, 40), Y1: ReadInt16(head, 42));
        BoundingBox = (bbox.X0, bbox.Y0, bbox.X1, bbox.Y1);
        var longOffsets = ReadInt16(head, 50) == 1;

        var hhea = Table("hhea");
        Ascender = ReadInt16(hhea, 4);
        Descender = ReadInt16(hhea, 6);
        var metricCount = BinaryPrimitives.ReadUInt16BigEndian(hhea.Slice(34));
        GlyphCount = BinaryPrimitives.ReadUInt16BigEndian(Table("maxp").Slice(4));

        var hmtx = Table("hmtx");
        _advanceWidths = new ushort[GlyphCount];
        ushort lastAdvance = 0;
        for (var glyph = 0; glyph < GlyphCount; glyph++)
        {
            if (glyph < metricCount)
            {
                lastAdvance = BinaryPrimitives.ReadUInt16BigEndian(hmtx.Slice(glyph * 4));
            }

            _advanceWidths[glyph] = lastAdvance;
        }

        var loca = Table("loca");
        _glyphOffsets = new int[GlyphCount + 1];
        for (var glyph = 0; glyph <= GlyphCount; glyph++)
        {
            _glyphOffsets[glyph] = longOffsets
                ? (int)BinaryPrimitives.ReadUInt32BigEndian(loca.Slice(glyph * 4))
                : BinaryPrimitives.ReadUInt16BigEndian(loca.Slice(glyph * 2)) * 2;
        }

        _characterMap = ReadCharacterMap(Table("cmap"));
        if (_tables.ContainsKey("OS/2"))
        {
            var os2 = Table("OS/2");
            EmbeddingFlags = BinaryPrimitives.ReadUInt16BigEndian(os2.Slice(8));
            CapHeight = BinaryPrimitives.ReadUInt16BigEndian(os2) >= 2 && os2.Length >= 90 ? ReadInt16(os2, 88) : (short)(Ascender * 7 / 10);
        }
        else
        {
            CapHeight = (short)(Ascender * 7 / 10);
        }

        IsFixedPitch = _tables.ContainsKey("post") && BinaryPrimitives.ReadUInt32BigEndian(Table("post").Slice(12)) != 0;
        PostScriptName = ReadPostScriptName() ?? Path.GetFileNameWithoutExtension(filePath);
    }

    public string FilePath { get; }

    public string PostScriptName { get; }

    public int UnitsPerEm { get; }

    public int GlyphCount { get; }

    public short Ascender { get; }

    public short Descender { get; }

    public short CapHeight { get; }

    public (short XMin, short YMin, short XMax, short YMax) BoundingBox { get; }

    /// <summary><c>OS/2.fsType</c>: the embedding permissions.</summary>
    public int EmbeddingFlags { get; }

    /// <summary>The font may be embedded (not "restricted license", not bitmap-only).</summary>
    public bool CanEmbed => (EmbeddingFlags & 0x0002) == 0 && (EmbeddingFlags & 0x0200) == 0;

    /// <summary>The font may be embedded only as a whole.</summary>
    public bool ForbidsSubsetting => (EmbeddingFlags & 0x0100) != 0;

    public bool IsFixedPitch { get; }

    public static TrueTypeFont Load(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        try
        {
            return new TrueTypeFont(File.ReadAllBytes(filePath), filePath);
        }
        catch (Exception exception) when (exception is ArgumentOutOfRangeException or IndexOutOfRangeException)
        {
            throw new InvalidDataException($"The font file is damaged: {filePath}", exception);
        }
    }

    /// <summary>The glyph for a Unicode code point; 0 (the missing-glyph box) when the font has none.</summary>
    public ushort GetGlyph(int codePoint)
    {
        return _characterMap.TryGetValue(codePoint, out var glyph) ? glyph : (ushort)0;
    }

    public bool HasGlyph(int codePoint) => GetGlyph(codePoint) != 0;

    /// <summary>The advance width of a glyph, in font units.</summary>
    public int GetAdvanceWidth(ushort glyph) => glyph < _advanceWidths.Length ? _advanceWidths[glyph] : _advanceWidths[0];

    /// <summary>
    /// The font file for embedding: a subset with the given glyphs (and the glyphs they are
    /// built from), or the whole file when the font forbids subsetting.
    /// </summary>
    public byte[] CreateSubset(IEnumerable<ushort> glyphs)
    {
        ArgumentNullException.ThrowIfNull(glyphs);
        if (ForbidsSubsetting)
        {
            return _data;
        }

        // The missing-glyph box (0) is always kept.
        var keep = new HashSet<ushort>();
        var pending = new Stack<ushort>(glyphs.Append((ushort)0));
        while (pending.Count > 0)
        {
            var glyph = pending.Pop();
            if (glyph >= GlyphCount || !keep.Add(glyph))
            {
                continue;
            }

            foreach (var component in GetComponents(glyph))
            {
                if (!keep.Contains(component))
                {
                    pending.Push(component);
                }
            }
        }

        // glyf with only the kept glyphs, each padded to 4 bytes; loca in the long format.
        var glyf = Table("glyf");
        using var newGlyf = new MemoryStream();
        var newLoca = new byte[(GlyphCount + 1) * 4];
        for (var glyph = 0; glyph < GlyphCount; glyph++)
        {
            BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(glyph * 4), (uint)newGlyf.Length);
            var length = _glyphOffsets[glyph + 1] - _glyphOffsets[glyph];
            if (length > 0 && keep.Contains((ushort)glyph))
            {
                newGlyf.Write(glyf.Slice(_glyphOffsets[glyph], length));
                while (newGlyf.Length % 4 != 0)
                {
                    newGlyf.WriteByte(0);
                }
            }
        }

        BinaryPrimitives.WriteUInt32BigEndian(newLoca.AsSpan(GlyphCount * 4), (uint)newGlyf.Length);
        var head = Table("head").ToArray();
        BinaryPrimitives.WriteInt16BigEndian(head.AsSpan(50), 1);
        BinaryPrimitives.WriteUInt32BigEndian(head.AsSpan(8), 0);

        var tables = new SortedDictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (var tag in SubsetTables)
        {
            switch (tag)
            {
                case "glyf":
                    tables[tag] = newGlyf.ToArray();
                    break;
                case "loca":
                    tables[tag] = newLoca;
                    break;
                case "head":
                    tables[tag] = head;
                    break;
                default:
                    if (_tables.ContainsKey(tag))
                    {
                        tables[tag] = Table(tag).ToArray();
                    }

                    break;
            }
        }

        return WriteFont(tables);
    }

    /// <summary>The glyphs a composite glyph is built from.</summary>
    private IEnumerable<ushort> GetComponents(ushort glyph)
    {
        var length = _glyphOffsets[glyph + 1] - _glyphOffsets[glyph];
        if (length <= 10)
        {
            yield break;
        }

        var data = Table("glyf").Slice(_glyphOffsets[glyph], length).ToArray();
        if (BinaryPrimitives.ReadInt16BigEndian(data) >= 0)
        {
            yield break;
        }

        const int argumentsAreWords = 0x0001, hasScale = 0x0008, moreComponents = 0x0020, hasXyScale = 0x0040, hasTwoByTwo = 0x0080;
        var position = 10;
        int flags;
        do
        {
            flags = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
            yield return BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 2));
            position += 4 + ((flags & argumentsAreWords) != 0 ? 4 : 2);
            position += (flags & hasTwoByTwo) != 0 ? 8 : (flags & hasXyScale) != 0 ? 4 : (flags & hasScale) != 0 ? 2 : 0;
        }
        while ((flags & moreComponents) != 0 && position + 4 <= data.Length);
    }

    private static byte[] WriteFont(SortedDictionary<string, byte[]> tables)
    {
        var count = tables.Count;
        var searchRange = 1;
        var entrySelector = 0;
        while (searchRange * 2 <= count)
        {
            searchRange *= 2;
            entrySelector++;
        }

        searchRange *= 16;
        var headerLength = 12 + (16 * count);
        var output = new MemoryStream();
        var header = new byte[headerLength];
        BinaryPrimitives.WriteUInt32BigEndian(header, 0x00010000);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), (ushort)count);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)searchRange);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)entrySelector);
        BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(10), (ushort)((count * 16) - searchRange));
        output.Write(header);

        var offset = headerLength;
        var index = 0;
        var headOffset = -1;
        foreach (var (tag, data) in tables)
        {
            var entry = header.AsSpan(12 + (index * 16));
            Encoding.ASCII.GetBytes(tag, entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(4), Checksum(data));
            BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(8), (uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry.Slice(12), (uint)data.Length);
            if (tag == "head")
            {
                headOffset = offset;
            }

            output.Write(data);
            var padding = (4 - (data.Length % 4)) % 4;
            output.Write(new byte[padding]);
            offset += data.Length + padding;
            index++;
        }

        var font = output.ToArray();
        header.CopyTo(font, 0);
        if (headOffset >= 0)
        {
            // checkSumAdjustment makes the checksum of the whole font 0xB1B0AFBA.
            BinaryPrimitives.WriteUInt32BigEndian(font.AsSpan(headOffset + 8), unchecked(0xB1B0AFBA - Checksum(font)));
        }

        return font;
    }

    private static uint Checksum(ReadOnlySpan<byte> data)
    {
        uint sum = 0;
        for (var index = 0; index < data.Length; index += 4)
        {
            uint word = 0;
            for (var offset = 0; offset < 4; offset++)
            {
                word = (word << 8) | (index + offset < data.Length ? data[index + offset] : 0u);
            }

            sum = unchecked(sum + word);
        }

        return sum;
    }

    private ReadOnlySpan<byte> Table(string tag)
    {
        var (offset, length) = _tables[tag];
        return _data.AsSpan(offset, length);
    }

    private static short ReadInt16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadInt16BigEndian(data.Slice(offset));

    private static Dictionary<string, (int Offset, int Length)> ReadTableDirectory(byte[] data)
    {
        var version = BinaryPrimitives.ReadUInt32BigEndian(data);
        if (version != 0x00010000 && version != 0x74727565)
        {
            throw new InvalidDataException("Only TrueType fonts (.ttf) are supported.");
        }

        var count = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4));
        var tables = new Dictionary<string, (int, int)>(StringComparer.Ordinal);
        for (var index = 0; index < count; index++)
        {
            var entry = data.AsSpan(12 + (index * 16), 16);
            var tag = Encoding.ASCII.GetString(entry[..4]);
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(8));
            var length = (int)BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(12));
            if (offset < 0 || length < 0 || offset + length > data.Length)
            {
                throw new InvalidDataException($"The font table '{tag}' lies outside the file.");
            }

            tables[tag] = (offset, length);
        }

        return tables;
    }

    /// <summary>The Unicode character map: format 12 (all planes) when present, otherwise format 4 (BMP).</summary>
    private static Dictionary<int, ushort> ReadCharacterMap(ReadOnlySpan<byte> cmap)
    {
        var count = BinaryPrimitives.ReadUInt16BigEndian(cmap.Slice(2));
        int format4 = -1, format12 = -1;
        for (var index = 0; index < count; index++)
        {
            var record = cmap.Slice(4 + (index * 8));
            var platform = BinaryPrimitives.ReadUInt16BigEndian(record);
            var encoding = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(2));
            var offset = (int)BinaryPrimitives.ReadUInt32BigEndian(record.Slice(4));
            var format = BinaryPrimitives.ReadUInt16BigEndian(cmap.Slice(offset));
            var isUnicode = platform == 0 || (platform == 3 && encoding is 1 or 10);
            if (isUnicode && format == 12)
            {
                format12 = offset;
            }
            else if (isUnicode && format == 4 && format4 < 0)
            {
                format4 = offset;
            }
        }

        var map = new Dictionary<int, ushort>();
        if (format12 >= 0)
        {
            var table = cmap.Slice(format12);
            var groups = (int)BinaryPrimitives.ReadUInt32BigEndian(table.Slice(12));
            for (var group = 0; group < groups; group++)
            {
                var entry = table.Slice(16 + (group * 12));
                var start = (int)BinaryPrimitives.ReadUInt32BigEndian(entry);
                var end = (int)BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(4));
                var glyph = (int)BinaryPrimitives.ReadUInt32BigEndian(entry.Slice(8));
                for (var codePoint = start; codePoint <= end && codePoint <= 0x10FFFF; codePoint++)
                {
                    map[codePoint] = (ushort)(glyph + codePoint - start);
                }
            }

            return map;
        }

        if (format4 < 0)
        {
            throw new InvalidDataException("The font has no Unicode character map.");
        }

        var segments = cmap.Slice(format4);
        var segmentCount = BinaryPrimitives.ReadUInt16BigEndian(segments.Slice(6)) / 2;
        var endCodes = 14;
        var startCodes = endCodes + (segmentCount * 2) + 2;
        var deltas = startCodes + (segmentCount * 2);
        var rangeOffsets = deltas + (segmentCount * 2);
        for (var segment = 0; segment < segmentCount; segment++)
        {
            var end = BinaryPrimitives.ReadUInt16BigEndian(segments.Slice(endCodes + (segment * 2)));
            var start = BinaryPrimitives.ReadUInt16BigEndian(segments.Slice(startCodes + (segment * 2)));
            var delta = BinaryPrimitives.ReadInt16BigEndian(segments.Slice(deltas + (segment * 2)));
            var rangeOffset = BinaryPrimitives.ReadUInt16BigEndian(segments.Slice(rangeOffsets + (segment * 2)));
            for (var codePoint = start; codePoint <= end && codePoint != 0xFFFF; codePoint++)
            {
                int glyph;
                if (rangeOffset == 0)
                {
                    glyph = (codePoint + delta) & 0xFFFF;
                }
                else
                {
                    var glyphPosition = rangeOffsets + (segment * 2) + rangeOffset + ((codePoint - start) * 2);
                    glyph = BinaryPrimitives.ReadUInt16BigEndian(segments.Slice(glyphPosition));
                    if (glyph != 0)
                    {
                        glyph = (glyph + delta) & 0xFFFF;
                    }
                }

                if (glyph != 0)
                {
                    map[codePoint] = (ushort)glyph;
                }
            }
        }

        return map;
    }

    /// <summary>The PostScript name (name ID 6) from the 'name' table.</summary>
    private string? ReadPostScriptName()
    {
        if (!_tables.ContainsKey("name"))
        {
            return null;
        }

        var name = Table("name");
        var count = BinaryPrimitives.ReadUInt16BigEndian(name.Slice(2));
        var storage = BinaryPrimitives.ReadUInt16BigEndian(name.Slice(4));
        for (var index = 0; index < count; index++)
        {
            var record = name.Slice(6 + (index * 12));
            var platform = BinaryPrimitives.ReadUInt16BigEndian(record);
            var nameId = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(6));
            var length = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(8));
            var offset = BinaryPrimitives.ReadUInt16BigEndian(record.Slice(10));
            if (nameId != 6 || storage + offset + length > name.Length)
            {
                continue;
            }

            var bytes = name.Slice(storage + offset, length);
            var text = platform is 0 or 3 ? Encoding.BigEndianUnicode.GetString(bytes) : Encoding.Latin1.GetString(bytes);
            var clean = new string(text.Where(character => character is > ' ' and < (char)127 and not ('[' or ']' or '(' or ')' or '{' or '}' or '<' or '>' or '/' or '%')).ToArray());
            if (clean.Length > 0)
            {
                return clean;
            }
        }

        return null;
    }
}
