using FilesCollector.Core.Reporting;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// "Copy to clipboard" (Ctrl+Shift+C) and "Copy content" in the history, on a test
/// clipboard that can be busy: the text, the optional file, the question before a large
/// copy, the size limit, retries and the notice.
/// </summary>
public sealed class ClipboardExportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_report_goes_to_the_clipboard_and_by_default_nowhere_else()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var export = host.ViewModel.Export;

        CopyToClipboard(host);

        host.Clipboard.Text.Should().StartWith(ReportFormat.Marker).And.Contain("class Program { }");
        OutputFiles(host).Should().BeEmpty("the file is saved only when the setting says so");
        export.LastOutputPath.Should().BeNull();
        host.ViewModel.History.Items.Should().BeEmpty();
        export.GenerationStatus.Should().MatchRegex(@"^Copied to the clipboard: 1 file, ~\d+ tokens\.$");
        host.ViewModel.Toast.IsVisible.Should().BeTrue();
        host.ViewModel.Toast.Text.Should().MatchRegex(@"^Copied: 1 file, ~\d+ tokens$");
        host.Clipboard.AttemptThreadIds.Should().OnlyContain(id => id == host.UiThreadId, "the clipboard belongs to the UI thread");
    }

    [Fact]
    public void The_copied_text_is_the_report_that_Create_report_writes()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var export = host.ViewModel.Export;
        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        var file = File.ReadAllText(export.LastOutputPath!);

        CopyToClipboard(host);

        WithoutTimestamp(host.Clipboard.Text!).Should().Be(WithoutTimestamp(file));
    }

    [Fact]
    public void With_the_setting_on_the_report_is_also_saved_and_shown_in_the_history()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Settings.SaveFileWhenCopying = true;
        viewModel.Settings.CreateManifest = true;

        CopyToClipboard(host);

        var reportPath = viewModel.Export.LastOutputPath;
        reportPath.Should().NotBeNull();
        host.Clipboard.Text.Should().Be(File.ReadAllText(reportPath!), "the clipboard gets exactly the saved file");
        OutputFiles(host).Select(Path.GetExtension).Should().BeEquivalentTo([".md", ".json"], "the manifest setting applies to the saved file");
        viewModel.History.Items.Should().ContainSingle().Which.FilePath.Should().Be(reportPath);
        viewModel.Export.GenerationStatus.Should().StartWith("Copied to the clipboard: 1 file").And.EndWith($"Saved: {Path.GetFileName(reportPath)} (with manifest).");
    }

    [Fact]
    public void A_busy_clipboard_is_tried_again_until_it_is_free()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.Clipboard.BusyAttempts = 3;

        CopyToClipboard(host);

        host.Clipboard.Attempts.Should().Be(4);
        host.Clipboard.AttemptThreadIds.Should().OnlyContain(id => id == host.UiThreadId, "the retries resume on the UI thread");
        host.Clipboard.Text.Should().StartWith(ReportFormat.Marker);
        host.ViewModel.Export.GenerationStatus.Should().StartWith("Copied to the clipboard");
    }

    [Fact]
    public void A_clipboard_that_stays_busy_is_reported_after_the_last_attempt()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.Clipboard.IsAvailable = false;
        var retries = host.GetService<ReportClipboard>().RetryDelays.Count;

        CopyToClipboard(host);

        host.Clipboard.Attempts.Should().Be(retries + 1);
        retries.Should().BeGreaterThanOrEqualTo(3);
        host.ViewModel.Export.GenerationStatus.Should().Be("Could not copy the report: the clipboard is in use by another program. Try again.");
        host.ViewModel.Toast.IsVisible.Should().BeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_large_report_is_copied_only_after_the_user_agrees(bool agree)
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.GetService<ReportClipboard>().ConfirmationTokens = 10;
        host.Dialogs.ConfirmAnswer = (_, _) => agree;

        CopyToClipboard(host);

        var question = host.Dialogs.Questions.Should().ContainSingle().Which;
        question.Title.Should().Be("Copy a large report");
        question.Message.Should().MatchRegex(@"The report is .+ \(~\d+ tokens, 1 file\)").And.Contain("Copy it to the clipboard anyway?");
        if (agree)
        {
            host.Clipboard.Text.Should().StartWith(ReportFormat.Marker);
        }
        else
        {
            host.Clipboard.Attempts.Should().Be(0);
            host.ViewModel.Export.GenerationStatus.Should().Be("Copying to the clipboard canceled.");
        }
    }

    [Fact]
    public void A_report_over_the_limit_is_not_copied()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.GetService<ReportClipboard>().MaxReportBytes = 100;

        CopyToClipboard(host);

        host.Clipboard.Attempts.Should().Be(0);
        host.ViewModel.Export.GenerationStatus.Should().Be("The report is larger than 100 B, too large for the clipboard. Use Create report instead.");
        OutputFiles(host).Should().BeEmpty();
        Directory.GetFiles(host.AppPaths.CacheDirectory, "report-body-*").Should().BeEmpty();
    }

    [Fact]
    public void A_report_over_the_limit_is_still_saved_when_the_file_was_asked_for()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.GetService<ReportClipboard>().MaxReportBytes = 100;
        host.ViewModel.Settings.SaveFileWhenCopying = true;

        CopyToClipboard(host);

        host.Clipboard.Attempts.Should().Be(0);
        var saved = OutputFiles(host).Should().ContainSingle().Which;
        host.ViewModel.Export.GenerationStatus.Should().Be($"The report is larger than 100 B, too large for the clipboard. Saved: {Path.GetFileName(saved)}.");
    }

    [Fact]
    public void Cancel_stops_copying_to_the_clipboard()
    {
        using var planner = new GatedPlanner();
        using var host = new ViewModelTestHost(_testDirectory, planner: planner);
        var export = host.ViewModel.Export;
        export.CancelCommand.CanExecute(null).Should().BeFalse();
        // A change whose plan is still being calculated: the copy waits for it.
        planner.Close();
        host.ViewModel.Filters.IncludeHidden = true;

        export.CopyReportToClipboardCommand.Execute(null);
        export.CancelCommand.CanExecute(null).Should().BeTrue();
        export.GenerateReportCommand.CanExecute(null).Should().BeFalse("one report at a time");
        export.CancelCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        planner.Open();

        export.GenerationStatus.Should().Be("Report generation canceled.");
        host.Clipboard.Text.Should().BeNull();
        export.CancelCommand.CanExecute(null).Should().BeFalse();
    }

    [Fact]
    public void The_history_copies_the_content_of_a_report_with_the_number_of_files()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !viewModel.Export.IsGeneratingReport);
        var item = viewModel.History.Items.Single();

        CopyContent(host, item);

        host.Clipboard.Text.Should().Be(File.ReadAllText(item.FilePath));
        viewModel.Toast.Text.Should().MatchRegex(@"^Copied: 1 file, ~\d+ tokens$");
        viewModel.StatusText.Should().StartWith($"Copied to the clipboard: {item.DisplayName} (1 file, ~");
    }

    [Fact]
    public void The_history_copies_a_Markdown_file_that_is_not_a_report_without_a_file_count()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        Directory.CreateDirectory(host.AppPaths.OutputsDirectory);
        var notes = Path.Combine(host.AppPaths.OutputsDirectory, "notes.md");
        File.WriteAllText(notes, "# My notes\n\nSomething to paste.\n");
        host.ViewModel.History.RefreshCommand.Execute(null);

        CopyContent(host, host.ViewModel.History.Items.Single());

        host.Clipboard.Text.Should().Be("# My notes\n\nSomething to paste.\n");
        host.ViewModel.Toast.Text.Should().MatchRegex(@"^Copied: ~\d+ tokens$");
    }

    [Fact]
    public void The_history_applies_the_same_limit_question_and_retries()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !viewModel.Export.IsGeneratingReport);
        var item = viewModel.History.Items.Single();
        var clipboard = host.GetService<ReportClipboard>();

        clipboard.ConfirmationTokens = 10;
        CopyContent(host, item);
        host.Dialogs.Questions.Should().ContainSingle().Which.Message.Should().Contain("1 file");
        host.Clipboard.Attempts.Should().Be(0, "the default answer is No");
        viewModel.StatusText.Should().Be("Copying to the clipboard canceled.");

        clipboard.ConfirmationTokens = ReportClipboard.DefaultConfirmationTokens;
        host.Clipboard.BusyAttempts = 2;
        CopyContent(host, item);
        host.Clipboard.Attempts.Should().Be(3);
        host.Clipboard.Text.Should().NotBeNull();

        clipboard.MaxReportBytes = 10;
        CopyContent(host, item);
        viewModel.StatusText.Should().StartWith("The report is larger than 10 B, too large for the clipboard");
        host.Clipboard.Attempts.Should().Be(3);
    }

    [Fact]
    public void Copying_a_deleted_report_from_the_history_drops_the_entry()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !viewModel.Export.IsGeneratingReport);
        var item = viewModel.History.Items.Single();
        File.Delete(item.FilePath);

        CopyContent(host, item);

        viewModel.History.Items.Should().BeEmpty();
        viewModel.StatusText.Should().Be($"The report no longer exists: {item.DisplayName}");
        host.Clipboard.Attempts.Should().Be(0);
    }

    [Fact]
    public void The_save_file_setting_is_off_by_default_and_remembered()
    {
        using (var host = new ViewModelTestHost(_testDirectory))
        {
            host.ViewModel.Settings.SaveFileWhenCopying.Should().BeFalse();
            host.ViewModel.Settings.SaveFileWhenCopying = true;
            host.ViewModel.Presets.IsDirty.Should().BeFalse();
            host.ViewModel.Shutdown();
        }

        using var restarted = new ViewModelTestHost(_testDirectory);
        restarted.ViewModel.Settings.SaveFileWhenCopying.Should().BeTrue();
        restarted.ViewModel.Settings.CreateManifest.Should().BeFalse("each setting is stored on its own");
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static void CopyToClipboard(ViewModelTestHost host)
    {
        var export = host.ViewModel.Export;
        export.CopyReportToClipboardCommand.CanExecute(null).Should().BeTrue();
        export.CopyReportToClipboardCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
    }

    private static void CopyContent(ViewModelTestHost host, ReportHistoryItem item)
    {
        var command = host.ViewModel.History.CopyReportContentCommand;
        command.Execute(item);
        host.RunPostedCallbacksUntil(() => !command.IsRunning);
    }

    private static string[] OutputFiles(ViewModelTestHost host)
    {
        return Directory.Exists(host.AppPaths.OutputsDirectory) ? Directory.GetFiles(host.AppPaths.OutputsDirectory) : [];
    }

    /// <summary>The report without its <c>created_at</c> line: two reports a second apart differ only there.</summary>
    private static string WithoutTimestamp(string report)
    {
        return string.Join('\n', report.Split('\n').Where(line => !line.StartsWith("created_at: ", StringComparison.Ordinal)));
    }
}
