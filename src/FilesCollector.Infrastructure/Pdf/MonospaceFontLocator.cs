namespace FilesCollector.Infrastructure.Pdf;

/// <summary>
/// Finds the monospaced TrueType font the PDF is set in: one that is installed with the
/// system, may be embedded, has fixed pitch and covers Latin and Cyrillic.
/// </summary>
/// <remarks>
/// Windows 10 and 11 always have Consolas; Courier New and Lucida Console follow. The Linux
/// names serve the tests on other systems. The font is embedded into each PDF as a subset,
/// so the reader does not need it installed.
/// </remarks>
public sealed class MonospaceFontLocator
{
    private static readonly string[] WindowsFonts = ["consola.ttf", "cour.ttf", "lucon.ttf"];

    private static readonly string[] OtherFonts =
    [
        "/usr/share/fonts/truetype/dejavu/DejaVuSansMono.ttf",
        "/usr/share/fonts/truetype/liberation/LiberationMono-Regular.ttf",
        "/usr/share/fonts/truetype/liberation2/LiberationMono-Regular.ttf",
        "/usr/share/fonts/truetype/freefont/FreeMono.ttf",
        "/Library/Fonts/Courier New.ttf",
        "/System/Library/Fonts/Supplemental/Courier New.ttf"
    ];

    private readonly IReadOnlyList<string> _candidates;
    private readonly object _syncRoot = new();
    private TrueTypeFont? _font;

    public MonospaceFontLocator()
        : this(GetDefaultCandidates())
    {
    }

    /// <param name="candidates">Font files in the order of preference.</param>
    public MonospaceFontLocator(IReadOnlyList<string> candidates)
    {
        _candidates = candidates;
    }

    /// <summary>The paths tried, in order.</summary>
    public IReadOnlyList<string> Candidates => _candidates;

    /// <summary>The first suitable font; loaded once.</summary>
    /// <exception cref="FileNotFoundException">No suitable font is installed.</exception>
    public TrueTypeFont GetFont()
    {
        lock (_syncRoot)
        {
            if (_font is not null)
            {
                return _font;
            }

            foreach (var path in _candidates.Where(File.Exists))
            {
                try
                {
                    var font = TrueTypeFont.Load(path);
                    if (IsSuitable(font))
                    {
                        return _font = font;
                    }
                }
                catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
                {
                    // Try the next one.
                }
            }

            throw new FileNotFoundException(
                "No monospaced TrueType font with Cyrillic letters that may be embedded was found. Looked for: " +
                string.Join(", ", _candidates.Select(Path.GetFileName)) + ".");
        }
    }

    /// <summary>Fixed pitch, embeddable, with Latin, digits, Cyrillic and the box-drawing and table characters of the report.</summary>
    public static bool IsSuitable(TrueTypeFont font)
    {
        ArgumentNullException.ThrowIfNull(font);
        return font.CanEmbed &&
            (font.IsFixedPitch || font.GetAdvanceWidth(font.GetGlyph('i')) == font.GetAdvanceWidth(font.GetGlyph('W'))) &&
            "AZaz09|`#Жжё—".All(character => font.HasGlyph(character));
    }

    private static string[] GetDefaultCandidates()
    {
        var candidates = new List<string>();
        if (OperatingSystem.IsWindows())
        {
            var systemFonts = Environment.GetFolderPath(Environment.SpecialFolder.Fonts);
            var userFonts = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Microsoft", "Windows", "Fonts");
            foreach (var name in WindowsFonts)
            {
                candidates.Add(Path.Combine(systemFonts, name));
                candidates.Add(Path.Combine(userFonts, name));
            }
        }

        candidates.AddRange(OtherFonts);
        return [.. candidates];
    }
}
