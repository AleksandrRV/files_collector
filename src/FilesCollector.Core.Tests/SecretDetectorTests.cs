using FilesCollector.Core.Secrets;
using FluentAssertions;
using Xunit;

namespace FilesCollector.Core.Tests;

/// <summary>
/// The secret detector: it must recognize real keys, tokens and passwords, and stay quiet on
/// the code and configuration of ordinary projects (a warning before every export is soon ignored).
/// </summary>
public sealed class SecretDetectorTests
{
    // Values assembled at run time, so this source file itself holds no token that a scanner
    // (GitHub push protection, for one) would take for a real secret.
    private static readonly string GitHubToken = "ghp_" + new string('a', 18) + "B1c2D3e4F5g6H7i8J9";
    private static readonly string AwsKey = "AKIA" + "QWERTYUIOP123456";
    private static readonly string SlackToken = "xoxb-" + "123456789012-abcdefghijkl";
    private static readonly string GoogleKey = "AIza" + "SyA1b2C3d4E5f6G7h8I9j0K1l2M3n4O5p6Q";
    private static readonly string StripeKey = "sk_live_" + "4eC39HqLyjWDarjtT1zdp7dc";
    private static readonly string OpenAiKey = "sk-proj-" + "Ab12Cd34Ef56Gh78Ij90Kl12Mn34Op56Qr78St90";
    private static readonly string AnthropicKey = "sk-ant-api03-" + "Zx9Yw8Vu7Ts6Rq5Po4Nm3Lk2Ji1Hg0FeDcBa12345678";
    private static readonly string Jwt = "eyJhbGciOiJIUzI1NiJ9" + ".eyJzdWIiOiIxMjM0NTY3ODkwIn0" + ".dozjgNryP4J3jVmNHl0w5N_XgL0n3I9PlFUP0THsR8U";
    private static readonly string NpmToken = "npm_" + "abcdefghijklmnopqrstuvwxyz0123456789";

    [Theory]
    [InlineData(".env", "env_file")]
    [InlineData("config/.env.production", "env_file")]
    [InlineData("deploy/prod.env", "env_file")]
    [InlineData("certs/server.pem", "private_key_file")]
    [InlineData("certs/server.KEY", "private_key_file")]
    [InlineData("signing/app.pfx", "private_key_file")]
    [InlineData("android/release.jks", "private_key_file")]
    [InlineData("home/.ssh/id_rsa", "ssh_key_file")]
    [InlineData("keys/id_ed25519", "ssh_key_file")]
    [InlineData("keys/id_rsa_work", "ssh_key_file")]
    [InlineData("src/App/secrets.json", "secrets_file")]
    [InlineData("credentials.json", "secrets_file")]
    [InlineData("client_secret_1234.apps.googleusercontent.com.json", "secrets_file")]
    [InlineData("user/.aws/credentials", "secrets_file")]
    [InlineData(".netrc", "secrets_file")]
    [InlineData("web\\.htpasswd", "secrets_file")]
    public void File_names_meant_for_secrets_are_recognized(string path, string ruleId)
    {
        SecretDetector.CheckName(path).Should().ContainSingle().Which.Should().Match<SecretMatch>(match => match.RuleId == ruleId && match.LineNumber == null);
    }

    [Theory]
    [InlineData(".env.example")]
    [InlineData(".env.sample")]
    [InlineData("config/.env.template")]
    [InlineData("keys/id_rsa.pub")]
    [InlineData("src/environment.ts")]
    [InlineData("src/keyboard.cs")]
    [InlineData("docs/secrets.md")]
    [InlineData("credentials")]
    [InlineData("src/Credentials.cs")]
    [InlineData("monkey.py")]
    [InlineData("")]
    public void Ordinary_file_names_are_not_reported(string path)
    {
        SecretDetector.CheckName(path).Should().BeEmpty();
    }

