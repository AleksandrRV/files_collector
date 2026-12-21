using System.Collections.Concurrent;
using FilesCollector.Core.FileSystem;
using FilesCollector.Core.Ignore;
using FilesCollector.Core.Inventory;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Presets;
using FilesCollector.Core.Rules;
using FilesCollector.Infrastructure.FileSystem;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Presentation.Tests;

/// <summary>The plan is calculated in the background, after a short pause, and only the latest result counts.</summary>
public sealed class PlanCalculationTests : IDisposable
{
    private readonly string _testDirectory = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    [Fact]
    public void The_plan_is_never_calculated_on_the_UI_thread()
    {
        var planner = new RecordingPlanner();
        using var host = new ViewModelTestHost(_testDirectory, planner: planner);
        var viewModel = host.ViewModel;

        viewModel.Formats.DefaultMode = CollectionMode.Listed;
        host.WaitForPlan();
        viewModel.Filters.IncludeHidden = true;
        host.WaitForPlan();
        viewModel.Presets.DiscardCommand.Execute(null);
        host.WaitForPlan();
        viewModel.RefreshCommand.Execute(null);
        host.WaitForPlan();

        planner.Calls.Should().HaveCountGreaterThanOrEqualTo(4);
        planner.Calls.Should().OnlyContain(call => call.ThreadId != host.UiThreadId, "the UI thread only copies the inputs and shows the result");
    }

    [Fact]
    public void A_burst_of_changes_is_calculated_once_after_the_pause()
    {
        var planner = new RecordingPlanner();
        using var host = new ViewModelTestHost(_testDirectory, planner: planner, planDelay: TimeSpan.FromMilliseconds(150));
        WaitUntilSettled(host);
        var callsBefore = planner.Calls.Count;
        var viewModel = host.ViewModel;

        foreach (var mode in new[] { CollectionMode.Listed, CollectionMode.Signatures, CollectionMode.Excluded, CollectionMode.Listed })
        {
            viewModel.Formats.DefaultMode = mode;
        }

        viewModel.Plan.IsRecalculating.Should().BeTrue("the indicator shows right after the change");
        host.RunPostedCallbacksFor(TimeSpan.FromMilliseconds(60));
        planner.Calls.Count.Should().Be(callsBefore, "nothing is calculated before the pause ends");
        viewModel.Plan.ListedCount.Should().Be(0);
        host.WaitForPlan();

        planner.Calls.Count.Should().Be(callsBefore + 1);
        viewModel.Plan.ListedCount.Should().Be(1);
        viewModel.Plan.IsRecalculating.Should().BeFalse();
    }

    [Fact]
    public void A_newer_change_replaces_a_calculation_that_is_still_running()
    {
        var planner = new RecordingPlanner();
        using var host = new ViewModelTestHost(_testDirectory, planner: planner);
        WaitUntilSettled(host);
        var viewModel = host.ViewModel;
        using var gate = new ManualResetEventSlim();
        planner.Gate = gate;

        viewModel.Formats.DefaultMode = CollectionMode.Excluded;
        host.RunPostedCallbacksUntil(() => planner.BlockedCalls == 1);
        planner.Gate = null;
        viewModel.Formats.DefaultMode = CollectionMode.Signatures;
        host.RunPostedCallbacksUntil(() => planner.Calls.Count(call => call.DefaultMode == CollectionMode.Signatures) == 1);
        gate.Set();
        host.WaitForPlan();
        host.RunPendingCallbacks();

        planner.Calls.Single(call => call.DefaultMode == CollectionMode.Excluded).Token.IsCancellationRequested.Should().BeTrue();
        viewModel.Plan.SignaturesCount.Should().Be(1, "the result of the replaced calculation is dropped");
        viewModel.Plan.ExcludedCount.Should().Be(0);
    }

    [Fact]
    public void Create_report_uses_the_latest_change_without_waiting_for_the_pause()
    {
        using var host = new ViewModelTestHost(_testDirectory);
        WaitUntilSettled(host);
        var viewModel = host.ViewModel;
        viewModel.Plan.FullCount.Should().Be(1);
        host.PlanService.Delay = TimeSpan.FromMinutes(10);

        viewModel.Formats.DefaultMode = CollectionMode.Listed;
        viewModel.Plan.IsRecalculating.Should().BeTrue();
        viewModel.Export.GenerateReportCommand.Execute(null);
        host.RunPostedCallbacksUntil(() => !viewModel.Export.IsGeneratingReport);

        viewModel.Export.GenerationStatus.Should().StartWith("Report created");
        viewModel.Plan.ListedCount.Should().Be(1, "the pending change was calculated at once");
        var report = File.ReadAllText(viewModel.Export.LastOutputPath!);
        report.Should().Contain("Program.cs").And.NotContain("class Program");
    }

    private static void WaitUntilSettled(ViewModelTestHost host)
    {
        // The first plan schedules a content check, which asks for one more plan.
        host.RunPostedCallbacksUntil(() => !host.PlanService.IsCalculating && host.PlanService.PendingContentChecks == 0);
    }

    public void Dispose()
    {
        if (Directory.Exists(_testDirectory))
        {
            Directory.Delete(_testDirectory, true);
        }
    }

    /// <summary>The real planner, watched: which thread calls it, with which inputs; it can be held at a gate.</summary>
    private sealed class RecordingPlanner : ICollectionPlanner
    {
        private readonly CollectionPlanner _planner = new(new WindowsFileSystem());
        private int _blockedCalls;

        public ConcurrentQueue<PlannerCall> Calls { get; } = new();

        public ManualResetEventSlim? Gate { get; set; }

        public int BlockedCalls => Volatile.Read(ref _blockedCalls);

        public CollectionPlan CreatePlan(
            FileInventorySnapshot inventory,
            RuleSet ruleSet,
            IReadOnlyList<ExtensionRule> extensionRules,
            ScanOptions scanOptions,
            GitIgnoreFilter? gitIgnore = null,
            CollectionMode defaultMode = CollectionMode.Full,
            IFileContentProbe? contentProbe = null,
            CancellationToken cancellationToken = default)
        {
            Calls.Enqueue(new PlannerCall(Environment.CurrentManagedThreadId, defaultMode, cancellationToken));
            if (Gate is { } gate)
            {
                Interlocked.Increment(ref _blockedCalls);
                // Held even when cancelled, like a calculation that does not look at the token.
                gate.Wait(TimeSpan.FromSeconds(10), CancellationToken.None);
            }

            return _planner.CreatePlan(inventory, ruleSet, extensionRules, scanOptions, gitIgnore, defaultMode, contentProbe, CancellationToken.None);
        }
    }

    private sealed record PlannerCall(int ThreadId, CollectionMode DefaultMode, CancellationToken Token);
}
