using System.Text.RegularExpressions;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// docs\TEST_TRACEABILITY.md: every audit item names at least one regression test, and every
/// named test exists, so the table cannot go stale when tests are renamed.
/// </summary>
public sealed partial class TraceabilityTests
{
    private const int AuditItems = 22;

    private static readonly string[] TestProjects = ["FilesCollector.Core.Tests", "FilesCollector.Presentation.Tests", "FilesCollector.UiTests"];

    [Fact]
    public void Every_audit_item_names_regression_tests_that_exist()
    {
        var table = File.ReadAllLines(Path.Combine(Path.GetDirectoryName(SourceFiles.Directory)!, "docs", "TEST_TRACEABILITY.md"));
        var rows = table
            .Select(line => AuditRow().Match(line))
            .Where(match => match.Success)
            .ToDictionary(match => int.Parse(match.Groups["item"].Value, System.Globalization.CultureInfo.InvariantCulture), match => match.Value);
        var tests = SourceFiles.CSharp(TestProjects)
            .SelectMany(path => TestMethods(File.ReadAllText(path)))
            .ToHashSet(StringComparer.Ordinal);

        rows.Keys.Should().BeEquivalentTo(Enumerable.Range(1, AuditItems), "every item of the audit has a row");
        var problems = new List<string>();
        foreach (var (item, row) in rows)
        {
            var named = TestReference().Matches(row).Select(match => match.Groups[1].Value).ToList();
            if (named.Count == 0)
            {
                problems.Add($"item {item}: no test");
            }

            problems.AddRange(named.Where(name => !tests.Contains(name)).Select(name => $"item {item}: {name} does not exist"));
        }

        tests.Should().HaveCountGreaterThan(500, "the scan must have found the tests");
        string.Join(Environment.NewLine, problems).Should().BeEmpty("every row of the table names existing tests");
    }

    /// <summary>"Class.Method" of every [Fact] and [Theory] in <paramref name="source"/>.</summary>
    private static IEnumerable<string> TestMethods(string source)
    {
        // Sample code inside the tests' strings declares classes and methods of its own.
        var code = WithoutStringsAndComments(source);
        foreach (Match method in TestMethod().Matches(code))
        {
            // The test class that encloses the method: the last one declared before it.
            if (TestClassName().Matches(code[..method.Index]).LastOrDefault() is { } owner)
            {
                yield return $"{owner.Groups[1].Value}.{method.Groups[1].Value}";
            }
        }
    }

    /// <summary><paramref name="source"/> with the text of every string, character and comment blanked out.</summary>
    private static string WithoutStringsAndComments(string source)
    {
        var code = source.ToCharArray();
        var i = 0;
        while (i < code.Length)
        {
            var start = i;
            if (Next(i, "//"))
            {
                i = End(source.IndexOf('\n', i));
            }
            else if (Next(i, "/*"))
            {
                var close = source.IndexOf("*/", i + 2, StringComparison.Ordinal);
                i = close < 0 ? code.Length : close + 2;
            }
            else if (source[i] == '\'')
            {
                i++;
                while (i < code.Length && source[i] != '\'' && source[i] != '\n')
                {
                    i += source[i] == '\\' ? 2 : 1;
                }

                i++;
            }
            else if (source[i] is '"' or '$' or '@' && StringStart(i) is { } quote)
            {
                var prefix = source[i..quote];
                var quotes = 0;
                while (quote + quotes < code.Length && source[quote + quotes] == '"')
                {
                    quotes++;
                }

                if (quotes >= 3)
                {
                    var close = source.IndexOf(new string('"', quotes), quote + quotes, StringComparison.Ordinal);
                    i = close < 0 ? code.Length : close + quotes;
                }
                else
                {
                    i = quote + 1;
                    var verbatim = prefix.Contains('@', StringComparison.Ordinal);
                    while (i < code.Length)
                    {
                        if (verbatim && source[i] == '"' && i + 1 < code.Length && source[i + 1] == '"')
                        {
                            i += 2;
                        }
                        else if (!verbatim && source[i] == '\\')
                        {
                            i += 2;
                        }
                        else if (source[i] == '"' || (!verbatim && source[i] == '\n'))
                        {
                            break;
                        }
                        else
                        {
                            i++;
                        }
                    }

                    i++;
                }
            }
            else
            {
                i++;
                continue;
            }

            for (var k = start; k < Math.Min(i, code.Length); k++)
            {
                if (code[k] != '\n')
                {
                    code[k] = ' ';
                }
            }
        }

        return new string(code);

        bool Next(int at, string text) => string.CompareOrdinal(source, at, text, 0, text.Length) == 0;
        int End(int index) => index < 0 ? code.Length : index;
        int? StringStart(int at)
        {
            var j = at;
            while (j < source.Length && (source[j] == '$' || source[j] == '@'))
            {
                j++;
            }

            var isWordBefore = at > 0 && (char.IsLetterOrDigit(source[at - 1]) || source[at - 1] == '_');
            return j < source.Length && source[j] == '"' && !isWordBefore ? j : null;
        }
    }

    [GeneratedRegex(@"^\|\s*(?<item>\d+)\s*\|.*\|\s*$")]
    private static partial Regex AuditRow();

    [GeneratedRegex(@"`([A-Z][A-Za-z0-9]*Tests\.[A-Za-z0-9_]+)`")]
    private static partial Regex TestReference();

    [GeneratedRegex(@"\bclass\s+([A-Za-z0-9_]*Tests)\b")]
    private static partial Regex TestClassName();

    [GeneratedRegex(@"\[(?:Fact|Theory)\b[\s\S]*?\bpublic\s+(?:async\s+Task|void)\s+([A-Za-z0-9_]+)\s*\(")]
    private static partial Regex TestMethod();
}
