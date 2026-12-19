using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Presets;
using FilesCollector.Infrastructure.Ignore;
using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;
using Xunit.Abstractions;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The automatic .gitignore rules against Git itself: which files of a repository are
/// visible (<c>git ls-files --others --exclude-standard</c>, with <c>core.ignorecase</c> as
/// on Windows). A fixed repository with nested .gitignore files, a .gitignore inside an
/// ignored folder, <c>info/exclude</c>, negations and case variants is compared with the
/// result Git 2.43 gave (Golden/gitignore-oracle.txt) and, where Git is installed, with Git
/// directly; random repositories are compared with Git directly.
/// </summary>
/// <remarks>
/// Regenerate the golden file with <c>FILES_COLLECTOR_UPDATE_GOLDEN=1</c> on a machine with Git.
/// </remarks>
public sealed class GitIgnoreGitComparisonTests : IDisposable
{
    private const string UpdateVariable = "FILES_COLLECTOR_UPDATE_GOLDEN";
    private const int RandomRepositories = 40;

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "gitcmp-" + Guid.NewGuid().ToString("N"));
    private readonly ITestOutputHelper _output;

    public GitIgnoreGitComparisonTests(ITestOutputHelper output)
    {
        _output = output;
    }

    [Fact]
    public void The_fixed_repository_matches_the_result_of_Git()
    {
        var repository = Path.Combine(_testDirectory, "repo");
        GitIgnoreFixture.Write(repository);
        var actual = DescribeVisible(repository);
        var goldenPath = GetGoldenSourcePath();

        if (Environment.GetEnvironmentVariable(UpdateVariable) == "1")
        {
            var fromGit = GitRunner.TryCreateRepository(repository, _testDirectory)
                ? DescribeVisibleByGit(repository)
                : throw new InvalidOperationException("Git is needed to regenerate the golden file.");
            File.WriteAllText(goldenPath, fromGit, new UTF8Encoding(false));
        }

        var expected = File.ReadAllText(goldenPath, Encoding.UTF8).Replace("\r\n", "\n");
        actual.Should().Be(expected);
    }

    [Fact]
    public void The_fixed_repository_matches_Git_when_Git_is_installed()
    {
        var repository = Path.Combine(_testDirectory, "repo");
        GitIgnoreFixture.Write(repository);
        if (!GitRunner.TryCreateRepository(repository, _testDirectory))
        {
            _output.WriteLine("Git is not installed: compared with the golden file only.");
            return;
        }

        DescribeVisible(repository).Should().Be(DescribeVisibleByGit(repository));
    }

    [Fact]
    public void Random_repositories_match_Git_when_Git_is_installed()
    {
        var differences = new List<string>();
        var compared = 0;
        var ignoredRoots = 0;
        for (var seed = 1; seed <= RandomRepositories; seed++)
        {
            var repository = Path.Combine(_testDirectory, $"random-{seed:D2}");
            var subfolder = GitIgnoreFixture.WriteRandom(repository, seed);
            if (!GitRunner.TryCreateRepository(repository, _testDirectory))
            {
                _output.WriteLine("Git is not installed: random repositories are not compared.");
                return;
            }

            foreach (var root in new[] { repository, Path.Combine(repository, subfolder) })
            {
                if (!Directory.Exists(root))
                {
                    continue;
                }

                var git = VisibleByGit(root);
                if (IsRootIgnoredByRepository(repository, root))
                {
                    // Git hides everything in a folder its repository ignores; a scan root
                    // chosen there shows its files on purpose (see GitIgnoreFilter).
                    git.Should().BeEmpty($"seed {seed}: Git shows nothing in an ignored folder");
                    ignoredRoots++;
                    continue;
                }

                compared++;
                var ours = Visible(root);
                var onlyOurs = ours.Except(git).ToArray();
                var onlyGit = git.Except(ours).ToArray();
                if (onlyOurs.Length + onlyGit.Length > 0)
                {
                    differences.Add($"seed {seed}, root {Path.GetRelativePath(repository, root)}: visible only here [{string.Join(", ", onlyOurs)}], only in Git [{string.Join(", ", onlyGit)}]");
                }
            }
        }

        _output.WriteLine($"{compared} roots compared with Git; {ignoredRoots} roots ignored by their repository left out.");
        compared.Should().BeGreaterThan(RandomRepositories);
        differences.Should().BeEmpty(string.Join(Environment.NewLine, differences));
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            foreach (var path in Directory.EnumerateFileSystemEntries(_testDirectory, "*", SearchOption.AllDirectories))
            {
                // Git makes its object files read-only.
                File.SetAttributes(path, File.GetAttributes(path) & ~FileAttributes.ReadOnly);
            }

            Directory.Delete(_testDirectory, true);
        }
    }

    /// <summary>Whether the rules of the repository ignore the folder <paramref name="root"/> itself.</summary>
    private static bool IsRootIgnoredByRepository(string repository, string root)
    {
        if (string.Equals(repository, root, StringComparison.Ordinal))
        {
            return false;
        }

        var filter = new GitIgnoreLoader(NullLogger<GitIgnoreLoader>.Instance)
            .Load(new GitIgnoreLoadRequest(repository, GitIgnoreMode.Auto, null, []), CancellationToken.None).Filter;
        return filter is not null && filter.IsIgnored(Path.GetRelativePath(repository, root).Replace('\\', '/'), isDirectory: true);
    }

    /// <summary>The visible files of the repository root and of its "src" folder as scan roots.</summary>
    private static string DescribeVisible(string repository)
    {
        return Describe(repository, Visible);
    }

    private static string DescribeVisibleByGit(string repository)
    {
        return Describe(repository, VisibleByGit);
    }

    private static string Describe(string repository, Func<string, IReadOnlyCollection<string>> visible)
    {
        var builder = new StringBuilder();
        foreach (var (title, root) in new[] { ("root", repository), ("src", Path.Combine(repository, "src")) })
        {
            builder.Append("[scan root: ").Append(title).Append("]\n");
            foreach (var path in visible(root).OrderBy(path => path, StringComparer.Ordinal))
            {
                builder.Append(path).Append('\n');
            }
        }

        return builder.ToString();
    }

    /// <summary>The files of the root our automatic rules leave visible.</summary>
    private static IReadOnlyCollection<string> Visible(string root)
    {
        var result = new GitIgnoreLoader(NullLogger<GitIgnoreLoader>.Instance)
            .Load(new GitIgnoreLoadRequest(root, GitIgnoreMode.Auto, null, []), CancellationToken.None);
        return GitIgnoreFixture.AllFiles(root)
            .Where(path => result.Filter is null || !result.Filter.IsIgnored(path, isDirectory: false))
            .ToHashSet(StringComparer.Ordinal);
    }

    private static IReadOnlyCollection<string> VisibleByGit(string root)
    {
        var output = GitRunner.Run(root, "-c", "core.quotepath=off", "ls-files", "--others", "--exclude-standard", "-z")
            ?? throw new InvalidOperationException("Git is not available.");
        return output.Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    private static string GetGoldenSourcePath([CallerFilePath] string sourceFilePath = "")
    {
        var sourcePath = Path.Combine(Path.GetDirectoryName(sourceFilePath) ?? string.Empty, "Golden", "gitignore-oracle.txt");
        return File.Exists(sourcePath) || Environment.GetEnvironmentVariable(UpdateVariable) == "1"
            ? sourcePath
            : Path.Combine(AppContext.BaseDirectory, "Golden", "gitignore-oracle.txt");
    }
}

