using System.Collections;
using System.Globalization;
using System.Reflection;
using System.Resources;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using FilesCollector.Core;
using FilesCollector.Core.Localization;
using FilesCollector.Presentation.Localization;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The interface texts in English and Russian: both languages have every text with the same
/// placeholders, the typed classes match the resources, and no text is left in the code or in
/// the window markup.
/// </summary>
public sealed partial class LocalizationResourceTests
{
    private static readonly CultureInfo Russian = CultureInfo.GetCultureInfo(UiCulture.Russian);

    /// <summary>Texts that are the same in both languages on purpose (names, punctuation-only formats).</summary>
    private static readonly HashSet<string> SameInBothLanguages =
    [
        "CommaSuffix", "DetailSuffix", "SkippedFileLine", "GitIgnoreRootWithExtras", "GitIgnoreLabel",
        "DialogOk", "Pdf", "LanguageEnglish", "LanguageRussian"
    ];

    public static TheoryData<string> ResourceSets => new() { "Ui", "Core" };

    [Theory]
    [MemberData(nameof(ResourceSets))]
    public void Every_text_has_a_Russian_translation_with_the_same_placeholders(string set)
    {
        var resources = GetResources(set);
        var english = ReadSet(resources, CultureInfo.InvariantCulture);
        var russian = ReadSet(resources, Russian);
        var problems = new List<string>();

        foreach (var (key, text) in english)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                problems.Add($"{key}: the English text is empty");
            }

            var pluralBase = LocalizationCodeGenerator.PluralBase(key);
            if (pluralBase is not null)
            {
                // Russian has three forms; "_Other" of English falls back to the English text.
                foreach (var form in new[] { "_One", "_Few", "_Many" })
                {
                    if (!russian.TryGetValue(pluralBase + form, out var translated) || string.IsNullOrWhiteSpace(translated))
                    {
                        problems.Add($"{pluralBase + form}: the Russian plural form is missing");
                    }
                    else if (!Placeholders(translated).SetEquals(Placeholders(text)))
                    {
                        problems.Add($"{pluralBase + form}: placeholders differ from {key}");
                    }
                }

                continue;
            }

            if (!russian.TryGetValue(key, out var russianText) || string.IsNullOrWhiteSpace(russianText))
            {
                problems.Add($"{key}: no Russian text");
                continue;
            }

            if (!Placeholders(russianText).SetEquals(Placeholders(text)))
            {
                problems.Add($"{key}: placeholders {string.Join(",", Placeholders(text))} in English, {string.Join(",", Placeholders(russianText))} in Russian");
            }

