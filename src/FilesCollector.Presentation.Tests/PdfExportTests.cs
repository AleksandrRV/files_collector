using System.Text;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>"PDF" (Ctrl+Shift+P): the PDF in the outputs folder and the history, the page-limit setting, errors, cancel.</summary>
public sealed class PdfExportTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_pdf_is_created_in_the_outputs_folder_and_shown_in_the_history()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;

        ExportPdf(host);

        var pdfPath = viewModel.Export.LastOutputPath;
        pdfPath.Should().EndWith(".pdf");
        Directory.GetFiles(host.AppPaths.OutputsDirectory).Should().Equal(pdfPath);
        Encoding.ASCII.GetString(File.ReadAllBytes(pdfPath!), 0, 5).Should().Be("%PDF-");
        viewModel.Export.GenerationStatus.Should().Be($"PDF created: {Path.GetFileName(pdfPath)} (1 page(s), 10 pt, 1 file).");
        viewModel.Toast.Text.Should().Be("PDF created: 1 page(s), 10 pt");
        var item = viewModel.History.Items.Should().ContainSingle().Which;
        item.IsPdf.Should().BeTrue();
        item.IsMarkdown.Should().BeFalse();
        item.DisplayName.Should().Be(Path.GetFileName(pdfPath));
        item.Details.Should().EndWith("| PDF");
        viewModel.History.CopyReportContentCommand.CanExecute(item).Should().BeFalse("the text of a PDF is copied in a PDF viewer");
        viewModel.History.OpenReportCommand.Execute(item);
        host.Shell.Opened.Should().Equal(pdfPath);
    }

    [Fact]
    public void The_report_the_archive_and_the_pdf_of_one_moment_are_told_apart_in_the_history()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var export = host.ViewModel.Export;
        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        File.SetLastWriteTime(export.LastOutputPath!, DateTime.Now.AddMinutes(-1));

        ExportPdf(host);

        var items = host.ViewModel.History.Items;
        items.Select(item => (item.IsPdf, item.IsMarkdown)).Should().Equal((true, false), (false, true));
        host.ViewModel.History.CopyReportContentCommand.CanExecute(items[1]).Should().BeTrue();
    }

    [Fact]
    public void The_page_limit_of_the_settings_is_applied_and_reported_when_the_text_does_not_fit()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        File.WriteAllText(Path.Combine(host.ProjectRoot, "src", "Program.cs"), string.Concat(Enumerable.Repeat("// a line of code that is long enough to matter\n", 30_000)));
        host.ViewModel.Settings.PdfMaxPages = 1;
        host.ViewModel.Settings.PdfAllowColumns = false;

        ExportPdf(host);

        host.ViewModel.Export.GenerationStatus.Should().MatchRegex(@"^The report does not fit into 1 page\(s\) even at 1 pt \(it needs \d+\)\. Raise the page limit in Settings or collect fewer files\.$");
        OutputFiles(host).Should().BeEmpty("nothing is left behind when the text does not fit");

        host.ViewModel.Settings.PdfMaxPages = 200;
        ExportPdf(host);

        host.ViewModel.Export.GenerationStatus.Should().StartWith("PDF created: ").And.NotContain("columns");
        var settings = new FilesCollector.Infrastructure.Settings.JsonAppSessionStore(host.AppPaths).LoadSettings();
        settings.PdfMaxPages.Should().Be(200);
        settings.PdfAllowColumns.Should().BeFalse();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(SettingsViewModel.PdfMaxPagesLimit + 1)]
    public void A_page_limit_out_of_range_is_shown_as_an_error_and_not_saved(int value)
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var settings = host.ViewModel.Settings;
        settings.PdfMaxPages.Should().Be(50, "50 pages by default");

        settings.PdfMaxPages = value;

        settings.HasErrors.Should().BeTrue();
        settings.GetErrors(nameof(SettingsViewModel.PdfMaxPages)).Should().ContainSingle()
            .Which.ErrorMessage.Should().Be("Enter a whole number from 1 to 10000 (pages).");
        StoredPageLimit(host).Should().BeNull("an invalid value is not saved");

        settings.PdfMaxPages = 7;

        settings.HasErrors.Should().BeFalse();
        StoredPageLimit(host).Should().Be(7);
    }

    [Fact]
    public void Cancel_stops_the_pdf_and_leaves_nothing_behind()
    {
        using var planner = new GatedPlanner();
        using var host = new ViewModelTestHost(_testDirectory, planner: planner);
        var export = host.ViewModel.Export;
        planner.Close();
        host.ViewModel.Filters.IncludeHidden = true;

        export.ExportPdfCommand.Execute(null);
        export.ExportArchiveCommand.CanExecute(null).Should().BeFalse("one export at a time");
        export.ExportPdfCommand.CanExecute(null).Should().BeFalse();
        export.CancelCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        planner.Open();

        export.GenerationStatus.Should().Be("Report generation canceled.");
        OutputFiles(host).Should().BeEmpty();
        export.ExportPdfCommand.CanExecute(null).Should().BeTrue();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    /// <summary>The page limit as written in settings.json (null when none is written).</summary>
    private static int? StoredPageLimit(ViewModelTestHost host)
    {
        var path = Path.Combine(host.AppPaths.LocalDataDirectory, "settings.json");
        return File.Exists(path) ? (int?)System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(path))?["PdfMaxPages"] : null;
    }

    private static string[] OutputFiles(ViewModelTestHost host)
    {
        return Directory.Exists(host.AppPaths.OutputsDirectory) ? Directory.GetFiles(host.AppPaths.OutputsDirectory) : [];
    }

    private static void ExportPdf(ViewModelTestHost host)
    {
        var export = host.ViewModel.Export;
        export.ExportPdfCommand.CanExecute(null).Should().BeTrue();
        export.ExportPdfCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
    }
}