/// <summary>Repositories for the comparison with Git.</summary>
internal static class GitIgnoreFixture
{
    /// <summary>A repository with every case Git treats specially.</summary>
    public static void Write(string repository)
    {
        Text(repository, ".gitignore", """
            # Root rules
            *.log
            !important.log
            build/
            /dist
            temp*
            docs/**/*.pdf
            **/cache/
            *.tmp
            !keep/*.tmp
            secret.txt
            Thumbs.db
            [Oo]bj/
            a?c.txt
            \#literal.txt
            !override.txt
            /src/vendor/**
            !/src/vendor/README.md
            """);
        Text(repository, "src/.gitignore", """
            /generated
            *.cs.bak
            !*.log
            nested-only/
            """);
        Text(repository, "src/lib/.gitignore", """
            !temp-keep.txt
            *.generated.cs
            """);
        // Inside an ignored folder: Git never reads it.
        Text(repository, "build/.gitignore", "!keep.txt\n");
        Text(repository, "docs/.gitignore", "!manual.pdf\n");
        Text(repository, ".git/info/exclude", """
            local-notes.md
            *.swp
            !important.swp
            override.txt
            """);

        foreach (var file in new[]
        {
            "README.md", "important.log", "debug.log", "UPPER.LOG", "build/out.dll", "build/keep.txt", "Build/out2.dll",
            "dist/app.js", "src/dist/app.js", "temp1.txt", "tempdir/a.txt", "docs/guide.md", "docs/manual.pdf",
            "docs/sub/manual.pdf", "docs/sub/other.pdf", "docs/IMG.PDF", "app/cache/x.bin", "cache.txt", "x.tmp",
            "keep/y.tmp", "keep/sub/z.tmp", "secret.txt", "src/secret.txt", "Thumbs.db", "obj/a.o", "Obj/b.o",
            "src/obj/c.o", "abc.txt", "aXc.txt", "abbc.txt", "#literal.txt", "src/generated/a.cs", "src/x/generated/b.cs",
            "generated/c.cs", "src/a.cs.bak", "src/trace.log", "src/lib/trace.log", "src/lib/temp-keep.txt",
            "src/lib/temp-other.txt", "src/lib/x.generated.cs", "src/lib/x.cs", "src/nested-only/a.txt", "nested-only/a.txt",
            "local-notes.md", "edit.swp", "important.swp", "override.txt", "src/override.txt", "src/vendor/README.md",
            "src/vendor/lib.c", "src/main.cs", "space name/file name.txt"
        })
        {
            Text(repository, file, file + "\n");
        }
    }