            if (russianText == text && !SameInBothLanguages.Contains(key))
            {
                problems.Add($"{key}: the Russian text is the English one");
            }
        }

        foreach (var key in russian.Keys)
        {
            var isKnown = english.ContainsKey(key) ||
                (LocalizationCodeGenerator.PluralBase(key) is { } pluralBase && english.ContainsKey(pluralBase + "_Other"));
            if (!isKnown)
            {
                problems.Add($"{key}: only in Russian");
            }
        }

        problems.Should().BeEmpty();
        english.Should().NotBeEmpty();
    }

    [Theory]
    [InlineData("FilesCollector.Presentation/Localization/UiStrings.resx", "FilesCollector.Presentation.Localization", "UiText", "FilesCollector.Presentation/Localization/UiText.Generated.cs")]
    [InlineData("FilesCollector.Core/Localization/CoreStrings.resx", "FilesCollector.Core.Localization", "CoreText", "FilesCollector.Core/Localization/CoreText.Generated.cs")]
    public void The_typed_texts_match_the_resources(string resx, string @namespace, string className, string generated)
    {
        var expected = LocalizationCodeGenerator.Generate(SourceFiles.Find(resx), @namespace, className);
        var path = SourceFiles.Find(generated);
        if (Environment.GetEnvironmentVariable("FC_UPDATE_GENERATED") == "1")
        {
            File.WriteAllText(path, expected.Replace("\n", "\r\n", StringComparison.Ordinal), new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        File.ReadAllText(path).ReplaceLineEndings("\n").Should().Be(
            expected,
            $"{generated} is generated from {resx}; run the tests with FC_UPDATE_GENERATED=1 to write it again");
    }

    [Fact]
    public void Every_interface_text_is_used()
    {
        var code = string.Concat(SourceFiles.CSharp("FilesCollector.Presentation", "FilesCollector.App").Select(File.ReadAllText));
        var markup = string.Concat(AppFiles.Xaml().Select(File.ReadAllText));
        var used = UiTextReference().Matches(code).Select(match => match.Groups[1].Value)
            .Concat(LocReference().Matches(markup).Select(match => match.Groups[1].Value))
            .ToHashSet(StringComparer.Ordinal);
        // The hand-written part maps modes, rule sources and reasons to their texts by name.
        var handWritten = File.ReadAllText(SourceFiles.Find("FilesCollector.Presentation/Localization/UiText.cs"));
        used.UnionWith(Regex.Matches(handWritten, @"\b[A-Z]\w+\b").Select(match => match.Value));

        var unused = ReadSet(UiText.Resources, CultureInfo.InvariantCulture).Keys
            .Where(key => !used.Contains(LocalizationCodeGenerator.PluralBase(key) ?? key))
            .Order(StringComparer.Ordinal)
            .ToList();

        unused.Should().BeEmpty("a text nobody shows is a leftover");
    }

    [Fact]
    public void Every_text_key_of_the_window_markup_exists()
    {
        var missing = AppFiles.Xaml()
            .SelectMany(path => LocReference().Matches(File.ReadAllText(path)).Select(match => (File: Path.GetFileName(path), Key: match.Groups[1].Value)))
            .Where(reference => LocalizedText.TryGet(UiText.Resources, reference.Key) is null && LocalizedText.TryGet(CoreText.Resources, reference.Key) is null)
            .Select(reference => $"{reference.File}: {reference.Key}")
            .ToList();

        missing.Should().BeEmpty();
    }

    [Fact]
    public void Every_reason_code_has_its_own_sentence_in_the_interface_as_in_the_manifest()
    {
        var codes = typeof(ReasonCodes).GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field is { IsLiteral: true } && field.FieldType == typeof(string))
            .Select(field => (string)field.GetRawConstantValue()!)
            .ToList();
        var unknown = ReasonCodes.Describe("no_such_reason");

        codes.Should().HaveCountGreaterThan(20);
        codes.Where(code => (UiText.ReasonDescription(code) == UiText.ReasonUnknown) != (ReasonCodes.Describe(code) == unknown))
            .Should().BeEmpty("the interface explains exactly the reasons the manifest explains");
    }

    [Theory]
    [InlineData(1, "One", "One")]
    [InlineData(2, "Other", "Few")]
    [InlineData(4, "Other", "Few")]
    [InlineData(5, "Other", "Many")]
    [InlineData(11, "Other", "Many")]
    [InlineData(12, "Other", "Many")]
    [InlineData(14, "Other", "Many")]
    [InlineData(21, "Other", "One")]
    [InlineData(22, "Other", "Few")]
    [InlineData(111, "Other", "Many")]
    [InlineData(0, "Other", "Many")]
    [InlineData(1001, "Other", "One")]
    public void Plural_forms_follow_the_rules_of_each_language(long count, string english, string russian)
    {
        LocalizedText.PluralForm(CultureInfo.GetCultureInfo(UiCulture.English), count).Should().Be(english);
        LocalizedText.PluralForm(Russian, count).Should().Be(russian);
    }

    internal static ResourceManager GetResources(string set)
    {
        return set == "Core" ? CoreText.Resources : UiText.Resources;
    }

    /// <summary>The texts of one language exactly as the resources of that language hold them (no fallback).</summary>
    internal static Dictionary<string, string> ReadSet(ResourceManager resources, CultureInfo culture)
    {
        var set = resources.GetResourceSet(culture, createIfNotExists: true, tryParents: false)
            ?? throw new InvalidOperationException($"No resources for '{culture.Name}' (is the satellite assembly built?).");
        return set.Cast<DictionaryEntry>()
            .Where(entry => entry.Value is string)
            .ToDictionary(entry => (string)entry.Key, entry => (string)entry.Value!, StringComparer.Ordinal);
    }

    private static HashSet<string> Placeholders(string text)
    {
        return PlaceholderPattern().Matches(text.Replace("{{", string.Empty, StringComparison.Ordinal)).Select(match => match.Groups[1].Value).ToHashSet();
    }

    [GeneratedRegex(@"\{(\d+)(?:[,:][^}]*)?\}")]
    private static partial Regex PlaceholderPattern();

    [GeneratedRegex(@"\bUiText\.(\w+)")]
    private static partial Regex UiTextReference();

    [GeneratedRegex(@"\{app:Loc (\w+)\}")]
    internal static partial Regex LocReference();
}

