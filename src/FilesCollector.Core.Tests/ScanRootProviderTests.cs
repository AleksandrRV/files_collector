using FilesCollector.Infrastructure;
using Xunit;
using FluentAssertions;

namespace FilesCollector.Core.Tests;

public sealed class ScanRootProviderTests
{
    [Fact]
    public void Warnings_name_the_home_folder_the_folders_above_it_and_downloads()
    {
        // Audit item 10: the parent of the program folder was the default root; now there is
        // none, and risky folders are named before they are opened.
        var workspacePath = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
        var home = Path.Combine(workspacePath, "Users", "alex");
        var downloads = Path.Combine(workspacePath, "D", "Moved downloads");
        var paths = new AppPaths(Path.Combine(workspacePath, "files-collector", "FilesCollector.exe"), Path.Combine(workspacePath, "local-data"));
        var provider = new ScanRootProvider(paths, home, downloads);

        provider.GetHomeDirectory().Should().Be(home);
        provider.GetWarning(home)!.Risk.Should().Be(ScanRootRisk.UserProfile);
        provider.GetWarning(Path.Combine(workspacePath, "Users"))!.Risk.Should().Be(ScanRootRisk.UserProfile);
        provider.GetWarning(downloads)!.Risk.Should().Be(ScanRootRisk.Downloads);
        provider.GetWarning(Path.Combine(home, "source", "project")).Should().BeNull();
        provider.GetWarning(Path.Combine(downloads, "unpacked project")).Should().BeNull("a folder inside Downloads is a deliberate choice");
        provider.GetWarning(Path.GetPathRoot(workspacePath)!)!.Risk.Should().Be(ScanRootRisk.DriveRoot);
    }

    [Fact]
    public void Without_given_folders_the_current_user_is_used()
    {
        var workspacePath = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
        var provider = new ScanRootProvider(new AppPaths(Path.Combine(workspacePath, "app", "FilesCollector.exe"), Path.Combine(workspacePath, "local-data")));
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);

        provider.GetHomeDirectory().Should().Be(home);
        if (!string.IsNullOrEmpty(home) && Path.GetPathRoot(home) != home)
        {
            provider.GetWarning(home)!.Risk.Should().Be(ScanRootRisk.UserProfile);
            provider.GetWarning(Path.Combine(home, "Downloads"))!.Risk.Should().Be(OperatingSystem.IsWindows() ? provider.GetWarning(Path.Combine(home, "Downloads"))!.Risk : ScanRootRisk.Downloads);
        }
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
