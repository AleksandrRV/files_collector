using FilesCollector.Infrastructure;
using Xunit;
using FluentAssertions;

namespace FilesCollector.Core.Tests;

public sealed class ScanRootProviderTests
{
    [Fact]
    public void Default_root_is_the_parent_of_the_application_directory()
    {
        var workspacePath = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
        var applicationDirectory = Path.Combine(workspacePath, "files-collector");
        var paths = new AppPaths(Path.Combine(applicationDirectory, "FilesCollector.exe"), Path.Combine(workspacePath, "local-data"));
        var provider = new ScanRootProvider(paths);

        var root = provider.GetDefaultRoot();

        root.Should().Be(workspacePath);
    }

    [Theory]
    [InlineData("files-collector")]
    [InlineData("files-collector/outputs")]
    [InlineData("files-collector/outputs/app-data/presets")]
    [InlineData("FILES-COLLECTOR/Outputs")]
    [InlineData("local-data/FilesCollector")]
    [InlineData("local-data/FilesCollector/cache")]
    public void Program_folders_and_their_subfolders_cannot_be_roots(string relativePath)
    {
        // Audit item 18: "files-collector\outputs" could be chosen and earlier reports collected.
        var (workspacePath, provider, _) = CreateNormalModeProvider();

        provider.IsProgramDirectory(Path.Combine(workspacePath, relativePath)).Should().BeTrue();
    }

    [Theory]
    [InlineData("")]
    [InlineData("project")]
    [InlineData("files-collector-old")]
    [InlineData("local-data")]
    [InlineData("local-data/FilesCollectorBackup")]
    public void Other_folders_can_be_roots(string relativePath)
    {
        var (workspacePath, provider, _) = CreateNormalModeProvider();

        provider.IsProgramDirectory(Path.Combine(workspacePath, relativePath)).Should().BeFalse();
    }

    [Fact]
    public void Program_folders_inside_the_root_are_excluded()
    {
        var (workspacePath, provider, paths) = CreateNormalModeProvider();

        provider.GetExcludedDirectories(workspacePath).Should().BeEquivalentTo([paths.ApplicationDirectory, paths.LocalDataDirectory]);
        provider.GetExcludedDirectories(Path.Combine(workspacePath, "local-data")).Should().Equal(paths.LocalDataDirectory);
        provider.GetExcludedDirectories(Path.Combine(workspacePath, "project")).Should().BeEmpty();
    }

    [Fact]
    public void In_the_portable_mode_the_program_folder_covers_the_data_folder()
    {
        var workspacePath = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
        var applicationDirectory = Path.Combine(workspacePath, "files-collector");
        Directory.CreateDirectory(applicationDirectory);
        File.WriteAllText(Path.Combine(applicationDirectory, "portable.mode"), string.Empty);
        try
        {
            var paths = new AppPaths(Path.Combine(applicationDirectory, "FilesCollector.exe"), Path.Combine(workspacePath, "local-data"));
            var provider = new ScanRootProvider(paths);

            paths.LocalDataDirectory.Should().StartWith(applicationDirectory);
            provider.GetExcludedDirectories(workspacePath).Should().Equal(applicationDirectory);
            provider.IsProgramDirectory(paths.LocalDataDirectory).Should().BeTrue();
        }
        finally
        {
            Directory.Delete(workspacePath, recursive: true);
        }
    }

    private static (string WorkspacePath, ScanRootProvider Provider, AppPaths Paths) CreateNormalModeProvider()
    {
        var workspacePath = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
        var applicationDirectory = Path.Combine(workspacePath, "files-collector");
        var paths = new AppPaths(Path.Combine(applicationDirectory, "FilesCollector.exe"), Path.Combine(workspacePath, "local-data"));
        return (workspacePath, new ScanRootProvider(paths), paths);
    }
}