/// <summary>
/// No interface text is written into the code or the window markup: every text comes from the
/// resources, so it exists in both languages.
/// </summary>
public sealed partial class HardCodedTextTests
{
    /// <summary>Attributes that show text to the user or to a screen reader.</summary>
    private static readonly HashSet<string> TextAttributes =
    [
        "Text", "Content", "Header", "ToolTip", "Title", "AutomationProperties.Name", "AutomationProperties.HelpText", "InputGestureText"
    ];

    /// <summary>Texts the markup may hold as they are: the product name, the "Aa" of "Match case", key names.</summary>
    private static readonly HashSet<string> MarkupAllowed = ["Files Collector", "Aa"];

    /// <summary>
    /// Literals of the code that are not interface text, by what they are. Anything else that
    /// contains words must come from <see cref="UiText"/>.
    /// </summary>
    private static readonly HashSet<string> CodeAllowed =
    [
        // The product name.
        "Files Collector",
        // The report and its preview stay English whatever the interface language (decision 9).
        "Quick report", "<!-- files-collector-report-preview: 1 -->", "# Files Collector report preview", "## Report metadata",
        "preset: {}", "prefix_preset: {}", "root: {}", "<redacted>", "## File index", "Plan is not available.", "- [{}] {}{}",
        "- ... {} more item(s)", "No prefix",
        // A file kind in the history, named like the file (manifest.json).
        " | manifest",
        // The name of an attached property.
        "CommitOnEnter",
        // Stored values and file names.
        "light", "dark", "system", "LIGHT", "DARK", "preset", "{}.preset.json", "theme.txt",
        // Names of Windows (registry values, messages).
        "ImmersiveColorSet", "AppsUseLightTheme", "Colors."
    ];

    [Fact]
    public void The_window_markup_takes_every_text_from_the_resources()
    {
        var problems = new List<string>();
        foreach (var path in AppFiles.Xaml())
        {
            var document = XDocument.Load(path, LoadOptions.SetLineInfo);
            foreach (var element in document.Descendants())
            {
                foreach (var attribute in element.Attributes())
                {
                    var name = attribute.Name.LocalName;
                    var isText = TextAttributes.Contains(name) ||
                        (name == "Value" && element.Name.LocalName == "Setter" && TextAttributes.Contains((string?)element.Attribute("Property") ?? string.Empty));
                    if (isText && IsHardCoded(attribute.Value) && name != "InputGestureText")
                    {
                        problems.Add($"{Path.GetFileName(path)}({((System.Xml.IXmlLineInfo)attribute).LineNumber}): {name}=\"{attribute.Value}\"");
                    }
                }

                // Text written between tags (resources such as font families are not shown as text).
                if (!element.HasElements && element.Name.LocalName is not ("FontFamily" or "String" or "Color") && IsHardCoded(element.Value.Trim()))
                {
                    problems.Add($"{Path.GetFileName(path)}({((System.Xml.IXmlLineInfo)element).LineNumber}): <{element.Name.LocalName}>{element.Value.Trim()}<");
                }
            }
        }

        problems.Should().BeEmpty("the texts of the windows come from the resources ({app:Loc Key})");
    }

    [Fact]
    public void The_code_takes_every_interface_text_from_the_resources()
    {
        var problems = new List<string>();
        var checkedLiterals = 0;
        foreach (var path in SourceFiles.CSharp("FilesCollector.Presentation", "FilesCollector.App"))
        {
            foreach (var literal in CSharpLiterals.Find(File.ReadAllText(path)))
            {
                checkedLiterals++;
                if (LooksLikeText(literal.Text) && !IsTechnicalContext(literal.LineText) && !IsTechnicalValue(literal.Text) && !CodeAllowed.Contains(literal.Text))
                {
                    problems.Add($"{Path.GetFileName(path)}({literal.Line}): \"{literal.Text}\"");
                }
            }
        }

        checkedLiterals.Should().BeGreaterThan(100, "the scan must have read the code");
        problems.Should().BeEmpty("interface texts belong in UiStrings.resx and UiStrings.ru.resx");
    }

