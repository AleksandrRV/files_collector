using FilesCollector.Core.Localization;

namespace FilesCollector.Core.Secrets;

/// <summary>One kind of possible secret found in a file: what it looks like and where.</summary>
/// <param name="RuleId">A stable identifier of the rule, for example <c>private_key</c>.</param>
/// <param name="Description">A short sentence for the user; it never contains the secret itself.</param>
/// <param name="LineNumber">The first line where the rule matched (1-based); <see langword="null"/> for a rule on the file name.</param>
public sealed record SecretMatch(string RuleId, string Description, int? LineNumber);

/// <summary>
/// Recognizes files that probably hold secrets — keys, tokens, passwords — by their name and
/// by their content, before an export puts them into a report, onto the clipboard or into an
/// archive.
/// </summary>
/// <remarks>
/// <para>
/// The rules aim at few false alarms: a dialog that appears before every export is soon
/// ignored. Content rules recognize the fixed shapes of well-known credentials (private key
/// blocks, cloud and service tokens) and assignments to names like <c>password</c> or
/// <c>api_key</c> whose value looks real: placeholders (<c>changeme</c>, <c>${VAR}</c>,
/// <c>&lt;token&gt;</c>, <c>xxxx</c>), references to configuration and short or trivial values
/// are skipped. Each rule is reported once per file, with its first line.
/// </para>
/// <para>Thread-safe and without state; the regular expressions are generated at compile time.</para>
/// </remarks>
public static partial class SecretDetector
{
    private static readonly string[] ExampleSuffixes = [".example", ".sample", ".template", ".dist", ".defaults", ".default", ".tmpl", ".tpl"];

