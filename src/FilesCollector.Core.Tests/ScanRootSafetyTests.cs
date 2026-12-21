using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>Risky scan roots: a whole drive, the home folder (and the folders above it), Downloads.</summary>
public sealed class ScanRootSafetyTests
{
    private static readonly string Workspace = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", "safety");
    private static readonly string Home = Path.Combine(Workspace, "Users", "Alex");
    private static readonly string Downloads = Path.Combine(Home, "Downloads");

    [Fact]
    public void A_drive_root_is_named_as_a_whole_drive()
    {
        var root = Path.GetPathRoot(Path.GetFullPath(Workspace))!;

        var warning = ScanRootSafety.Evaluate(root, Home, Downloads);

        warning!.Risk.Should().Be(ScanRootRisk.DriveRoot);
        warning.Message.Should().Contain("whole drive");
    }

    [Fact]
    public void The_home_folder_and_the_folders_above_it_are_named()
    {
        ScanRootSafety.Evaluate(Home, Home, Downloads)!.Message.Should().Contain("your user folder");
        ScanRootSafety.Evaluate(Home + Path.DirectorySeparatorChar, Home, Downloads)!.Risk.Should().Be(ScanRootRisk.UserProfile, "a trailing separator is the same folder");
        ScanRootSafety.Evaluate(Home.ToUpperInvariant(), Home, Downloads)!.Risk.Should().Be(ScanRootRisk.UserProfile, "paths compare ignoring case");
        var above = ScanRootSafety.Evaluate(Path.Combine(Workspace, "Users"), Home, Downloads);
        above!.Risk.Should().Be(ScanRootRisk.UserProfile);
        above.Message.Should().Contain("contains your user folder").And.Contain(Home);
    }

    [Fact]
    public void Downloads_is_named_and_a_folder_inside_it_is_not()
    {
        ScanRootSafety.Evaluate(Downloads, Home, Downloads)!.Risk.Should().Be(ScanRootRisk.Downloads);
        ScanRootSafety.Evaluate(Path.Combine(Downloads, "project-main"), Home, Downloads).Should().BeNull();
    }

    [Theory]
    [InlineData("source/repos/App")]
    [InlineData("Documents/Projects/Site")]
    [InlineData("Alex2")]
    public void Ordinary_project_folders_are_not_named(string relative)
    {
        var path = relative == "Alex2" ? Path.Combine(Workspace, "Users", "Alex2") : Path.Combine(Home, relative);

        ScanRootSafety.Evaluate(path, Home, Downloads).Should().BeNull();
    }

    [Fact]
    public void Unknown_folders_are_skipped_and_a_drive_root_is_still_named()
    {
        ScanRootSafety.Evaluate(Path.Combine(Home, "x"), null, null).Should().BeNull();
        ScanRootSafety.Evaluate(Home, string.Empty, string.Empty).Should().BeNull();
        ScanRootSafety.Evaluate(Path.GetPathRoot(Path.GetFullPath(Workspace))!, null, null)!.Risk.Should().Be(ScanRootRisk.DriveRoot);
        ScanRootSafety.Advice.Should().Contain("one project");
    }
}