    public static TheoryData<string, string> Secrets => new()
    {
        { "-----BEGIN RSA PRIVATE KEY-----\nMIIEow...\n-----END RSA PRIVATE KEY-----", "private_key" },
        { "-----BEGIN OPENSSH PRIVATE KEY-----\nb3BlbnNzaC1rZXktdjEAAAAABG5vbmU=", "private_key" },
        { "-----BEGIN RSA PRIVATE KEY-----\r\nProc-Type: 4,ENCRYPTED\r\nDEK-Info: AES-128-CBC,1A2B\r\n\r\nMIIEpAIBAAKCAQEA", "private_key" },
        { "{ \"private_key\": \"-----BEGIN PRIVATE KEY-----\\nMIIE\" }", "private_key" },
        { "-----BEGIN PGP PRIVATE KEY BLOCK-----\n\nlQOYBF3Z", "private_key" },
        { $"aws_access_key_id = {AwsKey}", "aws_access_key" },
        { "aws_secret_access_key = wJalrXUtnFEMI/K7MDENG/bPxRfiCY1234567890", "aws_secret_key" },
        { $"token: {GitHubToken}", "github_token" },
        { "GITLAB=glpat-" + "x1y2z3A4B5C6D7E8F9G0", "gitlab_token" },
        { $"slack = \"{SlackToken}\"", "slack_token" },
        { "https://hooks.slack.com/services/T0123ABCD/B0123ABCD/abcdefghijklmnop1234", "slack_token" },
        { $"const key = '{GoogleKey}';", "google_api_key" },
        { $"Stripe.ApiKey = \"{StripeKey}\";", "stripe_key" },
        { $"OPENAI_API_KEY={OpenAiKey}", "ai_api_key" },
        { $"client = Anthropic(api_key=\"{AnthropicKey}\")", "ai_api_key" },
        { $"//registry.npmjs.org/:_authToken={NpmToken}", "npm_token" },
        { "DefaultEndpointsProtocol=https;AccountName=demo;AccountKey=" + new string('A', 30) + "Bc9+/Dd8Ee7Ff6Gg5Hh4Ii3Jj2Kk1Ll0Mm==;", "azure_storage_key" },
        { $"Authorization: Bearer {Jwt}", "jwt" },
        { "DATABASE_URL=postgres://admin:S3cr3t-Pa55@db.internal:5432/app", "url_credentials" },
        { "\"Default\": \"Server=db;Database=App;User Id=app;Password=Xy7#kL9q;\"", "connection_string_password" },
        { "var options = new Options { Password = \"Tr0ub4dor&3\" };", "assigned_secret" },
        { "\"apiKey\": \"9f8e7d6c5b4a39281706\"", "assigned_secret" },
        { "client_secret = 'Zk3pW9qL2mN8vB4x'", "assigned_secret" },
        { "export DB_PASSWORD=Hunter2Hunter2", "env_secret" },
        { "STRIPE_SECRET_KEY=whsec_1234567890abcdef", "env_secret" },
    };

    [Theory]
    [MemberData(nameof(Secrets))]
    public void Real_secrets_in_content_are_recognized(string content, string ruleId)
    {
        SecretDetector.CheckContent(content).Select(match => match.RuleId).Should().Contain(ruleId);
    }

    public static TheoryData<string> Ordinary => new()
    {
        "public string Password { get; set; }",
        "var password = Console.ReadLine();",
        "if (user.Password == hash) return true;",
        "password = getpass.getpass()",
        "\"password\": \"Password must be at least 8 characters\"",
        "\"passwordLabel\": \"Password\"",
        "password: string;",
        "<input type=\"password\" name=\"password\" />",
        "PASSWORD=${DB_PASSWORD}",
        "API_KEY=",
        "api_key = os.environ[\"API_KEY\"]",
        "token = settings.ApiToken",
        "secret: \"changeme\"",
        "password = \"********\"",
        "password = \"your-password-here\"",
        "\"apiKey\": \"<your api key>\"",
        "\"Password\": \"{password}\"",
        "aws_access_key_id = AKIAIOSFODNN7EXAMPLE",
        "connection = \"Server=db;Database=App;Integrated Security=true;\"",
        "Password={0};",
        "url = f\"postgresql://{user}:{password}@{host}/db\"",
        "https://user:password@example.com",
        "git clone https://github.com/org/repo.git",
        "task-list-item-checkbox-with-a-long-name-for-tests",
        "const skip = 'sk-short';",
        "-----BEGIN CERTIFICATE-----\nMIIDdzCCAl+gAwIBAgIE",
        "_SK_START = b\"-----BEGIN OPENSSH PRIVATE KEY-----\"",
        "            token = self._fp.read(1)[0]",
        "            current_token = get_cache_token()",
        "    name_token = tokenizer.expect(",
        "TOKEN = next_token()",
        "SECRET_NAMES = KNOWN_SECRETS[0]",
        "        _secretScanner = secretScanner;",
        "    AttributeOID.CHALLENGE_PASSWORD: \"challengePassword\",",
        "PRIVATE_KEY_TYPES = PrivateKeyTypes",
        "syn match rebolURL \"ftp://\\(\\k\\+:\\k\\+@\\)\\=\\k\\+\"",
        "-----BEGIN PUBLIC KEY-----",
        "// TODO: read the token from the vault",
        "secretKey = await vault.GetSecretAsync(\"name\");",
        "\"pwd\": \"/home/user/project\"",
    };

