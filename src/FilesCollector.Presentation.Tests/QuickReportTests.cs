using System.IO.Compression;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;
using FilesCollector.Core.Tests;
using FilesCollector.Infrastructure.Settings;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The "Quick report" window: the lines checked as they are typed, the options, and the
/// report, clipboard copy and archive made through the main window's exports.
/// </summary>
public sealed class QuickReportTests : IDisposable
{
    private static readonly (string Path, string Content, bool IsHidden)[] ProjectFiles =
    [
        ("src/Program.cs", "class Program { }\n", false),
        ("src/Util/Strings.cs", "static class Strings { }\n", false),
        ("src/Util/.secret", "token\n", true),
        ("docs/guide.md", "# Guide\n", false),
        ("README.md", "# Demo\n", false)
    ];

    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Opening_shows_the_window_and_checks_every_line()
    {
        using var host = CreateHost();
        var requests = 0;
        host.ViewModel.QuickReportRequested += (_, _) => requests++;

        host.ViewModel.OpenQuickReportCommand.Execute(null);
        var quick = host.ViewModel.QuickReport;
        quick.IsOpen.Should().BeTrue();
        requests.Should().Be(1);
        quick.Summary.Should().Be("List the files and folders of the report, one per line.");

        TypeAndWait(host, "# the core\nsrc/Program.cs\n\nsrc\\Util\\\nmissing.txt\n../elsewhere.txt\nsrc/Program.cs");

        quick.Lines.Select(line => (line.LineNumber, line.Glyph, line.Path, line.Message)).Should().Equal(
            (2, "✓", "src/Program.cs", "file, 18 B"),
            (4, "✓", "src/Util", "folder, 1 file, 25 B (1 left out by the filters)"),
            (5, "✗", "missing.txt", "not found"),
            (6, "✗", "../elsewhere.txt", "outside the scan root"),
            (7, "!", "src/Program.cs", "repeats line 2"));
        quick.HasErrors.Should().BeTrue();
        quick.Summary.Should().Be("2 files, ~43 B, ~10 tokens. 2 lines need a correction.");
        quick.CreateReportCommand.CanExecute(null).Should().BeFalse("a wrong line must be corrected first");
        quick.CopyToClipboardCommand.CanExecute(null).Should().BeFalse();
        quick.ExportArchiveCommand.CanExecute(null).Should().BeFalse();
        quick.ExportPdfCommand.CanExecute(null).Should().BeFalse();
        var pdfButtonUpdates = 0;
        quick.ExportPdfCommand.CanExecuteChanged += (_, _) => pdfButtonUpdates++;

        TypeAndWait(host, "src/Program.cs\nsrc/Util/");

        pdfButtonUpdates.Should().BePositive("the PDF button becomes available once the lines are right");
        quick.ExportPdfCommand.CanExecute(null).Should().BeTrue();
        quick.HasErrors.Should().BeFalse();
        quick.Summary.Should().Be("2 files, ~43 B, ~10 tokens");
        quick.CreateReportCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public void The_lines_are_checked_after_a_pause_in_typing()
    {
        using var host = CreateHost();
        var quick = host.ViewModel.QuickReport;
        quick.Delay = QuickReportViewModel.DefaultDelay;
        host.ViewModel.OpenQuickReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);

        quick.Text = "README.md";

        quick.IsValidating.Should().BeTrue();
        host.RunPostedCallbacksFor(TimeSpan.FromMilliseconds(100));
        quick.Lines.Should().BeEmpty("the check waits until the typing stops");
        quick.IsValidating.Should().BeTrue();
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);
        quick.Lines.Should().ContainSingle().Which.Message.Should().Be("file, 7 B");
    }

    [Fact]
    public void The_report_holds_the_listed_files_only_and_is_named_after_the_quick_report()
    {
        using var host = CreateHost();
        Open(host, "README.md\nsrc/Util");

        Run(host, host.ViewModel.QuickReport.CreateReportCommand);

        var path = host.ViewModel.Export.LastOutputPath;
        Path.GetFileName(path).Should().EndWith("_Quick_report.md");
        var report = File.ReadAllText(path!);
        report.Should().Contain("README.md").And.Contain("src/Util/Strings.cs").And.Contain("static class Strings { }")
            .And.NotContain("src/Program.cs", "it is not listed")
            .And.NotContain("token", "the hidden file of the folder is left out by the filters")
            .And.Contain("preset: \"Quick report\"");
        host.ViewModel.Export.GenerationStatus.Should().StartWith("Report created: ");
        host.ViewModel.History.Items.Should().ContainSingle(item => item.FilePath == path);
    }

    [Fact]
    public void Without_the_filters_a_folder_gives_every_file_and_Signatures_mode_applies()
    {
        using var host = CreateHost();
        var quick = host.ViewModel.QuickReport;
        Open(host, "src/Util");

        quick.ApplyPresetFilters = false;
        quick.IsSignaturesMode = true;
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);

        quick.Mode.Should().Be(CollectionMode.Signatures);
        quick.IsFullMode.Should().BeFalse();
        quick.Lines.Should().ContainSingle().Which.Message.Should().Be("folder, 2 files, 31 B");
        var result = Wait(host, quick.GetUpToDateResultAsync(CancellationToken.None))!;
        result.Plan.Items.Select(item => (item.RelativePath, item.Mode)).Should().Equal(
            ("src/Util/.secret", CollectionMode.Signatures),
            ("src/Util/Strings.cs", CollectionMode.Signatures));
    }

    [Fact]
    public void An_export_right_after_typing_uses_the_new_lines()
    {
        using var host = CreateHost();
        var quick = host.ViewModel.QuickReport;
        Open(host, "README.md");
        quick.Delay = QuickReportViewModel.DefaultDelay;

        // The check of the new text still waits for the pause; the export does not use the old one.
        quick.Text = "docs/guide.md";
        Run(host, quick.CopyToClipboardCommand);

        host.Clipboard.Text.Should().Contain("# Guide").And.NotContain("# Demo");
        quick.Lines.Should().ContainSingle().Which.Path.Should().Be("docs/guide.md");
    }

    [Fact]
    public void An_export_after_a_check_that_finished_at_once_does_not_freeze_the_window()
    {
        // Found in step 23: a check that finished before the UI thread awaited it (a busy
        // computer) stayed recorded as running; the next export awaited it again and again,
        // without end, on the UI thread. Here every check finishes at once.
        using var host = CreateHost();
        var quick = host.ViewModel.QuickReport;
        quick.StartWork = (work, _) => Task.FromResult(work());
        Open(host, "docs/guide.md");

        Run(host, quick.CopyToClipboardCommand);

        host.Clipboard.Text.Should().Contain("# Guide");
        quick.Delay = TimeSpan.Zero;
        quick.Text = "src/Program.cs";
        Run(host, quick.CopyToClipboardCommand);
        host.Clipboard.Text.Should().Contain("class Program { }").And.NotContain("# Guide");
        quick.IsValidating.Should().BeFalse();
    }

    [Fact]
    public void The_report_goes_to_the_clipboard_and_the_files_into_an_archive()
    {
        using var host = CreateHost();
        Open(host, "docs/guide.md\nsrc/Program.cs");

        Run(host, host.ViewModel.QuickReport.CopyToClipboardCommand);

        host.Clipboard.Text.Should().Contain("# Guide").And.Contain("class Program { }");
        host.ViewModel.Export.GenerationStatus.Should().StartWith("Copied to the clipboard: 2 files");
        OutputFiles(host).Should().BeEmpty("the clipboard copy saves no file by default");

        Run(host, host.ViewModel.QuickReport.ExportArchiveCommand);

        using var archive = ZipFile.OpenRead(host.ViewModel.Export.LastOutputPath!);
        archive.Entries.Select(entry => entry.FullName).Should().BeEquivalentTo("project/docs/guide.md", "project/src/Program.cs");
        Path.GetFileName(host.ViewModel.Export.LastOutputPath).Should().EndWith("_Quick_report.zip");
    }

    [Fact]
    public void The_report_is_saved_as_a_pdf_of_the_listed_files_only()
    {
        using var host = CreateHost();
        Open(host, "docs/guide.md\nsrc/Util");

        Run(host, host.ViewModel.QuickReport.ExportPdfCommand);

        var path = host.ViewModel.Export.LastOutputPath!;
        Path.GetFileName(path).Should().EndWith("_Quick_report.pdf");
        OutputFiles(host).Should().Equal([path], "only the PDF is written, no Markdown file next to it");
        host.ViewModel.Export.GenerationStatus.Should().Be($"PDF created: {Path.GetFileName(path)} (1 page(s), 10 pt, 2 files).");
        var text = string.Join("\n", new PdfTestReader(File.ReadAllBytes(path)).ReadLines());
        text.Should().Contain("# Guide").And.Contain("static class Strings { }").And.Contain("Quick report");
        text.Should().NotContain("class Program").And.NotContain("# Demo").And.NotContain(".secret", "the hidden file of the folder is left out by the filters");
        var item = host.ViewModel.History.Items.Should().ContainSingle().Which;
        item.IsPdf.Should().BeTrue();
        item.FilePath.Should().Be(path);
    }

    [Fact]
    public void The_pdf_follows_the_page_limit_of_the_settings_and_leaves_nothing_when_the_text_does_not_fit()
    {
        using var host = CreateHost();
        host.ViewModel.Settings.PdfMaxPages = 1;
        host.ViewModel.Settings.PdfAllowColumns = false;
        Open(host, "src/Program.cs");
        File.WriteAllText(Path.Combine(host.ProjectRoot, "src", "Program.cs"), string.Concat(Enumerable.Repeat("// a line of code that is long enough to matter\n", 30_000)));

        Run(host, host.ViewModel.QuickReport.ExportPdfCommand);

        host.ViewModel.Export.GenerationStatus.Should().MatchRegex(@"^The report does not fit into 1 page\(s\) even at 1 pt \(it needs \d+\)\.");
        OutputFiles(host).Should().BeEmpty();
        host.ViewModel.QuickReport.ExportPdfCommand.CanExecute(null).Should().BeTrue("the window can try again after the setting is changed");
    }

    [Fact]
    public void The_prefix_follows_the_main_window_or_the_choice_of_the_window()
    {
        using var host = CreateHost();
        host.PrefixDialogs.PromptAnswer = _ => "Intro";
        host.ViewModel.PrefixPresets.NewCommand.Execute(null);
        host.ViewModel.PrefixPresets.Content = "Please review these files.";
        host.ViewModel.PrefixPresets.SaveCommand.Execute(null);
        var quick = host.ViewModel.QuickReport;
        Open(host, "README.md");

        quick.PrefixChoices.Select(choice => choice.Name).Should().Equal("Same as the main window (Intro)", "No prefix", "Intro");
        quick.SelectedPrefix!.Key.Should().Be(QuickReportState.SameAsMainWindowPrefix);
        Run(host, quick.CopyToClipboardCommand);
        host.Clipboard.Text.Should().Contain("Please review these files.");

        quick.SelectedPrefix = quick.PrefixChoices.Single(choice => choice.Key == QuickReportState.NoPrefix);
        Run(host, quick.CopyToClipboardCommand);
        host.Clipboard.Text.Should().NotContain("Please review these files.");

        // A prefix preset chosen in the window, while the main window has none.
        host.ViewModel.PrefixPresets.ClearSelectionCommand.Execute(null);
        quick.PrefixChoices[0].Name.Should().Be("Same as the main window (No prefix)");
        quick.SelectedPrefix.Key.Should().Be(QuickReportState.NoPrefix, "the choice stays when the list is updated");
        quick.SelectedPrefix = quick.PrefixChoices.Single(choice => choice.Name == "Intro");
        Run(host, quick.CopyToClipboardCommand);
        host.Clipboard.Text.Should().Contain("Please review these files.");
    }

    [Fact]
    public void The_list_and_the_options_are_kept_between_runs()
    {
        using (var host = CreateHost())
        {
            var quick = host.ViewModel.QuickReport;
            Open(host, "README.md\n# later: docs");
            quick.IsSignaturesMode = true;
            quick.ApplyPresetFilters = false;
            quick.SelectedPrefix = quick.PrefixChoices.Single(choice => choice.Key == QuickReportState.NoPrefix);

            quick.Close();

            quick.IsOpen.Should().BeFalse();
            new JsonAppSessionStore(host.AppPaths).LoadQuickReport().Should().Be(new QuickReportState
            {
                Text = "README.md\n# later: docs",
                Mode = CollectionMode.Signatures,
                ApplyPresetFilters = false,
                Prefix = QuickReportState.NoPrefix
            });
        }

        using (var host = CreateHost())
        {
            var quick = host.ViewModel.QuickReport;
            host.ViewModel.OpenQuickReportCommand.Execute(null);
            host.RunPostedCallbacksUntil(() => !quick.IsValidating);

            quick.Text.Should().Be("README.md\n# later: docs");
            quick.Mode.Should().Be(CollectionMode.Signatures);
            quick.ApplyPresetFilters.Should().BeFalse();
            quick.SelectedPrefix!.Key.Should().Be(QuickReportState.NoPrefix);
            quick.Lines.Should().ContainSingle();
        }
    }

    [Fact]
    public void Closing_the_application_with_the_window_open_keeps_the_list()
    {
        using var host = CreateHost();
        Open(host, "docs/guide.md");

        host.ViewModel.Shutdown();

        new JsonAppSessionStore(host.AppPaths).LoadQuickReport().Text.Should().Be("docs/guide.md");
    }

    [Fact]
    public void One_export_at_a_time_and_Cancel_stops_the_quick_report_too()
    {
        using var planner = new GatedPlanner();
        using var host = CreateHost(planner);
        var quick = host.ViewModel.QuickReport;
        Open(host, "README.md");
        quick.CreateReportCommand.CanExecute(null).Should().BeTrue();

        // The check of the lines waits at the gate: the export waits for it.
        planner.Close();
        quick.Text = "README.md\ndocs/guide.md";
        var changes = 0;
        quick.CopyToClipboardCommand.CanExecuteChanged += (_, _) => changes++;
        quick.CreateReportCommand.Execute(null);
        changes.Should().BeGreaterThan(0, "the other buttons of the window are disabled while an export runs");
        host.ViewModel.Export.IsGeneratingReport.Should().BeTrue();
        host.ViewModel.Export.GenerateReportCommand.CanExecute(null).Should().BeFalse("one export at a time");
        quick.CopyToClipboardCommand.CanExecute(null).Should().BeFalse();

        host.ViewModel.Export.CancelCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Export.IsGeneratingReport);
        planner.Open();

        host.ViewModel.Export.GenerationStatus.Should().Be("Report generation canceled.");
        OutputFiles(host).Should().BeEmpty();
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);
        quick.CreateReportCommand.CanExecute(null).Should().BeTrue();
    }

    [Fact]
    public void Closing_the_window_during_an_export_lets_the_export_finish()
    {
        // Closing cancels the check the export waits for: the export starts a new one.
        using var planner = new GatedPlanner(honorCancellation: true);
        using var host = CreateHost(planner);
        var quick = host.ViewModel.QuickReport;
        Open(host, "README.md");
        planner.Close();
        quick.Text = "docs/guide.md";
        quick.CopyToClipboardCommand.Execute(null);

        quick.Close();
        planner.Open();
        host.RunPostedCallbacksUntil(() => !host.ViewModel.Export.IsGeneratingReport);

        host.Clipboard.Text.Should().Contain("# Guide");
        quick.IsOpen.Should().BeFalse();
    }

    [Fact]
    public void Without_an_inventory_the_window_says_what_is_missing()
    {
        using var host = CreateHost();
        host.ViewModel.SetRoot(host.ApplicationDirectory);
        host.WaitForPlan();

        Open(host, "README.md");

        host.ViewModel.QuickReport.Summary.Should().Be("The inventory of the scan root is not ready yet.");
        host.ViewModel.QuickReport.Lines.Should().BeEmpty();
        host.ViewModel.QuickReport.CreateReportCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void The_lines_are_checked_again_when_the_preset_filters_change()
    {
        using var host = CreateHost();
        var quick = host.ViewModel.QuickReport;
        Open(host, "src/Util");
        quick.Lines.Single().Message.Should().Contain("1 left out by the filters");

        host.ViewModel.Filters.IncludeHidden = true;
        host.WaitForPlan();
        host.RunPostedCallbacksUntil(() => !quick.IsValidating);

        quick.Lines.Single().Message.Should().Be("folder, 2 files, 31 B");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private ViewModelTestHost CreateHost(GatedPlanner? planner = null)
    {
        var host = new ViewModelTestHost(_testDirectory, root =>
        {
            var entries = ProjectFiles.Select(file =>
            {
                var fullPath = Path.Combine(root, file.Path.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
                File.WriteAllText(fullPath, file.Content);
                return new FileInventoryEntry(fullPath, file.Path, Path.GetExtension(file.Path), file.Content.Length, file.IsHidden, false, true, null);
            }).ToList();
            return new ViewModelTestHost.StubInventoryStore(new FileInventorySnapshot
            {
                RootPath = root,
                Files = entries,
                ExtensionCounts = entries.GroupBy(entry => entry.Extension).ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase)
            });
        }, planner: planner);
        host.ViewModel.QuickReport.Delay = TimeSpan.Zero;
        return host;
    }

    private static string[] OutputFiles(ViewModelTestHost host)
    {
        return Directory.Exists(host.AppPaths.OutputsDirectory) ? Directory.GetFiles(host.AppPaths.OutputsDirectory) : [];
    }

    private static void Open(ViewModelTestHost host, string text)
    {
        host.ViewModel.OpenQuickReportCommand.Execute(null);
        TypeAndWait(host, text);
    }

    private static void TypeAndWait(ViewModelTestHost host, string text)
    {
        host.ViewModel.QuickReport.Text = text;
        host.RunPostedCallbacksUntil(() => !host.ViewModel.QuickReport.IsValidating);
    }

    private static void Run(ViewModelTestHost host, CommunityToolkit.Mvvm.Input.IAsyncRelayCommand command)
    {
        command.CanExecute(null).Should().BeTrue();
        command.Execute(null);
        host.RunPostedCallbacksUntil(() => !command.IsRunning);
    }

    private static T Wait<T>(ViewModelTestHost host, Task<T> task)
    {
        host.RunPostedCallbacksUntil(() => task.IsCompleted);
        return task.Result;
    }
}