    [Fact]
    public void The_scan_finds_texts_inside_interpolations_and_skips_comments()
    {
        const string Source = """"
            // "Not a literal"
            var a = $"{Count(files, "file")} and {(x ? "yes" : @"no ""way""")}";
            var b = '"';
            /* "also not" */ var c = "Plain text.";
            var d = $$"""{{x}} raw""";
            """";

        var literals = CSharpLiterals.Find(Source).Select(literal => literal.Text).ToList();

        literals.Should().Contain(["{} and {}", "file", "yes", "no \"\"way\"\"", "Plain text."]);
        literals.Should().NotContain(text => text.Contains("Not a literal", StringComparison.Ordinal) || text.Contains("also not", StringComparison.Ordinal));
        literals.Should().Contain(text => text.Contains("raw", StringComparison.Ordinal));
    }

    private static bool IsHardCoded(string value)
    {
        return value.Length > 0 && !value.StartsWith('{') && Words().IsMatch(value) && !MarkupAllowed.Contains(value);
    }

    private static bool LooksLikeText(string text)
    {
        // Escapes (glyphs such as \uE8B7, \n) are no words.
        return Words().IsMatch(Escape().Replace(text, " "));
    }

    /// <summary>Lines whose literals are for developers or for Windows, not for the user.</summary>
    private static bool IsTechnicalContext(string line)
    {
        return TechnicalContext().IsMatch(line);
    }

    /// <summary>File patterns, extensions, paths and resource keys.</summary>
    private static bool IsTechnicalValue(string text)
    {
        return TechnicalValue().IsMatch(text);
    }

    [GeneratedRegex(@"[A-Za-zА-Яа-яЁё]{2}")]
    private static partial Regex Words();

    [GeneratedRegex(@"\\(u[0-9A-Fa-f]{4}|.)")]
    private static partial Regex Escape();

    [GeneratedRegex(@"\bLog(Trace|Debug|Information|Warning|Error|Critical)\(|\bthrow new\b|Exception\(|\[(DllImport|LibraryImport|ConstructorArgument|SuppressMessage|GeneratedRegex)\b|SetResourceReference\(|FindResource\(|new PropertyChangedEventArgs\(|RegisterAttached\(|DependencyProperty\.Register|Registry\.GetValue\(|Path\.(Combine|Join|ChangeExtension|GetExtension)\(|Enumerate(Files|Directories)\(|\.(EndsWith|StartsWith)\(|ResourceManager\(|SetAutomationId\(")]
    private static partial Regex TechnicalContext();

    [GeneratedRegex(@"^([.*][\w.*/-]*|[\w.-]+\.(xaml|json|txt|log|dll|md|zip|pdf)|[\w./-]+/[\w./-]+|[A-Z]\w*(Brush|Style)|[A-Z]\w*(\.[A-Z]\w*)+)$")]
    private static partial Regex TechnicalValue();
}

/// <summary>Finds the string literals of C# source, including those inside interpolation holes, skipping comments.</summary>
internal static class CSharpLiterals
{
    /// <param name="Text">The literal without quotes and prefixes; interpolation holes become <c>{}</c>.</param>
    public sealed record Literal(int Line, string Text, string LineText);

    public static IReadOnlyList<Literal> Find(string source)
    {
        var literals = new List<Literal>();
        Scan(source, 0, source.Length, literals, source);
        return literals;
    }

    private static void Scan(string source, int start, int end, List<Literal> literals, string whole)
    {
        var i = start;
        while (i < end)
        {
            var c = source[i];
            if (c == '/' && i + 1 < end && source[i + 1] == '/')
            {
                i = IndexOrEnd(source, '\n', i, end);
            }
            else if (c == '/' && i + 1 < end && source[i + 1] == '*')
            {
                var close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? end : close + 2;
            }
            else if (c == '\'')
            {
                i = SkipQuoted(source, i + 1, end, '\'');
            }
            else if (c is '"' or '$' or '@' && TryReadString(source, i, end, literals, whole, out var next))
            {
                i = next;
            }
            else
            {
                i++;
            }
        }
    }

    private static bool TryReadString(string source, int start, int end, List<Literal> literals, string whole, out int next)
    {
        var i = start;
        var dollars = 0;
        var verbatim = false;
        while (i < end && (source[i] == '$' || source[i] == '@'))
        {
            if (source[i] == '$')
            {
                dollars++;
            }
            else
            {
                verbatim = true;
            }

            i++;
        }

        if (i >= end || source[i] != '"' || (i > start && start > 0 && (char.IsLetterOrDigit(source[start - 1]) || source[start - 1] == '_')))
        {
            next = start + 1;
            return false;
        }

        var quotes = 0;
        while (i + quotes < end && source[i + quotes] == '"')
        {
            quotes++;
        }

        var text = new StringBuilder();
        if (quotes >= 3)
        {
            // A raw string literal: ends with the same number of quotes; its holes are kept as text.
            var delimiter = new string('"', quotes);
            var close = source.IndexOf(delimiter, i + quotes, StringComparison.Ordinal);
            var contentEnd = close < 0 ? end : close;
            Add(literals, whole, start, source[(i + quotes)..contentEnd]);
            next = close < 0 ? end : close + quotes;
            return true;
        }

        i++;
        while (i < end)
        {
            var c = source[i];
            if (dollars > 0 && c == '{')
            {
                if (i + 1 < end && source[i + 1] == '{')
                {
                    text.Append("{{");
                    i += 2;
                    continue;
                }

                var holeEnd = FindHoleEnd(source, i + 1, end);
                Scan(source, i + 1, holeEnd, literals, whole);
                text.Append("{}");
                i = holeEnd + 1;
                continue;
            }

            if (verbatim)
            {
                if (c == '"')
                {
                    if (i + 1 < end && source[i + 1] == '"')
                    {
                        text.Append("\"\"");
                        i += 2;
                        continue;
                    }

                    break;
                }
            }
            else if (c == '\\')
            {
                text.Append(source, i, Math.Min(2, end - i));
                i += 2;
                continue;
            }
            else if (c is '"' or '\n')
            {
                break;
            }

            text.Append(c);
            i++;
        }

        Add(literals, whole, start, text.ToString());
        next = i + 1;
        return true;
    }

    /// <summary>The closing brace of an interpolation hole, skipping nested braces, strings and characters.</summary>
    private static int FindHoleEnd(string source, int start, int end)
    {
        var depth = 0;
        var i = start;
        while (i < end)
        {
            var c = source[i];
            if (c == '"' || ((c == '$' || c == '@') && i + 1 < end && (source[i + 1] == '"' || source[i + 1] == '@' || source[i + 1] == '$')))
            {
                var ignored = new List<Literal>();
                if (TryReadString(source, i, end, ignored, source, out var next))
                {
                    i = next;
                    continue;
                }
            }

            if (c == '\'')
            {
                i = SkipQuoted(source, i + 1, end, '\'');
                continue;
            }

            if (c is '{' or '(' or '[')
            {
                depth++;
            }
            else if (c is ')' or ']')
            {
                depth--;
            }
            else if (c == '}')
            {
                if (depth == 0)
                {
                    return i;
                }

                depth--;
            }

            i++;
        }

        return end;
    }

    private static int SkipQuoted(string source, int start, int end, char quote)
    {
        var i = start;
        while (i < end && source[i] != quote && source[i] != '\n')
        {
            i += source[i] == '\\' ? 2 : 1;
        }

        return i + 1;
    }

    private static int IndexOrEnd(string source, char value, int start, int end)
    {
        var index = source.IndexOf(value, start);
        return index < 0 || index > end ? end : index;
    }

    private static void Add(List<Literal> literals, string whole, int start, string text)
    {
        var line = 1 + whole.AsSpan(0, start).Count('\n');
        var lineStart = whole.LastIndexOf('\n', Math.Max(0, start - 1)) + 1;
        var lineEnd = whole.IndexOf('\n', start);
        literals.Add(new Literal(line, text, whole[lineStart..(lineEnd < 0 ? whole.Length : lineEnd)].Trim()));
    }
}

/// <summary>The source folders of the solution (next to <c>FilesCollector.App</c>).</summary>
internal static class SourceFiles
{
    public static string Directory { get; } = Path.GetDirectoryName(AppFiles.Directory)!;

    public static string Find(string relativePath)
    {
        var path = Path.Combine(Directory, relativePath.Replace('/', Path.DirectorySeparatorChar));
        return File.Exists(path) ? path : throw new FileNotFoundException($"{relativePath} was not found.", path);
    }

    /// <summary>The C# files written by hand in <paramref name="projects"/> (no build output, no generated files).</summary>
    public static IEnumerable<string> CSharp(params string[] projects)
    {
        return projects
            .SelectMany(project => System.IO.Directory.EnumerateFiles(Path.Combine(Directory, project), "*.cs", SearchOption.AllDirectories))
            .Where(path =>
            {
                var relative = Path.GetRelativePath(Directory, path).Replace('\\', '/');
                return !relative.Contains("/bin/", StringComparison.Ordinal) && !relative.Contains("/obj/", StringComparison.Ordinal) &&
                    !relative.EndsWith(".Generated.cs", StringComparison.Ordinal);
            })
            .Order(StringComparer.Ordinal);
    }
}