    [Theory]
    [MemberData(nameof(Ordinary))]
    public void Ordinary_code_and_configuration_are_not_reported(string content)
    {
        SecretDetector.CheckContent(content).Should().BeEmpty();
    }

    [Fact]
    public void Each_rule_is_reported_once_with_its_first_line()
    {
        var content = $"line one\nline two\ntoken: {GitHubToken}\nother: {GitHubToken}\n-----BEGIN EC PRIVATE KEY-----\nMHcCAQEEIBkg\n";

        var matches = SecretDetector.CheckContent(content);

        matches.Should().HaveCount(2);
        matches.Single(match => match.RuleId == "github_token").LineNumber.Should().Be(3);
        matches.Single(match => match.RuleId == "private_key").LineNumber.Should().Be(5);
        matches.Should().OnlyContain(match => !match.Description.Contains(GitHubToken, StringComparison.Ordinal), "the secret itself is never shown");
    }

    [Fact]
    public void Unquoted_values_count_only_in_configuration_files()
    {
        var yaml = "spring:\n  datasource:\n    password: Qw3rty!Zx9\n";

        SecretDetector.CheckContent(yaml, "application.yml").Should().ContainSingle().Which.Should().Match<SecretMatch>(match => match.RuleId == "config_secret" && match.LineNumber == 3);
        SecretDetector.CheckContent(yaml, "settings.properties").Should().ContainSingle();
        SecretDetector.CheckContent(yaml, ".env.local").Should().ContainSingle();
        SecretDetector.CheckContent(yaml, "Program.cs").Should().BeEmpty("in code an unquoted value is a name, not a secret");
        SecretDetector.CheckContent(yaml).Should().BeEmpty();
        SecretDetector.CheckContent("password: ${DB_PASSWORD}\ntoken: changeme\n", "docker-compose.yml").Should().BeEmpty();
    }

    [Fact]
    public void A_large_file_without_secrets_is_checked_quickly()
    {
        var builder = new System.Text.StringBuilder();
        for (var index = 0; index < 20_000; index++)
        {
            builder.Append("public string Password").Append(index).Append(" { get; set; } // secret token api_key ").AppendLine();
        }

        var stopwatch = System.Diagnostics.Stopwatch.StartNew();
        var matches = SecretDetector.CheckContent(builder.ToString(), "Large.cs");
        stopwatch.Stop();

        matches.Should().BeEmpty();
        stopwatch.Elapsed.Should().BeLessThan(TimeBudget.Of(TimeSpan.FromSeconds(2)), "about 1.3 MB of code (here {0} ms)", stopwatch.ElapsedMilliseconds);
    }

    [Fact]
    public void Every_rule_has_a_stable_identifier()
    {
        SecretDetector.RuleIds.Should().OnlyHaveUniqueItems();
        SecretDetector.RuleIds.Should().Contain(["env_file", "private_key_file", "ssh_key_file", "secrets_file", "private_key", "aws_access_key", "github_token", "assigned_secret", "config_secret"]);
    }

    [Theory]
    [InlineData("hunter22", true, true)]
    [InlineData("Tr0ub4dor&3", true, true)]
    [InlineData("abcdefgh", true, false)]
    [InlineData("abcdefghijklmnopqrstu", true, false)]
    [InlineData("PrivateKeyTypes", true, false)]
    [InlineData("AbcdefghijklmnopqrstuvwxYz", true, true)]
    [InlineData("\\k\\+", false, false)]
    [InlineData("user.Password", true, false)]
    [InlineData("config.Value()", true, false)]
    [InlineData("$SECRET", false, false)]
    [InlineData("%PASSWORD%", false, false)]
    [InlineData("{0}", false, false)]
    [InlineData("password", false, false)]
    [InlineData("xxxxxxxx", false, false)]
    [InlineData("abc", false, false)]
    [InlineData("S3cr3t", false, true)]
    public void Values_that_look_like_placeholders_or_names_are_not_secrets(string value, bool requireVariety, bool expected)
    {
        SecretDetector.LooksLikeRealSecret(value, requireVariety).Should().Be(expected);
    }
}
