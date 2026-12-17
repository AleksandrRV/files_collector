using FilesCollector.Core.FileSystem;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The shared path, file name and extension rules that replaced the copies kept by the
/// planner, the inventory, the scan root provider, the preset validators and the writer.
/// </summary>
public sealed class FileSystemHelpersTests
{
    private static readonly string Root = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "paths");

    [Fact]
    public void Paths_are_the_same_regardless_of_case_trailing_separator_and_dot_segments()
    {
        var project = Path.Combine(Root, "Project");

        FilePaths.AreSame(project, project.ToUpperInvariant()).Should().BeTrue();
        FilePaths.AreSame(project + Path.DirectorySeparatorChar, project).Should().BeTrue();
        FilePaths.AreSame(Path.Combine(Root, "Other", "..", "Project"), project).Should().BeTrue();
        FilePaths.AreSame(Path.Combine(Root, "Project2"), project).Should().BeFalse();
    }

    [Fact]
    public void Normalize_returns_the_full_path_without_a_trailing_separator()
    {
        var project = Path.Combine(Root, "Project");

        FilePaths.Normalize(project + Path.DirectorySeparatorChar).Should().Be(project);
        FilePaths.Normalize(Path.Combine(Root, ".", "Project")).Should().Be(project);
        var driveRoot = Path.GetPathRoot(Root)!;
        FilePaths.Normalize(driveRoot).Should().Be(driveRoot, "a drive root keeps its separator");
    }

    [Fact]
    public void A_sibling_with_a_common_prefix_is_not_inside_the_directory()
    {
        var directory = Path.Combine(Root, "a");

        FilePaths.IsSameOrInside(directory, directory).Should().BeTrue();
        FilePaths.IsSameOrInside(Path.Combine(directory, "b", "c.txt"), directory).Should().BeTrue();
        FilePaths.IsSameOrInside(Path.Combine(directory.ToUpperInvariant(), "b"), directory).Should().BeTrue();
        FilePaths.IsSameOrInside(Path.Combine(Root, "ab"), directory).Should().BeFalse();
        FilePaths.IsSameOrInside(Root, directory).Should().BeFalse();
        FilePaths.IsSameOrInside(directory, Path.GetPathRoot(Root)!).Should().BeTrue("everything is inside a drive root");
    }

    [Fact]
    public void The_comparer_matches_the_comparison()
    {
        var set = new HashSet<string>(FilePaths.Comparer) { @"C:\Data" };

        set.Should().Contain(@"c:\data");
        string.Equals("ABC", "abc", FilePaths.Comparison).Should().BeTrue();
    }

    [Theory]
    [InlineData("Program.cs", ".cs")]
    [InlineData("README.MD", ".md")]
    [InlineData("archive.tar.GZ", ".gz")]
    [InlineData("Makefile", FileExtensions.None)]
    [InlineData("src/Program.CS", ".cs")]
    public void Extension_of_a_file_name_is_lower_case_with_a_dot(string fileName, string expected)
    {
        FileExtensions.FromFileName(fileName).Should().Be(expected);
    }

    [Theory]
    [InlineData("PNG", ".png")]
    [InlineData(".png", ".png")]
    [InlineData(" .Png ", ".png")]
    [InlineData("[no extension]", FileExtensions.None)]
    [InlineData("[NO EXTENSION]", FileExtensions.None)]
    public void Typed_extensions_are_normalized(string typed, string expected)
    {
        FileExtensions.Normalize(typed).Should().Be(expected);
    }

    [Theory]
    [InlineData("Report", false)]
    [InlineData("My preset (2)", false)]
    [InlineData("a/b", true)]
    [InlineData("a\\b", true)]
    [InlineData("what?", true)]
    [InlineData("tab\there", true)]
    [InlineData("C:", true)]
    public void Invalid_file_name_characters_are_detected(string name, bool expected)
    {
        FileNames.ContainsInvalidCharacters(name).Should().Be(expected);
    }

    [Fact]
    public void Sanitize_replaces_invalid_characters_and_falls_back_when_nothing_is_left()
    {
        FileNames.Sanitize("  Work: draft/1  ", "preset").Should().Be("Work_ draft_1");
        FileNames.Sanitize("Work: draft", "Preset", replaceWhitespace: true).Should().Be("Work__draft");
        FileNames.Sanitize("   ", "preset").Should().Be("preset");
        FileNames.Sanitize(null, "preset").Should().Be("preset");
        FileNames.Sanitize("??", "preset").Should().Be("__");
    }

    [Fact]
    public void Sanitized_names_never_contain_invalid_characters()
    {
        var everyAsciiCharacter = new string(Enumerable.Range(0, 128).Select(code => (char)code).ToArray());

        FileNames.ContainsInvalidCharacters(FileNames.Sanitize(everyAsciiCharacter, "x")).Should().BeFalse();
    }
}