    private static readonly HashSet<string> PrivateKeyExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pem", ".key", ".pfx", ".p12", ".jks", ".keystore", ".ppk", ".p8"
    };

    private static readonly HashSet<string> SecretFileNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "secrets.json", "secrets.yml", "secrets.yaml", "secrets.toml", "credentials.json", "credentials.yml", "credentials.yaml",
        ".netrc", "_netrc", ".pgpass", ".htpasswd", ".git-credentials", ".dockercfg"
    };

    private static readonly string[] PlaceholderWords =
    [
        "example", "changeme", "change_me", "change-me", "placeholder", "your", "dummy", "sample", "redacted", "xxxx", "****", "....",
        "todo", "fixme", "secret_here", "insert", "replace", "password", "passwd", "secret", "token", "apikey", "api_key", "<", ">", "${", "{{", "%(", "$(", "env(", "getenv", "environ", "process.env",
        "configuration[", "config[", "settings.", "secrets."
    ];

    private static readonly HashSet<string> PlaceholderValues = new(StringComparer.OrdinalIgnoreCase)
    {
        "password", "passwd", "pass", "pwd", "secret", "token", "apikey", "api_key", "null", "none", "undefined", "true", "false",
        "test", "testing", "test1234", "test12345", "12345678", "123456789", "1234567890", "qwerty123", "letmein", "admin", "administrator",
        "string", "empty", "default", "value", "required", "optional", "postgres", "root", "guest", "user", "username", "localhost"
    };

    /// <summary>Files where an unquoted <c>name: value</c> or <c>name=value</c> line is configuration, not code.</summary>
    private static readonly HashSet<string> ConfigurationExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".yml", ".yaml", ".properties", ".ini", ".conf", ".cfg", ".toml", ".env", ".config"
    };

    private static readonly SecretRule[] ContentRules =
    [
        new("private_key", "A private key block (-----BEGIN ... PRIVATE KEY-----).", "PRIVATE KEY", PrivateKeyRegex(), ValueCheck.None),
        new("aws_access_key", "An AWS access key ID.", null, AwsAccessKeyRegex(), ValueCheck.NotAwsExample),
        new("aws_secret_key", "An AWS secret access key.", "secret", AwsSecretKeyRegex(), ValueCheck.None),
        new("github_token", "A GitHub token.", null, GitHubTokenRegex(), ValueCheck.None),
        new("gitlab_token", "A GitLab personal access token.", "glpat-", GitLabTokenRegex(), ValueCheck.None),
        new("slack_token", "A Slack token or webhook.", null, SlackRegex(), ValueCheck.None),
        new("google_api_key", "A Google API key.", "AIza", GoogleApiKeyRegex(), ValueCheck.None),
        new("stripe_key", "A live Stripe secret key.", "_live_", StripeRegex(), ValueCheck.None),
        new("ai_api_key", "An OpenAI or Anthropic API key.", "sk-", AiApiKeyRegex(), ValueCheck.None),
        new("npm_token", "An npm access token.", null, NpmTokenRegex(), ValueCheck.None),
        new("azure_storage_key", "An Azure storage account key.", "AccountKey", AzureStorageKeyRegex(), ValueCheck.None),
        new("jwt", "A JSON Web Token.", "eyJ", JwtRegex(), ValueCheck.None),
        new("url_credentials", "A URL with a user name and password.", "://", UrlCredentialsRegex(), ValueCheck.RealSecret),
        new("connection_string_password", "A password in a connection string.", null, ConnectionStringPasswordRegex(), ValueCheck.RealSecret),
        new("assigned_secret", "A password, key or token assigned in code or configuration.", null, AssignedSecretRegex(), ValueCheck.RealSecretWithVariety),
        new("env_secret", "A password, key or token in an environment variable assignment.", null, EnvSecretRegex(), ValueCheck.RealSecretWithVariety),
    ];

    /// <summary>Applied only to configuration files (see <see cref="ConfigurationExtensions"/>).</summary>
    private static readonly SecretRule ConfigurationRule =
        new("config_secret", "A password, key or token in a configuration file.", null, ConfigurationSecretRegex(), ValueCheck.RealSecretWithVariety);

    /// <summary>The identifiers of every rule (name and content), for documentation and tests.</summary>
    public static IReadOnlyList<string> RuleIds { get; } =
        ["env_file", "private_key_file", "ssh_key_file", "secrets_file", .. ContentRules.Select(rule => rule.Id), ConfigurationRule.Id];

    /// <summary>
    /// The description of a rule in the interface language; <see langword="null"/> for an
    /// unknown rule. <see cref="SecretMatch.Description"/> keeps the English sentence.
    /// </summary>
    public static string? DescribeRule(string ruleId)
    {
        return ruleId switch
        {
            "env_file" => CoreText.SecretRuleEnvFile,
            "ssh_key_file" => CoreText.SecretRuleSshKeyFile,
            "private_key_file" => CoreText.SecretRulePrivateKeyFile,
            "secrets_file" => CoreText.SecretRuleSecretsFile,
            "private_key" => CoreText.SecretRulePrivateKey,
            "aws_access_key" => CoreText.SecretRuleAwsAccessKey,
            "aws_secret_key" => CoreText.SecretRuleAwsSecretKey,
            "github_token" => CoreText.SecretRuleGithubToken,
            "gitlab_token" => CoreText.SecretRuleGitlabToken,
            "slack_token" => CoreText.SecretRuleSlackToken,
            "google_api_key" => CoreText.SecretRuleGoogleApiKey,
            "stripe_key" => CoreText.SecretRuleStripeKey,
            "ai_api_key" => CoreText.SecretRuleAiApiKey,
            "npm_token" => CoreText.SecretRuleNpmToken,
            "azure_storage_key" => CoreText.SecretRuleAzureStorageKey,
            "jwt" => CoreText.SecretRuleJwt,
            "url_credentials" => CoreText.SecretRuleUrlCredentials,
            "connection_string_password" => CoreText.SecretRuleConnectionStringPassword,
            "assigned_secret" => CoreText.SecretRuleAssignedSecret,
            "env_secret" => CoreText.SecretRuleEnvSecret,
            "config_secret" => CoreText.SecretRuleConfigSecret,
            _ => null
        };
    }

    /// <summary>The rules that match the name of the file at <paramref name="relativePath"/> ("/" separated).</summary>
    public static IReadOnlyList<SecretMatch> CheckName(string relativePath)
    {
        ArgumentNullException.ThrowIfNull(relativePath);
        var normalized = relativePath.Replace('\\', '/');
        var name = normalized[(normalized.LastIndexOf('/') + 1)..];
        if (name.Length == 0 || ExampleSuffixes.Any(suffix => name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase)))
        {
            return [];
        }

        if (name.Equals(".env", StringComparison.OrdinalIgnoreCase) ||
            name.StartsWith(".env.", StringComparison.OrdinalIgnoreCase) ||
            name.EndsWith(".env", StringComparison.OrdinalIgnoreCase))
        {
            return [new SecretMatch("env_file", "An environment file (.env); such files usually hold passwords and keys.", null)];
        }

        if (SshKeyNameRegex().IsMatch(name))
        {
            return [new SecretMatch("ssh_key_file", "A private SSH key file.", null)];
        }

        if (PrivateKeyExtensions.Contains(Path.GetExtension(name)))
        {
            return [new SecretMatch("private_key_file", "A key or certificate store file (.pem, .key, .pfx, ...).", null)];
        }

        var isAwsCredentials = name.Equals("credentials", StringComparison.OrdinalIgnoreCase) &&
            normalized.EndsWith(".aws/credentials", StringComparison.OrdinalIgnoreCase);
        if (SecretFileNames.Contains(name) || isAwsCredentials || ClientSecretNameRegex().IsMatch(name))
        {
            return [new SecretMatch("secrets_file", "A file meant for secrets or credentials.", null)];
        }

        return [];
    }

    /// <summary>The content rules that match <paramref name="text"/>, each once, with the first line where it matched.</summary>
    /// <param name="text">The content of the file.</param>
    /// <param name="fileName">The name of the file; a configuration file (YAML, .properties, .ini, ...) is also checked for unquoted values.</param>
    public static IReadOnlyList<SecretMatch> CheckContent(string text, string? fileName = null)
    {
        ArgumentNullException.ThrowIfNull(text);
        List<SecretMatch>? matches = null;
        var isConfiguration = fileName is not null &&
            (ConfigurationExtensions.Contains(Path.GetExtension(fileName)) || CheckName(fileName).Any(match => match.RuleId == "env_file"));
        SecretRule[] rules = isConfiguration ? [.. ContentRules, ConfigurationRule] : ContentRules;
        foreach (var rule in rules)
        {
            if (rule.Literal is not null && !text.Contains(rule.Literal, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (FindFirst(rule, text) is { } index)
            {
                (matches ??= []).Add(new SecretMatch(rule.Id, rule.Description, LineNumberAt(text, index)));
            }
        }

        return (IReadOnlyList<SecretMatch>?)matches ?? [];
    }

    /// <summary>Whether <paramref name="value"/> looks like a real secret rather than a placeholder or a reference.</summary>
    internal static bool LooksLikeRealSecret(string value, bool requireVariety)
    {
        if (value.Length < 4)
        {
            return false;
        }

        if (PlaceholderValues.Contains(value) || value.Distinct().Count() <= 2)
        {
            return false;
        }

        foreach (var word in PlaceholderWords)
        {
            if (value.Contains(word, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        if (value[0] is '$' or '%' or '@' or '#' or '&' or '!' or '{' or '[' or '(' || value.EndsWith('%') || value.EndsWith('}') || value.Contains('\\', StringComparison.Ordinal))
        {
            // A variable, a resource reference, a template or an escape sequence ($VAR, %VAR%, @Resource, {name}, \d+).
            return false;
        }

        if (!requireVariety)
        {
            return true;
        }

        // Code like "password = user.Password", "token = get_token()" or "key = keys[0]" assigns
        // the result of an expression, not a secret.
        if (CodeReferenceRegex().IsMatch(value))
        {
            return false;
        }

        // A secret has digits or symbols; a name of letters alone ("PrivateKeyTypes") is code,
        // unless it is long and mixed like a random token.
        var hasDigitOrSymbol = value.Any(character => !char.IsLetter(character));
        var isMixedCase = value.Any(char.IsLower) && value.Any(char.IsUpper);
        return value.Length >= 8 && (hasDigitOrSymbol || (isMixedCase && value.Length >= 24));
    }

    private static int? FindFirst(SecretRule rule, string text)
    {
        try
        {
            for (var match = rule.Regex.Match(text); match.Success; match = match.NextMatch())
            {
                var value = match.Groups["value"].Success ? match.Groups["value"].Value : match.Value;
                var accepted = rule.Check switch
                {
                    ValueCheck.NotAwsExample => !value.EndsWith("EXAMPLE", StringComparison.Ordinal),
                    ValueCheck.RealSecret => LooksLikeRealSecret(value, requireVariety: false),
                    ValueCheck.RealSecretWithVariety => LooksLikeRealSecret(value, requireVariety: true),
                    _ => true
                };
                if (accepted)
                {
                    return match.Index;
                }
            }
        }
        catch (RegexMatchTimeoutException)
        {
            // A pathological file: the rule is skipped rather than holding up the export.
        }

        return null;
    }

    private static int LineNumberAt(string text, int index)
    {
        var line = 1;
        var span = text.AsSpan(0, index);
        int newLine;
        while ((newLine = span.IndexOf('\n')) >= 0)
        {
            line++;
            span = span[(newLine + 1)..];
        }

        return line;
    }

    private const int TimeoutMilliseconds = 2000;

    // The marker alone (a constant in code that parses keys) is not a key: key data must follow,
    // after line breaks (real or escaped as \n in JSON) and optional "Name: value" headers.
    [GeneratedRegex(@"-----BEGIN (?:[A-Z0-9]+ )*PRIVATE KEY(?: BLOCK)?-----(?:\\n|\r?\n|[ \t])+(?:[A-Za-z-]+:[^\r\n]*(?:\\n|\r?\n))*(?:\\n|\r?\n|[ \t])*[A-Za-z0-9+/=]{4,}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex PrivateKeyRegex();

    [GeneratedRegex(@"(?<![A-Z0-9])(?:AKIA|ASIA|AGPA|AIDA|AROA|ANPA|ANVA|AIPA)[0-9A-Z]{16}(?![A-Z0-9])", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex AwsAccessKeyRegex();

    [GeneratedRegex(@"(?i)aws_?secret_?(?:access_?)?key[""']?\s*(?:[:=]|=>)\s*[""']?(?<value>[A-Za-z0-9/+=]{40})(?![A-Za-z0-9/+=])", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex AwsSecretKeyRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])(?:gh[pousr]_[A-Za-z0-9]{36,255}|github_pat_[A-Za-z0-9_]{60,255})(?![A-Za-z0-9_])", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex GitHubTokenRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])glpat-[A-Za-z0-9_-]{20,}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex GitLabTokenRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])xox[abposr]-[A-Za-z0-9-]{10,}|https://hooks\.slack\.com/services/T[A-Za-z0-9_]+/B[A-Za-z0-9_]+/[A-Za-z0-9_]{8,}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex SlackRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])AIza[0-9A-Za-z_-]{35}(?![A-Za-z0-9_-])", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex GoogleApiKeyRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9])(?:sk|rk)_live_[0-9A-Za-z]{20,}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex StripeRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])sk-(?:proj-|svcacct-|admin-|ant-[a-z]+[0-9]*-)?[A-Za-z0-9_-]{32,}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex AiApiKeyRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_])npm_[A-Za-z0-9]{36}(?![A-Za-z0-9])|_authToken\s*=\s*(?<value>[^\s$""']{20,})", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex NpmTokenRegex();

    [GeneratedRegex(@"AccountKey=[A-Za-z0-9+/]{40,}={0,2}", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeoutMilliseconds)]
    private static partial Regex AzureStorageKeyRegex();

    [GeneratedRegex(@"(?<![A-Za-z0-9_-])eyJ[A-Za-z0-9_-]{8,}\.eyJ[A-Za-z0-9_-]{8,}\.[A-Za-z0-9_-]{8,}", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex JwtRegex();

    [GeneratedRegex(@"\b[a-z][a-z0-9+.-]{1,20}://[^\s/:@'""<>]{1,64}:(?<value>[^\s/@'""<>]{3,128})@[^\s/'""<>@]+", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase, TimeoutMilliseconds)]
    private static partial Regex UrlCredentialsRegex();

    [GeneratedRegex(@"(?i)(?:server|data source|host|address)\s*=[^;\r\n]{1,200};[^\r\n]*?(?<![a-z])(?:password|pwd)\s*=\s*(?<value>[^;""'\s]{4,})", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex ConnectionStringPasswordRegex();

    [GeneratedRegex(@"(?i)(?<![a-z0-9])(?:password|passwd|passphrase|secret|client_?secret|secret_?key|api_?key|apikey|access_?token|auth_?token|refresh_?token|private_?key)[""']?\s*(?::|=|:=|=>)\s*[@$]?[""'](?<value>[^""'\s]{8,200})[""']", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex AssignedSecretRegex();

    // Case-sensitive: environment variables are upper case; "token = next(tokens)" is code.
    [GeneratedRegex(@"(?m)^[ \t]*(?:export[ \t]+)?[A-Z0-9_]*(?:PASSWORD|PASSWD|SECRET|TOKEN|API_?KEY|PRIVATE_?KEY)[A-Z0-9_]*[ \t]*=[ \t]*(?<value>[^\s#""']{8,200})[ \t]*\r?$", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex EnvSecretRegex();

    [GeneratedRegex(@"(?im)^[ \t]*[A-Za-z0-9_.-]*(?:password|passwd|passphrase|secret|token|api[_-]?key|apikey|private[_-]?key)[A-Za-z0-9_.-]*[ \t]*[:=][ \t]*(?<value>[^\s#""']{8,200})[ \t]*\r?$", RegexOptions.CultureInvariant, TimeoutMilliseconds)]
    private static partial Regex ConfigurationSecretRegex();

    [GeneratedRegex(@"^id_(?:rsa|dsa|ecdsa|ed25519)(?:[._-](?!pub$)[^.]*)?$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex SshKeyNameRegex();

    [GeneratedRegex(@"^client_secret.*\.json$", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase)]
    private static partial Regex ClientSecretNameRegex();

    [GeneratedRegex(@"^[A-Za-z_][A-Za-z0-9_]*(?:(?:\.[A-Za-z_][A-Za-z0-9_]*)+(?:\(.*\)|\[.*\])?|\(.*\)|\[.*\])$", RegexOptions.CultureInvariant)]
    private static partial Regex CodeReferenceRegex();

    private enum ValueCheck
    {
        None,
        NotAwsExample,
        RealSecret,
        RealSecretWithVariety
    }

    /// <param name="Literal">Text that every match contains (compared ignoring case): files without it skip the expression.</param>
    private sealed record SecretRule(string Id, string Description, string? Literal, Regex Regex, ValueCheck Check);
}
