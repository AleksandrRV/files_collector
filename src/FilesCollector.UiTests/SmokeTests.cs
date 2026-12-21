using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using FlaUI.Core.AutomationElements;
using FlaUI.Core.Input;
using FlaUI.Core.WindowsAPI;
using FluentAssertions;
using Xunit;

// One desktop, one mouse and one keyboard: the UI tests run one after another.
[assembly: CollectionBehavior(DisableTestParallelization = true)]

namespace FilesCollector.UiTests;

/// <summary>
/// The scenario of the plan, step 25: open the test folder, search, set a rule, create the
/// report, copy it to the clipboard, export a ZIP archive and a PDF, make a quick report — in
/// the real windows, as a user does. The screenshots of the documentation are made on the way.
/// </summary>
public sealed partial class SmokeTests
{
    [Fact]
    public void The_main_window_opens_the_folder_searches_sets_a_rule_and_exports_a_report_the_clipboard_a_zip_and_a_pdf()
    {
        using var session = AppSession.Start();
        session.Run(nameof(The_main_window_opens_the_folder_searches_sets_a_rule_and_exports_a_report_the_clipboard_a_zip_and_a_pdf), () =>
        {
            session.WaitUntilReady();
            AppSession.WaitUntil(
                () => AppSession.Texts(session.Find(AutomationIds.FileTree)).Any(text => text.EndsWith(SampleProject.FolderName, StringComparison.Ordinal)),
                "the tree shows the folder");
            AppSession.Brightness(session.MainWindow).Should().BeGreaterThan(0.6, "the window is in the light theme");
            session.Screenshot("01-main-window");

            // Search: the list replaces the tree.
            session.SelectTab(AutomationIds.FileTreeTab);
            session.Find(AutomationIds.SearchBox).AsTextBox()!.Text = "Order";
            var grid = session.Find(AutomationIds.SearchResultsGrid).AsGrid()!;
            AppSession.WaitUntil(() => grid.Rows.Length >= 3, "the search lists Order.cs, OrdersController.cs and orders.ts");
            session.Screenshot("02-search");

            // A rule from the list: OrdersController.cs is excluded.
            var controller = grid.Rows.Single(row => AppSession.Texts(row).Any(text => text.Contains("OrdersController.cs", StringComparison.Ordinal)));
            controller.Select();
            session.Press(AutomationIds.SearchRuleExcluded);
            AppSession.WaitUntil(() => AppSession.Texts(controller).Contains("Excluded"), "the row shows the new mode");
            session.Screenshot("03-rule");

            // The report file follows the rule.
            var report = File.ReadAllText(session.Export(session.MainWindow, AutomationIds.CreateReportButton, ".md"));
            report.Should().StartWith("<!-- files-collector-report: 1 -->")
                .And.Contain(SampleProject.OrderLine)
                .And.Contain(SampleProject.ProgramLine)
                .And.NotContain(SampleProject.ControllerLine, "the file was excluded from the list")
                .And.NotContain("MZ build output", "the .gitignore hides the build output");

            // The clipboard gets the same report.
            session.Press(AutomationIds.CopyToClipboardButton);
            AppSession.WaitUntil(() => NativeMethods.ReadClipboardText()?.Contains(SampleProject.OrderLine, StringComparison.Ordinal) == true, "the report is on the clipboard");
            NativeMethods.ReadClipboardText().Should().StartWith("<!-- files-collector-report: 1 -->").And.NotContain(SampleProject.ControllerLine);

            // The ZIP archive holds the original files of the report.
            var zip = session.Export(session.MainWindow, AutomationIds.ZipArchiveButton, ".zip");
            using (var archive = ZipFile.OpenRead(zip))
            {
                var entries = archive.Entries.Select(entry => entry.FullName).ToList();
                entries.Should().Contain($"{SampleProject.FolderName}/src/Shop.Core/Order.cs")
                    .And.Contain($"{SampleProject.FolderName}/README.md")
                    .And.NotContain(entry => entry.EndsWith("OrdersController.cs", StringComparison.Ordinal));
            }

            // The PDF is a PDF.
            var pdf = session.Export(session.MainWindow, AutomationIds.PdfButton, ".pdf");
            Encoding.ASCII.GetString(File.ReadAllBytes(pdf), 0, 5).Should().Be("%PDF-");

            // The history lists the three files (the clipboard copy saves none by default).
            session.SelectTab(AutomationIds.HistoryTab);
            var history = session.Find(AutomationIds.HistoryGrid).AsGrid()!;
            AppSession.WaitUntil(() => history.Rows.Length == 3, "the history shows the report, the archive and the PDF");
            session.Screenshot("04-history");
        });
    }

