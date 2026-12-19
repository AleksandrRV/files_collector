using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure;
using FilesCollector.Infrastructure.Settings;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class JsonAppSessionStoreTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void Stored_preset_id_is_available_after_store_is_recreated()
    {
        var presetId = Guid.NewGuid();
        CreateStore().SetLastPresetId(presetId);

        var restored = CreateStore().GetLastPresetId();

        restored.Should().Be(presetId);
    }

    [Fact]
    public void Settings_default_to_no_manifest_when_nothing_is_stored()
    {
        CreateStore().LoadSettings().Should().Be(AppSettings.Default);
        AppSettings.Default.CreateManifest.Should().BeFalse("the manifest is off by default");
    }

    [Fact]
    public void Stored_settings_are_available_after_store_is_recreated()
    {
        CreateStore().SaveSettings(new AppSettings { CreateManifest = true });

        CreateStore().LoadSettings().CreateManifest.Should().BeTrue();
    }

    [Fact]
    public void Each_setting_is_stored_on_its_own()
    {
        CreateStore().SaveSettings(new AppSettings { SaveFileWhenCopying = true });

        CreateStore().LoadSettings().Should().Be(new AppSettings { SaveFileWhenCopying = true, CreateManifest = false });

        CreateStore().SaveSettings(new AppSettings { IncludeReportInArchive = true });
        CreateStore().LoadSettings().Should().Be(new AppSettings { IncludeReportInArchive = true });
        AppSettings.Default.IncludeReportInArchive.Should().BeFalse("the archive holds only the original files by default");

        CreateStore().SaveSettings(new AppSettings { PdfMaxPages = 120, PdfAllowColumns = false });
        CreateStore().LoadSettings().Should().Be(new AppSettings { PdfMaxPages = 120, PdfAllowColumns = false });
        AppSettings.Default.PdfMaxPages.Should().Be(50);
        AppSettings.Default.PdfAllowColumns.Should().BeTrue();
        AppSettings.Default.SaveFileWhenCopying.Should().BeFalse("copying to the clipboard saves no file by default");

        foreach (var settings in new[]
        {
            new AppSettings { SearchMatchCase = true },
            new AppSettings { SearchIncludeFolders = true },
            new AppSettings { SearchShowAbsolutePaths = true }
        })
        {
            CreateStore().SaveSettings(settings);
            CreateStore().LoadSettings().Should().Be(settings);
        }

        AppSettings.Default.Should().Match<AppSettings>(defaults => !defaults.SearchMatchCase && !defaults.SearchIncludeFolders && !defaults.SearchShowAbsolutePaths,
            "the search ignores case, lists files only and shows paths from the scan root by default");
    }

    [Fact]
    public void The_quick_report_is_kept_beside_the_settings()
    {
        var store = CreateStore();
        store.LoadQuickReport().Should().Be(QuickReportState.Default);
        QuickReportState.Default.Should().Be(new QuickReportState
        {
            Text = string.Empty,
            Mode = CollectionMode.Full,
            ApplyPresetFilters = true,
            Prefix = QuickReportState.SameAsMainWindowPrefix
        });
        var state = new QuickReportState
        {
            Text = "src/App.cs\r\n# \"quoted\" — Ünïcode\r\ndocs/",
            Mode = CollectionMode.Signatures,
            ApplyPresetFilters = false,
            Prefix = Guid.NewGuid().ToString()
        };

        store.SaveSettings(new AppSettings { CreateManifest = true });
        store.SaveQuickReport(state);
        store.SetLastPresetId(Guid.Empty);

        CreateStore().LoadQuickReport().Should().Be(state);
        CreateStore().LoadSettings().CreateManifest.Should().BeTrue("each part keeps the others");
    }

    [Theory]
    [InlineData("{\"QuickReport\":{\"Mode\":\"Listed\",\"Prefix\":\"someone\",\"Text\":42,\"ApplyPresetFilters\":\"no\"}}")]
    [InlineData("{\"QuickReport\":\"not an object\"}")]
    [InlineData("{\"QuickReport\":{\"Mode\":\"Excluded\"}}")]
    public void A_quick_report_that_cannot_be_used_reads_as_the_default(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, content);

        CreateStore().LoadQuickReport().Should().Be(QuickReportState.Default);
    }

    [Fact]
    public void Session_and_settings_do_not_overwrite_each_other()
    {
        var presetId = Guid.NewGuid();
        var store = CreateStore();

        store.SaveSettings(new AppSettings { CreateManifest = true });
        store.SetLastPresetId(presetId);
        CreateStore().LoadSettings().CreateManifest.Should().BeTrue();

        store.SaveSettings(new AppSettings { CreateManifest = false });
        CreateStore().GetLastPresetId().Should().Be(presetId);
    }

    [Fact]
    public void Values_written_by_another_version_are_kept()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        var presetId = Guid.NewGuid();
        File.WriteAllText(SettingsPath, $$$"""{"LastPresetId":"{{{presetId}}}","FutureOption":{"Level":3}}""");

        CreateStore().SaveSettings(new AppSettings { CreateManifest = true });

        var json = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(SettingsPath))!;
        ((int)json["FutureOption"]!["Level"]!).Should().Be(3);
        ((string)json["LastPresetId"]!).Should().Be(presetId.ToString());
        ((bool)json["CreateManifest"]!).Should().BeTrue();
        CreateStore().GetLastPresetId().Should().Be(presetId, "the file of earlier versions is read as before");
    }

    [Theory]
    [InlineData("{\"PdfMaxPages\":0}")]
    [InlineData("{\"PdfMaxPages\":10001}")]
    [InlineData("{\"PdfMaxPages\":\"many\",\"PdfAllowColumns\":\"no\"}")]
    public void A_page_limit_out_of_range_reads_as_the_default(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, content);

        CreateStore().LoadSettings().Should().Be(AppSettings.Default);
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[1, 2]")]
    [InlineData("{\"CreateManifest\":\"yes\",\"LastPresetId\":42}")]
    public void A_damaged_settings_file_reads_as_defaults_and_is_replaced_on_save(string content)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
        File.WriteAllText(SettingsPath, content);
        var store = CreateStore();

        store.LoadSettings().Should().Be(AppSettings.Default);
        store.GetLastPresetId().Should().BeNull();

        store.SaveSettings(new AppSettings { CreateManifest = true });
        CreateStore().LoadSettings().CreateManifest.Should().BeTrue();
    }

    private string SettingsPath => Path.Combine(_testDirectory, "FilesCollector", "settings.json");

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private JsonAppSessionStore CreateStore()
    {
        var paths = new AppPaths(Path.Combine(_testDirectory, "files-collector", "FilesCollector.exe"), _testDirectory);
        return new JsonAppSessionStore(paths);
    }
}
