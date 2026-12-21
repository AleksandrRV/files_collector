using System.Globalization;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// Step 23: the contrast of the palettes, computed from the resource dictionaries of the
/// application (WCAG 2.1: 4.5:1 for text, 3:1 for the borders of fields, the focus ring and
/// the mode dots), and resources that every window can find.
/// </summary>
public sealed partial class ThemeContrastTests
{
    /// <summary>Colors of text. Each one is checked on every background.</summary>
    private static readonly string[] TextBrushes =
    [
        "TextPrimaryBrush", "TextSecondaryBrush", "AccentBrush", "DangerBrush", "WarningBrush", "SuccessBrush",
        "ModeFullBrush", "ModeSignaturesBrush", "ModeListedBrush", "ModeExcludedBrush"
    ];

    /// <summary>Everything text stands on: windows, cards, hovered rows, selected rows, pressed and checked buttons.</summary>
    private static readonly string[] Backgrounds =
    [
        "AppBackgroundBrush", "SurfaceBrush", "SurfaceAltBrush", Highlight, InactiveHighlight, "AccentSubtleBrush over SurfaceBrush"
    ];

    private const string Highlight = "{x:Static SystemColors.HighlightBrushKey}";
    private const string HighlightText = "{x:Static SystemColors.HighlightTextBrushKey}";
    private const string InactiveHighlight = "{x:Static SystemColors.InactiveSelectionHighlightBrushKey}";
    private const string InactiveHighlightText = "{x:Static SystemColors.InactiveSelectionHighlightTextBrushKey}";
    private const string CellFocus = "{x:Static DataGrid.FocusBorderBrushKey}";

