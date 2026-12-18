using FilesCollector.Core.Settings;
using FilesCollector.Infrastructure.Settings;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>
/// The global "Create manifest.json" setting: off by default, saved at once, not part of
/// the preset; the export and the history work with the manifest and without it.
/// </summary>
public sealed class SettingsAndManifestTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_manifest_is_off_by_default_and_the_export_writes_only_the_report()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;

        viewModel.Settings.CreateManifest.Should().BeFalse();
        CreateReport(host);

        Directory.GetFiles(host.AppPaths.OutputsDirectory).Select(Path.GetExtension).Should().Equal(".md");
        viewModel.Export.GenerationStatus.Should().StartWith("Report created").And.NotContain("manifest");
        viewModel.History.Items.Should().ContainSingle().Which.HasManifest.Should().BeFalse();
    }

    [Fact]
    public void With_the_setting_on_the_manifest_is_written_and_shown_as_a_mark_of_the_report()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        CreateReport(host);

        viewModel.Settings.CreateManifest = true;
        CreateReport(host);

        Directory.GetFiles(host.AppPaths.OutputsDirectory, "*.manifest.json").Should().ContainSingle();
        viewModel.Export.GenerationStatus.Should().EndWith("(with manifest)");
        viewModel.History.Items.Should().HaveCount(2, "a manifest is not a report of its own");
        var withManifest = viewModel.History.Items.Single(item => item.FilePath == viewModel.Export.LastOutputPath);
        withManifest.HasManifest.Should().BeTrue();
        withManifest.ManifestPath.Should().Be(Path.ChangeExtension(withManifest.FilePath, ".manifest.json"));
        withManifest.Details.Should().EndWith("| manifest");
        viewModel.History.Items.Single(item => item != withManifest).HasManifest.Should().BeFalse();
    }

    [Fact]
    public void A_manifest_whose_report_was_deleted_is_not_shown()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        viewModel.Settings.CreateManifest = true;
        CreateReport(host);

        File.Delete(viewModel.Export.LastOutputPath!);
        viewModel.History.RefreshCommand.Execute(null);

        viewModel.History.Items.Should().BeEmpty();
    }

    [Fact]
    public void The_setting_is_saved_at_once_and_does_not_make_the_preset_dirty()
    {
        using (var host = new ViewModelTestHost(_testDirectory))
        {
            host.ViewModel.Settings.CreateManifest = true;

            host.ViewModel.Presets.IsDirty.Should().BeFalse("the setting belongs to the application, not to the preset");
            new JsonAppSessionStore(host.AppPaths).LoadSettings().CreateManifest.Should().BeTrue();
            host.ViewModel.Shutdown();
        }

        using var restarted = new ViewModelTestHost(_testDirectory);
        restarted.ViewModel.Settings.CreateManifest.Should().BeTrue();
    }

    [Fact]
    public void A_setting_that_cannot_be_saved_still_applies_and_the_user_is_told()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        var viewModel = host.ViewModel;
        // A folder where the temporary settings file must go: writing it fails.
        Directory.CreateDirectory(Path.Combine(host.AppPaths.LocalDataDirectory, "settings.json.tmp"));

        viewModel.Settings.CreateManifest = true;

        viewModel.StatusText.Should().StartWith("The settings could not be saved");
        viewModel.Settings.Current.Should().Be(new AppSettings { CreateManifest = true });
        CreateReport(host);
        Directory.GetFiles(host.AppPaths.OutputsDirectory, "*.manifest.json").Should().ContainSingle();
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    private static void CreateReport(ViewModelTestHost host)
    {
        var export = host.ViewModel.Export;
        export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !export.IsGeneratingReport);
        export.GenerationStatus.Should().StartWith("Report created");
    }
}
