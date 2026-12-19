using System.IO.Compression;
using FilesCollector.Core.Rules;
using FilesCollector.Presentation.Services;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>"ZIP archive" (Ctrl+E): the archive in the outputs folder and the history, the summary, skipped files, the setting.</summary>
public sealed class ArchiveExportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_archive_is_created_in_the_outputs_folder_and_shown_in_the_history()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;

        ExportArchive(host);

        var archivePath = viewModel.Export.LastOutputPath;
        archivePath.Should().EndWith(".zip");
        Directory.GetFiles(host.AppPaths.OutputsDirectory).Should().Equal(archivePath);
        using (var archive = ZipFile.OpenRead(archivePath!))
        {
            archive.Entries.Should().ContainSingle().Which.FullName.Should().Be("project/src/Program.cs");
        }

        viewModel.Export.GenerationStatus.Should().MatchRegex($@"^ZIP archive created: {Path.GetFileName(archivePath)!.Replace(".", "\\.")} \(1 file, \d+ B\)\.$");
        viewModel.Toast.Text.Should().MatchRegex(@"^ZIP archive created: 1 file, \d+ B$");
        var item = viewModel.History.Items.Should().ContainSingle().Which;
        item.IsArchive.Should().BeTrue();
        item.DisplayName.Should().Be(Path.GetFileName(archivePath));
        item.Details.Should().EndWith("| ZIP");
        viewModel.History.CopyReportContentCommand.CanExecute(item).Should().BeFalse("an archive has no text to copy");
        viewModel.History.OpenReportCommand.Execute(item);
        host.Shell.Opened.Should().Equal(archivePath);
    }

    [Fact]
    public void Reports_and_archives_are_listed_together_newest_first()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var export = host.ViewModel.Export;
        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        File.SetLastWriteTime(export.LastOutputPath!, DateTime.Now.AddMinutes(-1));

        ExportArchive(host);

        host.ViewModel.History.Items.Select(item => item.IsArchive).Should().Equal(true, false);
        host.ViewModel.History.CopyReportContentCommand.CanExecute(host.ViewModel.History.Items[1]).Should().BeTrue();
    }

    [Fact]
    public void Skipped_files_are_counted_in_the_status_and_listed_in_a_message()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        File.Delete(Path.Combine(host.ProjectRoot, "src", "Program.cs"));

        ExportArchive(host);

        host.ViewModel.Export.GenerationStatus.Should().EndWith("(0 files, 0 B); 1 file skipped.");
        var message = host.Dialogs.Messages.Should().ContainSingle().Which;
        message.Title.Should().Be("Some files were not archived");
        message.Severity.Should().Be(DialogSeverity.Warning);
        message.Message.Should().Contain("src/Program.cs — The file could not be read.");
    }

    [Fact]
    public void Only_a_limited_number_of_skipped_files_is_listed()
    {
        using var host = new ViewModelTestHost(_testDirectory, root => new ViewModelTestHost.StubInventoryStore(ManyFiles(root, 20)));
        foreach (var file in Directory.GetFiles(Path.Combine(host.ProjectRoot, "many")))
        {
            File.Delete(file);
        }

        ExportArchive(host);

        var message = host.Dialogs.Messages.Should().ContainSingle().Which.Message;
        message.Split(Environment.NewLine).Count(line => line.StartsWith("• ", StringComparison.Ordinal)).Should().Be(ExportViewModel.MaxSkippedFilesShown);
        message.Should().EndWith($"…and {20 - ExportViewModel.MaxSkippedFilesShown} more.");
    }

    [Fact]
    public void Nothing_is_archived_when_no_file_is_in_Full_or_Signatures_mode()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.ViewModel.Formats.DefaultMode = CollectionMode.Listed;
        host.WaitForPlan();

        ExportArchive(host);

        host.ViewModel.Export.GenerationStatus.Should().Be("Nothing to archive: no file is in Full or Signatures mode.");
        OutputFiles(host).Should().BeEmpty();
    }

    [Fact]
    public void With_the_setting_on_the_report_goes_into_the_archive()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Settings.IncludeReportInArchive.Should().BeFalse();
        viewModel.Settings.IncludeReportInArchive = true;

        ExportArchive(host);

        using var archive = ZipFile.OpenRead(viewModel.Export.LastOutputPath!);
        archive.Entries.Select(entry => entry.FullName).Should().HaveCount(2)
            .And.Contain("project/src/Program.cs")
            .And.Contain(name => name.EndsWith(".md", StringComparison.Ordinal) && !name.Contains('/'));
        viewModel.Export.GenerationStatus.Should().Contain("(1 file, ").And.Contain(", with the report).");
        Directory.GetFiles(host.AppPaths.OutputsDirectory).Should().ContainSingle("the report is inside the archive, not next to it");
        new FilesCollector.Infrastructure.Settings.JsonAppSessionStore(host.AppPaths).LoadSettings().IncludeReportInArchive.Should().BeTrue();
    }

    [Fact]
    public void Cancel_stops_the_archive_and_leaves_nothing_behind()
    {
        using var planner = new GatedPlanner();
        using var host = new ViewModelTestHost(_testDirectory, planner: planner);
        var export = host.ViewModel.Export;
        // A change whose plan is still being calculated: the export waits for it.
        planner.Close();
        host.ViewModel.Filters.IncludeHidden = true;

        export.ExportArchiveCommand.Execute(null);
        export.CopyReportToClipboardCommand.CanExecute(null).Should().BeFalse("one export at a time");
        export.CancelCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        planner.Open();

        export.GenerationStatus.Should().Be("Report generation canceled.");
        OutputFiles(host).Should().BeEmpty();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static string[] OutputFiles(ViewModelTestHost host)
    {
        return Directory.Exists(host.AppPaths.OutputsDirectory) ? Directory.GetFiles(host.AppPaths.OutputsDirectory) : [];
    }

    private static void ExportArchive(ViewModelTestHost host)
    {
        var export = host.ViewModel.Export;
        export.ExportArchiveCommand.CanExecute(null).Should().BeTrue();
        export.ExportArchiveCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
    }

    private static FilesCollector.Core.Inventory.FileInventorySnapshot ManyFiles(string root, int count)
    {
        var directory = Path.Combine(root, "many");
        Directory.CreateDirectory(directory);
        var files = Enumerable.Range(0, count).Select(index =>
        {
            var path = Path.Combine(directory, $"f{index:D2}.cs");
            File.WriteAllText(path, "class C { }\n");
            return new FilesCollector.Core.Inventory.FileInventoryEntry(path, $"many/f{index:D2}.cs", ".cs", 12, false, false, true, null);
        }).ToList();
        return new FilesCollector.Core.Inventory.FileInventorySnapshot
        {
            RootPath = root,
            Files = files,
            ExtensionCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [".cs"] = count }
        };
    }
}