    public static TheoryData<string> Palettes => new() { "Colors.Light.xaml", "Colors.Dark.xaml" };

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Every_text_color_has_a_contrast_of_at_least_4_5_on_every_background(string palette)
    {
        var colors = ReadPalette(palette);
        var failures = new List<string>();
        foreach (var text in TextBrushes)
        {
            foreach (var background in Backgrounds)
            {
                var ratio = Contrast(colors[text], Background(colors, background));
                if (ratio < 4.5)
                {
                    failures.Add($"{text} on {background}: {ratio:F2}:1");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Selected_rows_and_the_main_button_are_readable(string palette)
    {
        var colors = ReadPalette(palette);

        Contrast(colors[HighlightText], colors[Highlight]).Should().BeGreaterThanOrEqualTo(4.5);
        Contrast(colors[InactiveHighlightText], colors[InactiveHighlight]).Should().BeGreaterThanOrEqualTo(4.5);
        Contrast(colors["AccentForegroundBrush"], colors["AccentBrush"]).Should().BeGreaterThanOrEqualTo(4.5, "the text of Create report");
        Contrast(colors["AccentForegroundBrush"], colors["AccentHoverBrush"]).Should().BeGreaterThanOrEqualTo(4.5, "the main button under the mouse");
    }

    [Theory]
    [MemberData(nameof(Palettes))]
    public void Field_borders_the_focus_ring_and_the_mode_dots_have_a_contrast_of_at_least_3(string palette)
    {
        var colors = ReadPalette(palette);
        var failures = new List<string>();
        foreach (var (shape, backgrounds) in new (string, string[])[]
        {
            ("ControlBorderBrush", ["AppBackgroundBrush", "SurfaceBrush"]),
            ("FocusStrokeBrush", Backgrounds),
            (CellFocus, [Highlight, InactiveHighlight, "SurfaceBrush"]),
            ("ModeFullBrush", ["SurfaceBrush"]),
            ("ModeSignaturesBrush", ["SurfaceBrush"]),
            ("ModeListedBrush", ["SurfaceBrush"]),
            ("ModeExcludedBrush", ["SurfaceBrush"]),
            ("WarningBrush", ["AppBackgroundBrush", "SurfaceBrush"])
        })
        {
            foreach (var background in backgrounds)
            {
                var ratio = Contrast(colors[shape], Background(colors, background));
                if (ratio < 3)
                {
                    failures.Add($"{shape} on {background}: {ratio:F2}:1");
                }
            }
        }

        failures.Should().BeEmpty();
    }

    [Fact]
    public void The_palettes_define_the_same_colors()
    {
        var light = ReadPalette("Colors.Light.xaml").Keys;
        var dark = ReadPalette("Colors.Dark.xaml").Keys;
        var highContrast = PaletteKeys("Colors.HighContrast.xaml");

        dark.Should().BeEquivalentTo(light);
        // High contrast keeps the selection colors of Windows; every color of the program comes from Windows.
        highContrast.Should().BeEquivalentTo(light.Where(key => !key.StartsWith("{x:Static", StringComparison.Ordinal)));
        File.ReadAllText(AppFiles.Find("Themes/Colors.HighContrast.xaml")).Should().NotContain("Color=\"#", "high contrast uses only the colors chosen in Windows");
    }

    [Fact]
    public void Every_resource_used_by_the_windows_exists()
    {
        // A missing DynamicResource shows nothing and reports nothing: the text stays black.
        var defined = new HashSet<string>(StringComparer.Ordinal);
        foreach (var file in AppFiles.Xaml())
        {
            foreach (var element in XDocument.Load(file).Descendants())
            {
                if (element.Attribute(AppFiles.Xaml2006 + "Key") is { } key)
                {
                    defined.Add(key.Value);
                }
            }
        }

        var used = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var file in AppFiles.Xaml())
        {
            foreach (Match match in DynamicResourcePattern().Matches(File.ReadAllText(file)))
            {
                used.Add(match.Groups["key"].Value);
            }
        }

        foreach (var file in Directory.EnumerateFiles(AppFiles.Directory, "*.cs", SearchOption.AllDirectories).Where(path => !AppFiles.IsBuildOutput(path)))
        {
            foreach (Match match in CodeResourcePattern().Matches(File.ReadAllText(file)))
            {
                used.Add(match.Groups["key"].Value);
            }
        }

        used.Should().Contain("TextPrimaryBrush").And.Contain("AccentButtonStyle", "the dialogs set styles from code");
        used.Where(key => !defined.Contains(key)).Should().BeEmpty();
    }

    [Fact]
    public void Text_is_never_made_paler_with_opacity()
    {
        // Step 23: excluded rows used Opacity 0.55, which fell to 1.55:1. Only disabled controls
        // (exempt from the contrast rule) and a pressed button may be paler.
        var problems = new List<string>();
        foreach (var file in AppFiles.Xaml())
        {
            foreach (var element in XDocument.Load(file, LoadOptions.SetLineInfo).Descendants())
            {
                var isOpacitySetter = element.Name.LocalName == "Setter" && (string?)element.Attribute("Property") == "Opacity";
                var opacityAttribute = element.Attribute("Opacity");
                if (!isOpacitySetter && opacityAttribute is null)
                {
                    continue;
                }

                var trigger = element.Ancestors().FirstOrDefault(ancestor => ancestor.Name.LocalName is "Trigger" or "DataTrigger" or "MultiTrigger");
                var allowed = trigger is not null && trigger.Name.LocalName == "Trigger"
                    && (((string?)trigger.Attribute("Property") == "IsEnabled" && (string?)trigger.Attribute("Value") == "False")
                        || ((string?)trigger.Attribute("Property") == "IsPressed" && (string?)trigger.Attribute("Value") == "True"));
                if (!allowed)
                {
                    problems.Add($"{Path.GetFileName(file)}({((System.Xml.IXmlLineInfo)element).LineNumber})");
                }
            }
        }

        problems.Should().BeEmpty();
    }

    [Fact]
    public void Every_text_color_used_by_the_windows_is_checked()
    {
        // A brush that sets text but is missing from the list above would escape the contrast check.
        var exempt = new HashSet<string>(StringComparer.Ordinal) { "AccentForegroundBrush", HighlightText, InactiveHighlightText };
        var problems = new List<string>();
        foreach (var file in AppFiles.Xaml())
        {
            foreach (var element in XDocument.Load(file, LoadOptions.SetLineInfo).Descendants())
            {
                var value = element.Name.LocalName == "Setter" && ((string?)element.Attribute("Property"))?.EndsWith("Foreground", StringComparison.Ordinal) == true
                    ? (string?)element.Attribute("Value")
                    : element.Attributes().FirstOrDefault(attribute => attribute.Name.LocalName.EndsWith("Foreground", StringComparison.Ordinal))?.Value;
                if (value is null || DynamicResourcePattern().Match(value) is not { Success: true } match)
                {
                    continue;
                }

                var key = match.Groups["key"].Value;
                var inDisabledTrigger = element.Ancestors().Any(ancestor => ancestor.Name.LocalName == "Trigger"
                    && (string?)ancestor.Attribute("Property") == "IsEnabled" && (string?)ancestor.Attribute("Value") == "False");
                if (!TextBrushes.Contains(key) && !exempt.Contains(key) && !(key == "TextDisabledBrush" && inDisabledTrigger))
                {
                    problems.Add($"{Path.GetFileName(file)}({((System.Xml.IXmlLineInfo)element).LineNumber}): {key}");
                }
            }
        }

        problems.Should().BeEmpty();
    }

    [Theory]
    [InlineData("#FFFFFF", "#000000", 21.0)]
    [InlineData("#777777", "#FFFFFF", 4.48)]
    [InlineData("#1B1F24", "#1B1F24", 1.0)]
    public void The_contrast_is_computed_as_WCAG_defines_it(string first, string second, double expected)
    {
        Contrast(Parse(first), Parse(second)).Should().BeApproximately(expected, 0.01);
    }

    [Fact]
    public void A_translucent_color_is_blended_with_what_lies_under_it()
    {
        Blend(Parse("#80000000"), Parse("#FFFFFF")).Should().Be((0x7F, 0x7F, 0x7F));
    }

    private static (int R, int G, int B) Background(Dictionary<string, (int A, int R, int G, int B)> colors, string background)
    {
        var parts = background.Split(" over ");
        var color = colors[parts[0]];
        return parts.Length == 1 ? (color.R, color.G, color.B) : Blend(color, colors[parts[1]]);
    }

    private static (int R, int G, int B) Blend((int A, int R, int G, int B) top, (int A, int R, int G, int B) under)
    {
        var alpha = top.A / 255d;
        return ((int)Math.Round(top.R * alpha + under.R * (1 - alpha)), (int)Math.Round(top.G * alpha + under.G * (1 - alpha)), (int)Math.Round(top.B * alpha + under.B * (1 - alpha)));
    }

    private static double Contrast((int A, int R, int G, int B) foreground, (int R, int G, int B) background)
    {
        foreground.A.Should().Be(255, "a text color is opaque");
        return Contrast((foreground.R, foreground.G, foreground.B), background);
    }

    private static double Contrast((int A, int R, int G, int B) foreground, (int A, int R, int G, int B) background)
    {
        return Contrast(foreground, (background.R, background.G, background.B));
    }

    private static double Contrast((int R, int G, int B) first, (int R, int G, int B) second)
    {
        var (a, b) = (Luminance(first), Luminance(second));
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }

    private static double Luminance((int R, int G, int B) color)
    {
        static double Channel(int value)
        {
            var c = value / 255d;
            return c <= 0.04045 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Channel(color.R) + 0.7152 * Channel(color.G) + 0.0722 * Channel(color.B);
    }

    private static Dictionary<string, (int A, int R, int G, int B)> ReadPalette(string fileName)
    {
        return XDocument.Load(AppFiles.Find("Themes/" + fileName)).Root!.Elements()
            .Where(element => element.Name.LocalName == "SolidColorBrush")
            .ToDictionary(element => (string)element.Attribute(AppFiles.Xaml2006 + "Key")!, element => Parse((string)element.Attribute("Color")!), StringComparer.Ordinal);
    }

    private static List<string> PaletteKeys(string fileName)
    {
        return XDocument.Load(AppFiles.Find("Themes/" + fileName)).Root!.Elements()
            .Select(element => (string)element.Attribute(AppFiles.Xaml2006 + "Key")!).ToList();
    }

    private static (int A, int R, int G, int B) Parse(string color)
    {
        var hex = color.TrimStart('#');
        var value = uint.Parse(hex, NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        return hex.Length == 8
            ? ((int)(value >> 24), (int)((value >> 16) & 0xFF), (int)((value >> 8) & 0xFF), (int)(value & 0xFF))
            : (255, (int)((value >> 16) & 0xFF), (int)((value >> 8) & 0xFF), (int)(value & 0xFF));
    }

    [GeneratedRegex(@"\{DynamicResource\s+(?<key>\{x:Static [^}]+\}|[A-Za-z][A-Za-z0-9]*)\}")]
    private static partial Regex DynamicResourcePattern();

    [GeneratedRegex(@"SetResourceReference\([^,]+,\s*""(?<key>[A-Za-z][A-Za-z0-9]*)""\)|\(""\\u[0-9A-F]{4}"",\s*""(?<key>[A-Za-z]+Brush)""")]
    private static partial Regex CodeResourcePattern();
}

/// <summary>The source files of FilesCollector.App, found above the test output folder.</summary>
internal static class AppFiles
{
    public static readonly XNamespace Xaml2006 = "http://schemas.microsoft.com/winfx/2006/xaml";

    public static string Directory { get; } = FindDirectory();

    public static string Find(string relativePath)
    {
        var path = Path.Combine(Directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? path : throw new FileNotFoundException($"{relativePath} was not found in FilesCollector.App.", path);
    }

    /// <summary>Every XAML file of the application: windows, the application and the themes.</summary>
    public static IEnumerable<string> Xaml()
    {
        return System.IO.Directory.EnumerateFiles(Directory, "*.xaml", SearchOption.AllDirectories).Where(path => !IsBuildOutput(path)).Order(StringComparer.Ordinal);
    }

    public static bool IsBuildOutput(string path)
    {
        var relative = Path.GetRelativePath(Directory, path).Replace('\\', '/');
        return relative.StartsWith("bin/", StringComparison.Ordinal) || relative.StartsWith("obj/", StringComparison.Ordinal);
    }

    private static string FindDirectory()
    {
        // The test assembly lies in src\FilesCollector.Presentation.Tests\bin\<configuration>\<framework>.
        var start = Path.GetDirectoryName(typeof(AppFiles).Assembly.Location) ?? AppContext.BaseDirectory;
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "FilesCollector.App");
            if (File.Exists(Path.Combine(candidate, "FilesCollector.App.csproj")))
            {
                return candidate;
            }
        }

        throw new DirectoryNotFoundException("FilesCollector.App was not found above the test output folder.");
    }
}