    [Fact]
    public void The_quick_report_window_checks_every_line_and_saves_a_report_and_a_pdf_of_the_listed_files()
    {
        using var session = AppSession.Start();
        session.Run(nameof(The_quick_report_window_checks_every_line_and_saves_a_report_and_a_pdf_of_the_listed_files), () =>
        {
            session.WaitUntilReady();

            // Ctrl+R in the main window opens the window.
            session.MainWindow.SetForeground();
            Keyboard.TypeSimultaneously(VirtualKeyShort.CONTROL, VirtualKeyShort.KEY_R);
            var quick = session.WaitForWindow(AutomationIds.QuickReportWindow);

            var lines = AppSession.Find(quick, AutomationIds.QuickReportText).AsTextBox()!;
            lines.Text = "src/Shop.Core\r\nREADME.md\r\nmissing.txt";
            var check = AppSession.Find(quick, AutomationIds.QuickReportLines);
            AppSession.WaitUntil(() => AppSession.Texts(check).Any(text => text.Contains("not found", StringComparison.Ordinal)), "the wrong line is marked");
            AppSession.Find(quick, AutomationIds.QuickCreateReportButton).IsEnabled.Should().BeFalse("a wrong line must be corrected first");
            AppSession.Find(quick, AutomationIds.QuickPdfButton).IsEnabled.Should().BeFalse();
            session.Screenshot(quick, "05-quick-report-check");

            lines.Text = "src/Shop.Core\r\nREADME.md";
            var summary = AppSession.Find(quick, AutomationIds.QuickReportSummary);
            AppSession.WaitUntil(() => summary.Name.StartsWith("3 files", StringComparison.Ordinal), "the summary counts Order.cs, Pricing.cs and README.md");

            var reportPath = session.Export(quick, AutomationIds.QuickCreateReportButton, ".md");
            Path.GetFileName(reportPath).Should().EndWith("_Quick_report.md");
            File.ReadAllText(reportPath).Should().Contain(SampleProject.OrderLine).And.Contain(SampleProject.ReadmeLine).And.NotContain(SampleProject.ProgramLine);

            var pdfPath = session.Export(quick, AutomationIds.QuickPdfButton, ".pdf");
            Path.GetFileName(pdfPath).Should().EndWith("_Quick_report.pdf");
            Encoding.ASCII.GetString(File.ReadAllBytes(pdfPath), 0, 5).Should().Be("%PDF-");
            session.Screenshot(quick, "06-quick-report");

            // Esc closes the window; the list is kept for next time.
            quick.SetForeground();
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            AppSession.WaitUntil(() => session.FindWindow(AutomationIds.QuickReportWindow) is null, "the window is closed");
        });
    }

    [Fact]
    public void The_russian_interface_and_the_dark_theme_are_shown_switch_back_to_english_and_the_report_stays_english()
    {
        using var session = AppSession.Start(language: "ru", theme: "dark");
        session.Run(nameof(The_russian_interface_and_the_dark_theme_are_shown_switch_back_to_english_and_the_report_stays_english), () =>
        {
            session.WaitUntilReady();
            var createReport = session.Find(AutomationIds.CreateReportButton);
            createReport.Name.Should().Be("Создать отчёт");
            session.Find(AutomationIds.FileTreeTab).Name.Should().Be("Дерево файлов");
            AppSession.Brightness(session.MainWindow).Should().BeLessThan(0.4, "the window is in the dark theme");
            session.Screenshot("07-main-window");

            // Audit item 20: the dialog for a name follows the dark theme too.
            session.Press(AutomationIds.NewPresetButton);
            var dialog = session.WaitForWindow(AutomationIds.TextInputDialog);
            dialog.Title.Should().Be("Новый пресет");
            AppSession.Brightness(dialog).Should().BeLessThan(0.4, "the dialog is in the dark theme");
            session.Screenshot(dialog, "09-name-dialog");
            Keyboard.Type(VirtualKeyShort.ESCAPE);
            AppSession.WaitUntil(() => session.FindWindow(AutomationIds.TextInputDialog) is null, "the dialog is closed without a new preset");

            session.Press(AutomationIds.QuickReportButton);
            var quick = session.WaitForWindow(AutomationIds.QuickReportWindow);
            quick.Title.Should().Be("Быстрый отчёт");
            AppSession.Find(quick, AutomationIds.QuickReportText).AsTextBox()!.Text = "src/Shop.Core";
            var summary = AppSession.Find(quick, AutomationIds.QuickReportSummary);
            AppSession.WaitUntil(() => summary.Name.StartsWith("2 файла", StringComparison.Ordinal), "the summary is Russian");
            session.Screenshot(quick, "08-quick-report");
            AppSession.Press(quick, AutomationIds.QuickCloseButton);
            AppSession.WaitUntil(() => session.FindWindow(AutomationIds.QuickReportWindow) is null, "the window is closed");

            // The report is English whatever the interface language.
            var report = File.ReadAllText(session.Export(session.MainWindow, AutomationIds.CreateReportButton, ".md"));
            report.Should().Contain("## Report metadata").And.Contain("prefix_preset: \"No prefix\"");
            // The folder path may hold Cyrillic letters (a Russian user name); everything else is English.
            var text = string.Join('\n', report.ReplaceLineEndings("\n").Split('\n').Where(line => !line.StartsWith("root:", StringComparison.Ordinal)));
            Cyrillic().IsMatch(text).Should().BeFalse("the text of the report is English");

            // The EN/RU button switches the window at once.
            session.Press(AutomationIds.LanguageButton);
            session.FindMenuItem("English").AsMenuItem()!.Invoke();
            AppSession.WaitUntil(() => createReport.Name == "Create report", "the window is English");
            session.Find(AutomationIds.FileTreeTab).Name.Should().Be("File tree");
        });
    }

    [GeneratedRegex("[А-Яа-яЁё]")]
    private static partial Regex Cyrillic();
}
