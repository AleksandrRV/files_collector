using System.Globalization;
using System.Text.RegularExpressions;
using FilesCollector.Core.Localization;
using FilesCollector.Infrastructure.Settings;
using FilesCollector.Presentation.Localization;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The interface language switches at once, without a restart; reports stay English. The
/// language belongs to the whole process, so these tests run alone.
/// </summary>
[Collection(InterfaceLanguageTestGroup.Name)]
public sealed partial class LanguageSwitchTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    public LanguageSwitchTests()
    {
        UiCulture.Set(UiCulture.English);
    }

    public void Dispose()
    {
        UiCulture.Set(UiCulture.English);
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, recursive: true);
        }
    }

    [Fact]
    public void Choosing_Russian_switches_every_shown_text_at_once_and_English_switches_back()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        // The "Windows language" choice names the language of Windows; the test fixes it.
        viewModel.Settings.WindowsUiCulture = CultureInfo.GetCultureInfo("en-US");
        host.WaitForPlan();
        var root = viewModel.Tree.RootNodes.Single();
        var notified = new List<string?>();
        root.PropertyChanged += (_, e) => notified.Add(e.PropertyName);
        var modeNames = new List<string?>();
        viewModel.CollectionModes[0].PropertyChanged += (_, e) => modeNames.Add(e.PropertyName);
        var raised = 0;
        viewModel.Settings.InterfaceLanguageChanged += (_, _) => raised++;
        // Texts computed on reading must still tell the window to read them again.
        var computed = new List<string>();
        viewModel.Settings.LanguageOptions[0].PropertyChanged += (_, e) => computed.Add($"language {e.PropertyName}");
        viewModel.Filters.LegacyTextEncodingOptions[0].PropertyChanged += (_, e) => computed.Add($"encoding {e.PropertyName}");
        viewModel.Filters.PropertyChanged += (_, e) => computed.Add($"filters {e.PropertyName}");
        viewModel.PrefixPresets.PropertyChanged += (_, e) => computed.Add($"prefix {e.PropertyName}");

        viewModel.Settings.Language = UiCulture.Russian;

        raised.Should().Be(1);
        UiCulture.Current.Name.Should().Be(UiCulture.Russian);
        viewModel.StatusText.Should().Be("Язык интерфейса: Русский");
        viewModel.CollectionModes.Select(option => option.Name).Should().Equal("Полностью", "Сигнатуры", "Только имя", "Исключён");
        modeNames.Should().Contain(nameof(ModeOption.Name), "the drop-down lists show the new names");
        root.EffectiveModeText.Should().Be("Полностью");
        notified.Should().Contain(string.Empty, "the tree reads the texts of its nodes again");
        computed.Should().Contain(["language Name", "encoding DisplayName", "filters GitIgnoreModeText", "filters ExcludePatternsState", "prefix SelectedName"]);
        foreach (var text in ShownTexts(viewModel))
        {
            text.Value.Should().MatchRegex(Cyrillic().ToString(), $"{text.Key} follows the language");
        }

        new JsonAppSessionStore(host.AppPaths).LoadSettings().Language.Should().Be(UiCulture.Russian, "the choice is saved at once");

        viewModel.Settings.Language = UiCulture.English;

        raised.Should().Be(2);
        viewModel.StatusText.Should().Be("Interface language: English");
        viewModel.CollectionModes.Select(option => option.Name).Should().Equal("Full", "Signatures", "Listed", "Excluded");
        foreach (var text in ShownTexts(viewModel))
        {
            text.Value.Should().NotMatchRegex(Cyrillic().ToString(), $"{text.Key} follows the language back");
        }
    }

    [Fact]
    public void The_Windows_choice_follows_the_language_of_Windows()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var settings = host.ViewModel.Settings;
        settings.WindowsUiCulture = CultureInfo.GetCultureInfo("ru-RU");
        settings.Language.Should().Be(UiCulture.SystemLanguage, "the interface follows Windows by default");
        settings.LanguageOptions.Select(option => option.Value).Should().Equal(UiCulture.SystemLanguage, UiCulture.English, UiCulture.Russian);

        settings.Language = UiCulture.English;
        UiCulture.Current.Name.Should().Be(UiCulture.English);
        settings.Language = UiCulture.SystemLanguage;

        UiCulture.Current.Name.Should().Be(UiCulture.Russian, "Windows is Russian");
        settings.LanguageOptions.Select(option => option.Name).Should().Equal("Как в Windows (Русский)", "English", "Русский");

        settings.WindowsUiCulture = CultureInfo.GetCultureInfo("de-DE");
        settings.Language = UiCulture.Russian;
        settings.Language = UiCulture.SystemLanguage;
        UiCulture.Current.Name.Should().Be(UiCulture.English, "any Windows but a Russian one gives English");
        settings.LanguageOptions[0].Name.Should().Be("Windows language (English)");
    }

    [Fact]
    public void The_report_and_the_manifest_stay_English_under_the_Russian_interface()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Settings.CreateManifest = true;
        var english = CreateReport(host);

        viewModel.Settings.Language = UiCulture.Russian;
        viewModel.History.Items.Should().NotBeEmpty().And.OnlyContain(item => Cyrillic().IsMatch(item.Details), "the history shows sizes in the interface language");
        var russian = CreateReport(host);

        viewModel.Export.GenerationStatus.Should().MatchRegex(Cyrillic().ToString(), "the interface reports in its language");
        Headings(russian.Report).Should().Equal(Headings(english.Report), "the report is the same document");
        CyrillicLines(russian.Report).Should().BeEmpty("the text of the report is English");
        CyrillicLines(russian.Manifest).Should().BeEmpty("the manifest is English");
        viewModel.Plan.PreviewText.Should().NotMatchRegex(Cyrillic().ToString(), "the preview shows the report");
    }

    [Fact]
    public void The_search_list_and_its_messages_follow_the_language()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        host.WaitForPlan();
        var search = host.ViewModel.Search;
        search.Delay = TimeSpan.Zero;
        search.Text = "Program";
        host.RunPostedCallbacksUntil(() => search.Summary.Length > 0);
        var row = search.Results.Should().NotBeEmpty().And.Subject.First();
        var notified = new List<string?>();
        row.PropertyChanged += (_, e) => notified.Add(e.PropertyName);

        host.ViewModel.Settings.Language = UiCulture.Russian;

        search.Summary.Should().MatchRegex(Cyrillic().ToString());
        row.ModeText.Should().MatchRegex(Cyrillic().ToString());
        notified.Should().Contain(string.Empty, "a shown row reads its texts again");
        search.Text = "no-such-file-anywhere";
        host.RunPostedCallbacksUntil(() => search.EmptyMessage.Length > 0);
        search.EmptyMessage.Should().MatchRegex(Cyrillic().ToString());
    }

    [Fact]
    public void A_language_the_application_does_not_offer_is_ignored()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var settings = host.ViewModel.Settings;

        settings.Language = "de";

        UiCulture.Current.Name.Should().Be(UiCulture.English);
        new JsonAppSessionStore(host.AppPaths).LoadSettings().Language.Should().Be(UiCulture.SystemLanguage);
    }

    /// <summary>Texts of the window built from state; each must follow the language.</summary>
    private static Dictionary<string, string> ShownTexts(MainWindowViewModel viewModel)
    {
        var texts = new Dictionary<string, string>
        {
            ["plan summary"] = viewModel.Plan.Summary,
            ["tree details"] = viewModel.Tree.SelectedNodeDetails,
            ["mode of the root"] = viewModel.Tree.RootNodes.Single().EffectiveModeText,
            ["source of the root"] = viewModel.Tree.RootNodes.Single().SourceDisplayText,
            [".gitignore setting"] = viewModel.Filters.GitIgnoreModeText,
            [".gitignore status"] = viewModel.Filters.GitIgnore.StatusText,
            ["exclude patterns"] = viewModel.Filters.ExcludePatternsState,
            ["system encoding"] = viewModel.Filters.LegacyTextEncodingOptions[0].DisplayName,
            ["inventory"] = viewModel.Inventory.Status,
            ["export status"] = viewModel.Export.GenerationStatus,
            ["no prefix"] = viewModel.PrefixPresets.SelectedName,
            ["undo"] = viewModel.Tree.UndoDescription,
            ["storage"] = viewModel.StorageMode,
            ["quick report"] = viewModel.QuickReport.Summary,
            ["language choice"] = viewModel.Settings.LanguageOptions[0].Name
        };
        if (viewModel.Formats.Items.Count > 0)
        {
            texts["mode of an extension"] = viewModel.Formats.Items[0].ModeAccessibleName;
        }

        return texts;
    }

    private static (string Report, string Manifest) CreateReport(ViewModelTestHost host)
    {
        var export = host.ViewModel.Export;
        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        var path = export.LastOutputPath!;
        var manifest = Path.ChangeExtension(path, ".manifest.json");
        return (File.ReadAllText(path), File.ReadAllText(manifest));
    }

    private static List<string> Headings(string report)
    {
        return report.ReplaceLineEndings("\n").Split('\n').Where(line => line.StartsWith('#')).Select(line => Regex.Replace(line, @"\d", "0")).ToList();
    }

    private static List<string> CyrillicLines(string text)
    {
        return text.ReplaceLineEndings("\n").Split('\n').Where(line => Cyrillic().IsMatch(line)).ToList();
    }

    [GeneratedRegex("[А-Яа-яЁё]")]
    private static partial Regex Cyrillic();
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class InterfaceLanguageTestGroup
{
    public const string Name = "Interface language";
}
