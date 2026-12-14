using FilesCollector.Infrastructure;
using FluentAssertions;
using Microsoft.Extensions.Logging;
using Xunit;

namespace FilesCollector.Core.Tests;

public sealed class FileLoggerProviderTests : IDisposable
{
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 14, 9, 30, 0, TimeSpan.FromHours(3));

    private readonly string _root = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));

    private string LogsDirectory => Path.Combine(_root, "logs");

    private string FallbackDirectory => Path.Combine(_root, "fallback");

    private string DailyFile => Path.Combine(LogsDirectory, "files-collector-2026-12-14.log");

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public void Writes_information_and_above_to_the_daily_file()
    {
        using (var provider = CreateProvider())
        {
            var logger = provider.CreateLogger("Tests.Category");
            logger.LogDebug("hidden debug");
            logger.LogInformation("visible {Value}", 42);
            logger.LogError(new InvalidOperationException("boom"), "failed");
            logger.IsEnabled(LogLevel.None).Should().BeFalse();

            provider.LogFilePath.Should().Be(DailyFile);
        }

        var lines = File.ReadAllLines(DailyFile);
        lines.Should().NotContain(line => line.Contains("hidden debug", StringComparison.Ordinal));
        var information = lines.Single(line => line.Contains("visible 42", StringComparison.Ordinal)).Split('\t');
        information.Should().HaveCount(5);
        DateTimeOffset.TryParse(information[0], System.Globalization.CultureInfo.InvariantCulture, out _).Should().BeTrue();
        information[1..].Should().Equal("Information", "Tests.Category", "0", "visible 42");
        lines.Should().Contain(line => line.Contains("System.InvalidOperationException: boom", StringComparison.Ordinal));
    }

    [Fact]
    public void Log_can_be_read_and_deleted_while_it_is_open()
    {
        using var provider = CreateProvider();
        var logger = provider.CreateLogger("Tests");
        logger.LogInformation("first");

        using (var reader = new FileStream(DailyFile, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        using (var text = new StreamReader(reader))
        {
            text.ReadToEnd().Should().Contain("first");
        }

        File.Delete(DailyFile);

        logger.Invoking(item => item.LogInformation("after deletion")).Should().NotThrow();
    }

    [Fact]
    public void Busy_daily_file_falls_back_to_a_file_of_this_process()
    {
        Directory.CreateDirectory(LogsDirectory);
        using var holder = new FileStream(DailyFile, FileMode.Append, FileAccess.Write, FileShare.None);

        using (var provider = CreateProvider(processId: 4321))
        {
            provider.LogFilePath.Should().Be(Path.Combine(LogsDirectory, "files-collector-2026-12-14-4321.log"));
            provider.CreateLogger("Tests").LogInformation("written to the fallback");
        }

        var content = File.ReadAllText(Path.Combine(LogsDirectory, "files-collector-2026-12-14-4321.log"));
        content.Should().Contain("written to the fallback");
        content.Should().Contain($"The log file '{DailyFile}' could not be opened");
    }

    [Fact]
    public void Unusable_logs_directory_falls_back_to_the_fallback_directory()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(LogsDirectory, "a file where the directory should be");

        using var provider = CreateProvider(processId: 77);
        provider.CreateLogger("Tests").LogWarning("still logged");

        provider.LogFilePath.Should().Be(Path.Combine(FallbackDirectory, "files-collector-2026-12-14-77.log"));
        provider.Dispose();
        var content = File.ReadAllText(provider.LogFilePath!);
        content.Should().Contain("still logged");
        content.Should().Contain($"The log directory '{LogsDirectory}' is unusable");
    }

    [Fact]
    public void Nothing_usable_disables_file_logging_without_errors()
    {
        Directory.CreateDirectory(_root);
        File.WriteAllText(LogsDirectory, "not a directory");
        File.WriteAllText(FallbackDirectory, "not a directory either");

        var create = () => CreateProvider();

        using var provider = create.Should().NotThrow().Subject;
        var logger = provider.CreateLogger("Tests");
        provider.LogFilePath.Should().BeNull();
        logger.IsEnabled(LogLevel.Error).Should().BeFalse();
        logger.Invoking(item => item.LogError(new IOException("x"), "dropped")).Should().NotThrow();
    }

    [Fact]
    public void Two_writers_never_share_one_file()
    {
        using var first = CreateProvider(processId: 1);
        using var second = CreateProvider(processId: 2);

        first.CreateLogger("Tests").LogInformation("from the first");
        second.CreateLogger("Tests").LogInformation("from the second");

        first.LogFilePath.Should().Be(DailyFile);
        second.LogFilePath.Should().NotBeNull();
        if (OperatingSystem.IsWindows())
        {
            // Windows enforces the share mode: the second writer gets a file of its own.
            second.LogFilePath.Should().Be(Path.Combine(LogsDirectory, "files-collector-2026-12-14-2.log"));
        }
    }

    [Fact]
    public void Keeps_the_14_newest_log_files_and_leaves_other_files_alone()
    {
        Directory.CreateDirectory(LogsDirectory);
        var oldFiles = Enumerable.Range(1, 20)
            .Select(day => Path.Combine(LogsDirectory, $"files-collector-2026-11-{day:00}.log"))
            .ToArray();
        for (var index = 0; index < oldFiles.Length; index++)
        {
            File.WriteAllText(oldFiles[index], "old");
            File.SetLastWriteTimeUtc(oldFiles[index], new DateTime(2026, 11, 1, 0, 0, 0, DateTimeKind.Utc).AddDays(index));
        }

        var unrelated = Path.Combine(LogsDirectory, "notes.txt");
        File.WriteAllText(unrelated, "keep");

        using (CreateProvider())
        {
        }

        oldFiles.Take(6).Should().OnlyContain(path => !File.Exists(path));
        oldFiles.Skip(6).Should().OnlyContain(path => File.Exists(path));
        File.Exists(unrelated).Should().BeTrue();
        File.Exists(DailyFile).Should().BeTrue();
    }

    [Fact]
    public void Concurrent_records_are_written_whole()
    {
        const int Threads = 8;
        const int RecordsPerThread = 250;
        using (var provider = CreateProvider())
        {
            Parallel.For(0, Threads, thread =>
            {
                var logger = provider.CreateLogger($"Thread{thread}");
                for (var record = 0; record < RecordsPerThread; record++)
                {
                    logger.LogInformation("record {Thread}-{Record}", thread, record);
                }
            });
        }

        var lines = File.ReadAllLines(DailyFile);
        lines.Should().HaveCount(Threads * RecordsPerThread);
        lines.Should().OnlyContain(line => line.Split('\t').Length == 5 && line.Contains("\trecord ", StringComparison.Ordinal));
        lines.Select(line => line.Split('\t')[4]).Should().OnlyHaveUniqueItems();
    }

    [Fact]
    public void Records_after_disposal_are_dropped_silently()
    {
        var provider = CreateProvider();
        var logger = provider.CreateLogger("Tests");
        provider.Dispose();
        provider.Dispose();

        logger.Invoking(item => item.LogInformation("late")).Should().NotThrow();
        provider.Invoking(item => item.CreateLogger("Late").LogInformation("late too")).Should().NotThrow();
        File.ReadAllText(DailyFile).Should().NotContain("late");
    }

    [Fact]
    public void Default_constructor_uses_the_process_id_and_the_temp_directory()
    {
        FileLoggerProvider.DefaultFallbackDirectory.Should().Be(Path.Combine(Path.GetTempPath(), "FilesCollector", "logs"));

        using var provider = new FileLoggerProvider(LogsDirectory, StartedAt);

        provider.LogFilePath.Should().Be(DailyFile);
    }

    private FileLoggerProvider CreateProvider(int processId = 1000)
    {
        return new FileLoggerProvider(LogsDirectory, StartedAt, processId, FallbackDirectory);
    }
}
