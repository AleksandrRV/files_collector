using System.Text;
using FilesCollector.Core.Planning;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Secrets;
using FilesCollector.Infrastructure.Secrets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>The secret check of the files an export would read.</summary>
public sealed class FileSecretScannerTests : IDisposable
{
    private static readonly string PrivateKey = "-----BEGIN RSA PRIVATE KEY-----\nMIIEowIBAAKCAQEA" + new string('q', 40) + "\n-----END RSA PRIVATE KEY-----\n";

    private readonly string _root = Path.Combine(Path.GetTempPath(), "FilesCollectorTests", Guid.NewGuid().ToString("N"));
    private readonly FileSecretScanner _scanner = new();

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    [Fact]
    public async Task Only_files_whose_content_leaves_are_checked_by_name_and_content()
    {
        var items = new[]
        {
            Item("src/Program.cs", "class Program { }", CollectionMode.Full),
            Item("src/deploy.key.txt", PrivateKey, CollectionMode.Signatures),
            Item(".env", "NAME=value\n", CollectionMode.Full),
            Item("listed.pem", PrivateKey, CollectionMode.Listed),
            Item("excluded.txt", PrivateKey, CollectionMode.Excluded),
        };

        var findings = await _scanner.ScanAsync(items, null, CancellationToken.None);

        findings.Select(finding => finding.RelativePath).Should().BeEquivalentTo(["src/deploy.key.txt", ".env"]);
        var key = findings.Single(finding => finding.RelativePath == "src/deploy.key.txt");
        key.Matches.Should().ContainSingle().Which.Should().Match<SecretMatch>(match => match.RuleId == "private_key" && match.LineNumber == 1);
        key.Summary.Should().Be("line 1: A private key block (-----BEGIN ... PRIVATE KEY-----).");
        key.FullPath.Should().Be(Path.Combine(_root, "src", "deploy.key.txt"));
        findings.Single(finding => finding.RelativePath == ".env").Matches.Single().RuleId.Should().Be("env_file");
    }

    [Fact]
    public async Task Text_in_utf16_is_read_and_binary_content_is_matched_by_name_only()
    {
        var utf16 = Path.Combine(_root, "notes.txt");
        Directory.CreateDirectory(_root);
        File.WriteAllText(utf16, "token = '" + "glpat-" + "x1y2z3A4B5C6D7E8F9G0'", Encoding.Unicode);
        var binary = Path.Combine(_root, "cert.pfx");
        File.WriteAllBytes(binary, [0x30, 0x82, 0x00, 0x00, .. Encoding.ASCII.GetBytes(PrivateKey)]);

        var findings = await _scanner.ScanAsync(
            [new CollectionPlanItem(utf16, "notes.txt", CollectionMode.Full, null, null), new CollectionPlanItem(binary, "cert.pfx", CollectionMode.Full, null, null)],
            null,
            CancellationToken.None);

        findings.Single(finding => finding.RelativePath == "notes.txt").Matches.Select(match => match.RuleId).Should().Contain("gitlab_token");
        findings.Single(finding => finding.RelativePath == "cert.pfx").Matches.Select(match => match.RuleId).Should().Equal("private_key_file");
    }

    [Fact]
    public async Task Only_the_start_of_a_large_file_is_read()
    {
        var padding = new string('x', 100) + "\n";
        var content = string.Concat(Enumerable.Repeat(padding, (FileSecretScanner.MaxBytesRead / padding.Length) + 10)) + PrivateKey;

        var findings = await _scanner.ScanAsync([Item("large.txt", content, CollectionMode.Full)], null, CancellationToken.None);

        findings.Should().BeEmpty("the key lies after the first megabyte");
    }

    [Fact]
    public async Task A_result_is_kept_until_the_file_changes()
    {
        var item = Item("config.yml", "name: app\n", CollectionMode.Full);
        (await _scanner.ScanAsync([item], null, CancellationToken.None)).Should().BeEmpty();

        File.WriteAllText(item.FullPath, "name: app\npassword: Qw3rty!Zx9\n");
        File.SetLastWriteTimeUtc(item.FullPath, DateTime.UtcNow.AddMinutes(1));
        var changed = await _scanner.ScanAsync([item], null, CancellationToken.None);

        changed.Should().ContainSingle().Which.Matches.Single().Should().Match<SecretMatch>(match => match.RuleId == "config_secret" && match.LineNumber == 2);
        var version = changed[0].Version;
        version.Length.Should().Be(new FileInfo(item.FullPath).Length);

        File.Delete(item.FullPath);
        (await _scanner.ScanAsync([item], null, CancellationToken.None)).Should().BeEmpty("a file that is gone is skipped (the export reports it)");
    }

    [Fact]
    public async Task Progress_counts_every_checked_file_and_cancellation_stops_the_check()
    {
        var items = Enumerable.Range(0, 200).Select(index => Item($"src/File{index}.cs", "class C { }", CollectionMode.Full)).ToArray();
        var reports = new List<SecretScanProgress>();

        await _scanner.ScanAsync(items, new SynchronousProgress(reports), CancellationToken.None);

        reports[0].Should().Be(new SecretScanProgress(0, 200));
        reports[^1].Should().Be(new SecretScanProgress(200, 200));
        reports.Should().OnlyContain(report => report.TotalFiles == 200 && report.CheckedFiles <= 200);

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();
        var canceled = () => new FileSecretScanner().ScanAsync(items, null, cancellation.Token);
        await canceled.Should().ThrowAsync<OperationCanceledException>();
    }

    private CollectionPlanItem Item(string relativePath, string content, CollectionMode mode)
    {
        var fullPath = Path.Combine(_root, relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        File.WriteAllText(fullPath, content);
        return new CollectionPlanItem(fullPath, relativePath, mode, content.Length, null);
    }

    private sealed class SynchronousProgress(List<SecretScanProgress> reports) : IProgress<SecretScanProgress>
    {
        private readonly object _syncRoot = new();

        public void Report(SecretScanProgress value)
        {
            lock (_syncRoot)
            {
                reports.Add(value);
            }
        }
    }
}
