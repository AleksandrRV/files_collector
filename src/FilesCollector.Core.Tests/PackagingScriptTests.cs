using System.Diagnostics;
using System.Text.Json;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// Audit items 12 and 13: the portable package (src\scripts\portable.proj) never takes build
/// output or IDE files into its source folder, and a release tag such as <c>v1.0.0</c> is a
/// valid version. The script itself is evaluated by MSBuild in a copy of the project layout.
/// </summary>
public sealed class PackagingScriptTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "package-" + Guid.NewGuid().ToString("N"));

    public PackagingScriptTests()
    {
        var script = Path.Combine(_root, "src", "scripts", "portable.proj");
        Directory.CreateDirectory(Path.GetDirectoryName(script)!);
        File.Copy(FindScript(), script);
        foreach (var file in new[]
        {
            "src/App/Program.cs", "src/App/App.csproj", "docs/guide.md",
            "src/App/bin/Release/App.dll", "src/App/obj/project.assets.json", "src/Tests/bin/Debug/Tests.dll",
            "src/.vs/state.bin", "src/App/App.csproj.user", "src/App/TestResults/run.trx"
        })
        {
            var path = Path.Combine(_root, file.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllText(path, "x");
        }
    }

    [Fact]
    public void Item12_the_package_takes_the_sources_without_build_output_or_ide_files()
    {
        var (exitCode, output) = Evaluate("1.2.3");

        exitCode.Should().Be(0, output);
        var files = SourceFiles(output);
        files.Should().Contain(["src/App/Program.cs", "src/App/App.csproj", "src/scripts/portable.proj"]);
        files.Should().NotContain(file => file.Contains("/bin/", StringComparison.Ordinal) || file.Contains("/obj/", StringComparison.Ordinal)
            || file.Contains("/.vs/", StringComparison.Ordinal) || file.Contains("/TestResults/", StringComparison.Ordinal) || file.EndsWith(".user", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("v1.0.0", "1.0.0")]
    [InlineData("V2.3.4-beta.1", "2.3.4-beta.1")]
    [InlineData("1.2.3", "1.2.3")]
    public void Item13_a_release_tag_with_v_is_a_valid_version(string tag, string version)
    {
        var (exitCode, output) = Evaluate(tag);

        exitCode.Should().Be(0, output);
        JsonDocument.Parse(output).RootElement.GetProperty("Properties").GetProperty("PackageVersionValue").GetString().Should().Be(version);
    }

    [Fact]
    public void A_version_that_is_not_a_version_stops_the_packaging()
    {
        var (exitCode, output) = Evaluate("latest");

        exitCode.Should().NotBe(0);
        output.Should().Contain("Invalid version 'latest'");
    }

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    private (int ExitCode, string Output) Evaluate(string version)
    {
        var start = new ProcessStartInfo("dotnet")
        {
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            WorkingDirectory = _root
        };
        foreach (var argument in new[]
        {
            "msbuild", Path.Combine(_root, "src", "scripts", "portable.proj"), "-nologo", "-nodeReuse:false",
            "-t:_ResolveVersion", $"-p:ReleaseVersion={version}", "-getProperty:PackageVersionValue", "-getItem:_PackageSourceFile"
        })
        {
            start.ArgumentList.Add(argument);
        }

        // A build node left running would keep the files of the temporary folder open.
        start.Environment["MSBUILDDISABLENODEREUSE"] = "1";
        using var process = Process.Start(start) ?? throw new InvalidOperationException("dotnet could not be started.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        process.WaitForExit(TimeBudget.Of(TimeSpan.FromMinutes(2))).Should().BeTrue("MSBuild evaluates the script in seconds");
        return (process.ExitCode, output.GetAwaiter().GetResult() + error.GetAwaiter().GetResult());
    }

    private List<string> SourceFiles(string output)
    {
        return JsonDocument.Parse(output).RootElement.GetProperty("Items").GetProperty("_PackageSourceFile").EnumerateArray()
            .Select(item => Path.GetRelativePath(_root, item.GetProperty("FullPath").GetString()!).Replace('\\', '/'))
            .ToList();
    }

    private static string FindScript()
    {
        // The test assembly lies in src\FilesCollector.Core.Tests\bin\<configuration>\<framework>.
        var start = Path.GetDirectoryName(typeof(PackagingScriptTests).Assembly.Location) ?? AppContext.BaseDirectory;
        for (var directory = new DirectoryInfo(start); directory is not null; directory = directory.Parent)
        {
            var candidate = Path.Combine(directory.FullName, "src", "scripts", "portable.proj");
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException("src/scripts/portable.proj was not found above the test folder.");
    }
}
