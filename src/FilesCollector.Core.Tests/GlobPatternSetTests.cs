using System.Text;
using System.Text.RegularExpressions;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The compiled patterns must decide exactly as the regular expressions used before
/// (kept here as <see cref="ReferenceIsMatch"/>), for any pattern and any path.
/// </summary>
public sealed class GlobPatternSetTests
{
    [Theory]
    [InlineData("***/", "a/")]
    [InlineData("***/x", "ab/x")]
    [InlineData("***/x", "a/b/x")]
    [InlineData("**/**/x", "x")]
    [InlineData("**/**/x", "a/b/c/x")]
    [InlineData("a**b", "ab")]
    [InlineData("a**b", "a/c/b")]
    [InlineData("a**/b", "a/b")]
    [InlineData("a**/b", "ab")]
    [InlineData("a**/b", "axy/q/b")]
    [InlineData("**", "anything/at/all")]
    [InlineData("**/", "a/b")]
    [InlineData("src/**", "src")]
    [InlineData("src/**", "src/")]
    [InlineData("src/**", "SRC/a/b.cs")]
    [InlineData("./src/*.cs", "src/a.cs")]
    [InlineData("\\src\\*.cs", "src/a.cs")]
    [InlineData(".", "a")]
    [InlineData("*.", "a.")]
    [InlineData("[ab].txt", "[ab].txt")]
    [InlineData("[ab].txt", "a.txt")]
    [InlineData("a+b(c)$^|{1}.txt", "A+B(C)$^|{1}.TXT")]
    [InlineData("my file.txt", "docs/My File.txt")]
    [InlineData("?", "/")]
    [InlineData("*", "a/b")]
    [InlineData("Größe.txt", "docs/GRÖSSE.txt")]
    [InlineData("größe.txt", "docs/GRÖßE.TXT")]
    [InlineData("файл*", "dir/ФАЙЛ.md")]
    [InlineData("*.md", "dir/файл.MD")]
    [InlineData("k*", "\u212Aelvin")]
    [InlineData("i*", "İstanbul")]
    [InlineData("I*", "ıd")]
    [InlineData("s*", "ſection")]
    [InlineData("src/*.cs", "src/Программа.cs")]
    [InlineData("**/отчёт/**", "docs/Отчёт/a.md")]
    [InlineData("*.cs", "docs/файл.cs")]
    [InlineData("*.cs", "a/b.cs\n")]
    public void Edge_cases_match_as_the_regular_expression(string pattern, string path)
    {
        GlobPatternSet.Create([pattern]).IsMatch(path).Should().Be(ReferenceIsMatch(path, [pattern]));
    }

    [Fact]
    public void Random_patterns_and_paths_match_as_the_regular_expression()
    {
        var random = new Random(20261217);
        string[] patternPieces = ["a", "b", "B", "/", "*", "**", "**/", "?", ".", "-", " ", "x", "ж", "/src", "\\"];
        string[] pathPieces = ["a", "b", "A", "B", "/", ".", "x", "src", "-", " ", "ж", "Ж", "s", "ſ", "k", "\u212A", "i", "İ", "ı", "\n"];
        var mismatches = new List<string>();
        for (var round = 0; round < 20_000; round++)
        {
            var pattern = Build(random, patternPieces, 1, 7);
            var path = Build(random, pathPieces, 1, 10);
            if (GlobPatternSet.Create([pattern]).IsMatch(path) != ReferenceIsMatch(path, [pattern]))
            {
                mismatches.Add($"'{pattern}' vs '{path}'");
            }
        }

        mismatches.Should().BeEmpty();
    }

    [Fact]
    public void A_set_matches_when_any_pattern_matches()
    {
        var set = GlobPatternSet.Create(["**/bin/**", "*.log", "", "  ", "docs/*.md"]);

        set.Count.Should().Be(3, "blank patterns are dropped");
        set.IsMatch("src/bin/a.dll").Should().BeTrue();
        set.IsMatch("deep/trace.LOG").Should().BeTrue();
        set.IsMatch("docs/readme.md").Should().BeTrue();
        set.IsMatch("docs/sub/readme.md").Should().BeFalse();
        set.IsMatch("src/binary.cs").Should().BeFalse();
    }

    [Fact]
    public void The_same_patterns_are_compiled_once()
    {
        var first = GlobPatternSet.Create(["*.cs", "src/**"]);
        var second = GlobPatternSet.Create(new List<string> { "*.cs", "src/**" });

        second.Should().BeSameAs(first);
        GlobPatternSet.Create([]).Should().BeSameAs(GlobPatternSet.Empty);
        GlobPatternSet.Empty.IsMatch("a.cs").Should().BeFalse();
    }

    [Fact]
    public void A_very_long_pattern_still_matches()
    {
        var pattern = string.Concat(Enumerable.Repeat("a?", 40)) + "*";
        var path = string.Concat(Enumerable.Repeat("ab", 40)) + "tail";

        GlobPatternSet.Create([pattern]).IsMatch(path).Should().BeTrue();
        GlobPatternSet.Create([pattern]).IsMatch("x" + path).Should().BeFalse();
    }

    private static string Build(Random random, string[] pieces, int minimum, int maximum)
    {
        var builder = new StringBuilder();
        var count = random.Next(minimum, maximum + 1);
        for (var index = 0; index < count; index++)
        {
            builder.Append(pieces[random.Next(pieces.Length)]);
        }

        return builder.ToString();
    }

    /// <summary>The matcher used up to step 7: one regular expression per pattern, path and file name.</summary>
    private static bool ReferenceIsMatch(string relativePath, IEnumerable<string> patterns)
    {
        var normalizedPath = RuleSet.NormalizeRelativePath(relativePath);
        var separatorIndex = normalizedPath.LastIndexOf('/');
        var fileName = separatorIndex >= 0 ? normalizedPath[(separatorIndex + 1)..] : normalizedPath;
        return patterns
            .Where(pattern => !string.IsNullOrWhiteSpace(pattern))
            .Any(pattern => MatchesValue(normalizedPath, pattern) || MatchesValue(fileName, pattern));
    }

    private static bool MatchesValue(string value, string pattern)
    {
        var normalizedPattern = RuleSet.NormalizeRelativePath(pattern);
        var escapedPattern = Regex.Escape(normalizedPattern);
        escapedPattern = escapedPattern.Replace("\\*\\*/", "(?:.*/)?", StringComparison.Ordinal);
        escapedPattern = escapedPattern.Replace("\\*\\*", ".*", StringComparison.Ordinal);
        escapedPattern = escapedPattern.Replace("\\*", "[^/]*", StringComparison.Ordinal);
        escapedPattern = escapedPattern.Replace("\\?", "[^/]", StringComparison.Ordinal);
        return Regex.IsMatch(value, "^" + escapedPattern + "$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