    private static readonly string[] Folders = ["a", "b", "c", "build", "src", "x y"];
    private static readonly string[] FileNames = ["a.txt", "b.log", "c", "d.tmp", "E.TXT", "f g.md"];
    private static readonly string[] Patterns =
    [
        "*.log", "!*.log", "*.txt", "!a.txt", "/a", "a/", "b/", "!b/", "build", "**/c", "a/**/b.log", "src/*",
        "!src/a.txt", "*", "!*/", "d.*", "[ab].txt", "?.log", "x y/", "!x y/a.txt", "/src/b/", "**/build/**",
        "c/", "!c", "e.txt", "!E.TXT", "*/b.log", "!/b", "**/a/**", "b/*.tmp"
    ];

    /// <summary>A random repository; returns a folder inside it to use as a second scan root.</summary>
    public static string WriteRandom(string repository, int seed)
    {
        var random = new Random(seed);
        var directories = new List<string> { string.Empty };
        for (var depth = 0; depth < 3; depth++)
        {
            foreach (var parent in directories.ToArray())
            {
                if (parent.Count(character => character == '/') + (parent.Length > 0 ? 1 : 0) != depth)
                {
                    continue;
                }

                foreach (var folder in Folders.Where(_ => random.NextDouble() < 0.35))
                {
                    directories.Add(parent.Length == 0 ? folder : $"{parent}/{folder}");
                }
            }
        }

        foreach (var directory in directories)
        {
            Directory.CreateDirectory(Path.Combine(repository, directory.Replace('/', Path.DirectorySeparatorChar)));
        }

        foreach (var directory in directories)
        {
            foreach (var file in FileNames.Where(_ => random.NextDouble() < 0.5))
            {
                var relativePath = directory.Length == 0 ? file : $"{directory}/{file}";
                // A file and a folder cannot share a name ("c").
                if (!Directory.Exists(Path.Combine(repository, relativePath.Replace('/', Path.DirectorySeparatorChar))))
                {
                    Text(repository, relativePath, "x\n");
                }
            }

            if (directory.Length == 0 || random.NextDouble() < 0.4)
            {
                var lines = Enumerable.Range(0, random.Next(1, 6)).Select(_ => Patterns[random.Next(Patterns.Length)]);
                Text(repository, directory.Length == 0 ? ".gitignore" : $"{directory}/.gitignore", string.Join("\n", lines) + "\n");
            }
        }

        Text(repository, ".git/info/exclude", Patterns[random.Next(Patterns.Length)] + "\n");
        return directories.Count > 1 ? directories[1] : "a";
    }

    /// <summary>Every file below the root except Git's metadata, relative with "/".</summary>
    public static IEnumerable<string> AllFiles(string root)
    {
        return Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0 })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .Where(path => !path.Split('/').Contains(".git", StringComparer.OrdinalIgnoreCase));
    }

    private static void Text(string repository, string relativePath, string content)
    {
        var path = Path.Combine(repository, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content.Replace("\r\n", "\n"), new UTF8Encoding(false));
    }
}

/// <summary>Runs Git with no user or system configuration, so the result does not depend on the machine.</summary>
internal static class GitRunner
{
    /// <summary>Makes <paramref name="repository"/> (with a prepared ".git/info/exclude") a Git repository; false without Git.</summary>
    public static bool TryCreateRepository(string repository, string scratchDirectory)
    {
        var exclude = Path.Combine(repository, ".git", "info", "exclude");
        var excludeContent = File.Exists(exclude) ? File.ReadAllText(exclude) : null;
        s_home = Path.Combine(scratchDirectory, "git-home");
        Directory.CreateDirectory(s_home);
        if (Run(repository, "init", "-q") is null)
        {
            return false;
        }

        Run(repository, "config", "core.ignorecase", "true");
        if (excludeContent is not null)
        {
            File.WriteAllText(exclude, excludeContent);
        }

        return true;
    }

    private static string? s_home;

    /// <summary>The standard output; null when Git is not installed.</summary>
    public static string? Run(string workingDirectory, params string[] arguments)
    {
        var start = new ProcessStartInfo("git")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = Encoding.UTF8
        };
        foreach (var argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }

        start.Environment["GIT_CONFIG_NOSYSTEM"] = "1";
        if (s_home is not null)
        {
            var emptyConfig = Path.Combine(s_home, ".gitconfig");
            if (!File.Exists(emptyConfig))
            {
                File.WriteAllText(emptyConfig, string.Empty);
            }

            start.Environment["GIT_CONFIG_GLOBAL"] = emptyConfig;
            start.Environment["HOME"] = s_home;
            start.Environment["XDG_CONFIG_HOME"] = s_home;
        }

        try
        {
            using var process = Process.Start(start)!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            return process.ExitCode == 0 ? output : throw new InvalidOperationException($"git {string.Join(' ', arguments)} failed: {error}");
        }
        catch (Win32Exception)
        {
            return null;
        }
    }
}
