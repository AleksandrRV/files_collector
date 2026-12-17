using FilesCollector.Core.Rules;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The indexed <see cref="RuleSet.Resolve"/> must decide exactly as the scan over all rules
/// used before (kept here as <see cref="ReferenceResolve"/>).
/// </summary>
public sealed class RuleIndexEquivalenceTests
{
    private static readonly string[] Segments = ["src", "Src", "lib", "a", "b", "B", "deep", "x.cs", "y.txt"];

    [Fact]
    public void Random_rules_resolve_as_the_scan_over_all_rules()
    {
        var random = new Random(8);
        var mismatches = new List<string>();
        for (var round = 0; round < 300; round++)
        {
            var rules = new RuleSet();
            for (var count = random.Next(0, 12); count > 0; count--)
            {
                rules.SetRule(RandomPath(random, allowRoot: true), random.Next(2) == 0 ? PathRuleKind.File : PathRuleKind.Directory, (CollectionMode)random.Next(4));
            }

            if (random.Next(3) == 0 && rules.Rules.Count > 0)
            {
                var removed = rules.Rules[random.Next(rules.Rules.Count)];
                rules.RemoveRule(removed.RelativePath.ToUpperInvariant(), removed.Kind);
            }

            for (var query = 0; query < 40; query++)
            {
                var path = RandomPath(random, allowRoot: true);
                var kind = random.Next(2) == 0 ? PathRuleKind.File : PathRuleKind.Directory;
                var expected = ReferenceResolve(rules.Rules, path, kind, CollectionMode.Signatures);
                var actual = rules.Resolve(path, kind, defaultMode: CollectionMode.Signatures);
                if (actual != expected)
                {
                    mismatches.Add($"{kind} '{path}': {actual} instead of {expected}");
                }
            }
        }

        mismatches.Should().BeEmpty();
    }

    [Fact]
    public void Changes_after_a_lookup_are_seen_by_the_next_lookup()
    {
        var rules = new RuleSet();
        rules.Resolve("src/a.cs", PathRuleKind.File).Source.Should().Be(RuleSource.Global);

        rules.SetRule("src", PathRuleKind.Directory, CollectionMode.Listed);
        rules.Resolve("src/a.cs", PathRuleKind.File).Mode.Should().Be(CollectionMode.Listed);

        rules.SetRule("src/a.cs", PathRuleKind.File, CollectionMode.Excluded);
        rules.Resolve("src/a.cs", PathRuleKind.File).Source.Should().Be(RuleSource.Local);

        rules.RemoveDescendantRules("src");
        rules.Resolve("src/a.cs", PathRuleKind.File).Source.Should().Be(RuleSource.Inherited);

        rules.RemoveRule("SRC", PathRuleKind.Directory);
        rules.Resolve("src/a.cs", PathRuleKind.File).Source.Should().Be(RuleSource.Global);

        rules.LoadRules([new PathRule("", PathRuleKind.Directory, CollectionMode.Signatures)]);
        rules.Resolve("src/a.cs", PathRuleKind.File).Mode.Should().Be(CollectionMode.Signatures);

        rules.Clear();
        rules.Resolve("src/a.cs", PathRuleKind.File).Source.Should().Be(RuleSource.Global);
    }

    [Fact]
    public void A_clone_is_independent()
    {
        var rules = new RuleSet();
        rules.SetRule("src", PathRuleKind.Directory, CollectionMode.Listed);

        var copy = rules.Clone();
        rules.SetRule("src", PathRuleKind.Directory, CollectionMode.Excluded);
        copy.SetRule("lib", PathRuleKind.Directory, CollectionMode.Full);

        copy.Resolve("src/a.cs", PathRuleKind.File).Mode.Should().Be(CollectionMode.Listed);
        rules.Rules.Should().ContainSingle();
        copy.Rules.Should().HaveCount(2);
    }

    private static string RandomPath(Random random, bool allowRoot)
    {
        var depth = random.Next(allowRoot ? 0 : 1, 5);
        return string.Join(random.Next(5) == 0 ? "\\" : "/", Enumerable.Range(0, depth).Select(_ => Segments[random.Next(Segments.Length)]));
    }

    /// <summary>The resolution used up to step 7: a scan over every rule.</summary>
    private static RuleResolution ReferenceResolve(IReadOnlyList<PathRule> rules, string relativePath, PathRuleKind kind, CollectionMode defaultMode)
    {
        var normalizedPath = RuleSet.NormalizeRelativePath(relativePath);
        var localRule = rules.LastOrDefault(rule =>
            rule.Kind == kind &&
            string.Equals(rule.RelativePath, normalizedPath, StringComparison.OrdinalIgnoreCase));
        if (localRule is not null)
        {
            return new RuleResolution(localRule.Mode, RuleSource.Local, localRule);
        }

        var inheritedRule = rules
            .Select((rule, position) => (Rule: rule, Position: position))
            .Where(pair => pair.Rule.Kind == PathRuleKind.Directory && IsSameOrDescendant(normalizedPath, pair.Rule.RelativePath))
            .OrderByDescending(pair => pair.Rule.RelativePath.Length)
            .ThenByDescending(pair => pair.Position)
            .Select(pair => pair.Rule)
            .FirstOrDefault();
        return inheritedRule is not null
            ? new RuleResolution(inheritedRule.Mode, RuleSource.Inherited, inheritedRule)
            : new RuleResolution(defaultMode, RuleSource.Global, null);
    }

    private static bool IsSameOrDescendant(string candidatePath, string directoryPath)
    {
        return string.IsNullOrEmpty(directoryPath) ||
            string.Equals(candidatePath, directoryPath, StringComparison.OrdinalIgnoreCase) ||
            candidatePath.StartsWith(directoryPath + "/", StringComparison.OrdinalIgnoreCase);
    }
}
