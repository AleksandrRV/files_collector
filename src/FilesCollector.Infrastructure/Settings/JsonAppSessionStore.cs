using System.Text.Json;
using System.Text.Json.Nodes;
using FilesCollector.Core;
using FilesCollector.Core.Localization;
using FilesCollector.Core.Rules;
using FilesCollector.Core.Settings;

namespace FilesCollector.Infrastructure.Settings;

/// <summary>
/// <c>settings.json</c> in the local data folder: the session (the last preset, the recent
/// scan roots), the application-wide settings and the quick report.
/// </summary>
/// <remarks>
/// Each change reads the file, changes its own values and writes everything back, so the
/// session and the settings never overwrite each other, and values written by a newer
/// version of the application survive a run of an older one. A file that cannot be read
/// counts as empty. The file is replaced atomically (written under a temporary name first).
/// </remarks>
public sealed class JsonAppSessionStore : IAppSessionStore, IAppSettingsStore, IQuickReportStore
{
    private const string LastPresetIdKey = "LastPresetId";
    private const string RecentRootsKey = "RecentRoots";
    private const string CheckSecretsBeforeExportKey = "CheckSecretsBeforeExport";
    private const string CreateManifestKey = "CreateManifest";
    private const string SaveFileWhenCopyingKey = "SaveFileWhenCopying";
    private const string IncludeReportInArchiveKey = "IncludeReportInArchive";
    private const string PdfMaxPagesKey = "PdfMaxPages";
    private const string PdfAllowColumnsKey = "PdfAllowColumns";
    private const string SearchMatchCaseKey = "SearchMatchCase";
    private const string SearchIncludeFoldersKey = "SearchIncludeFolders";
    private const string SearchShowAbsolutePathsKey = "SearchShowAbsolutePaths";
    private const string LanguageKey = "Language";
    private const string QuickReportKey = "QuickReport";
    private const string QuickReportTextKey = "Text";
    private const string QuickReportModeKey = "Mode";
    private const string QuickReportApplyFiltersKey = "ApplyPresetFilters";
    private const string QuickReportPrefixKey = "Prefix";
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    private readonly IAppPaths _appPaths;
    private readonly object _syncRoot = new();

    public JsonAppSessionStore(IAppPaths appPaths)
    {
        _appPaths = appPaths;
    }

    public Guid? GetLastPresetId()
    {
        lock (_syncRoot)
        {
            return Read()?[LastPresetIdKey] is JsonValue value && value.TryGetValue<string>(out var text) && Guid.TryParse(text, out var id)
                ? id
                : null;
        }
    }

    public void SetLastPresetId(Guid presetId)
    {
        lock (_syncRoot)
        {
            try
            {
                Update(root => root[LastPresetIdKey] = presetId.ToString("D"));
            }
            catch (IOException)
            {
                // The last preset is a convenience; failing to remember it is not an error.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public IReadOnlyList<string> GetRecentRoots()
    {
        lock (_syncRoot)
        {
            if (Read()?[RecentRootsKey] is not JsonArray array)
            {
                return [];
            }

            // Only full paths, each once, at most the limit: the file may have been edited by hand.
            return array
                .Select(node => node is JsonValue value && value.TryGetValue<string>(out var path) ? path : null)
                .Where(path => !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path))
                .Select(path => path!)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Take(IAppSessionStore.MaxRecentRoots)
                .ToList();
        }
    }

    public void SetRecentRoots(IReadOnlyList<string> roots)
    {
        ArgumentNullException.ThrowIfNull(roots);
        lock (_syncRoot)
        {
            try
            {
                Update(root => root[RecentRootsKey] = new JsonArray([.. roots.Take(IAppSessionStore.MaxRecentRoots).Select(path => (JsonNode?)JsonValue.Create(path))]));
            }
            catch (IOException)
            {
                // The list is a convenience; failing to remember it is not an error.
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    public AppSettings LoadSettings()
    {
        lock (_syncRoot)
        {
            var root = Read();
            return new AppSettings
            {
                CreateManifest = ReadFlag(root, CreateManifestKey),
                SaveFileWhenCopying = ReadFlag(root, SaveFileWhenCopyingKey),
                IncludeReportInArchive = ReadFlag(root, IncludeReportInArchiveKey),
                PdfMaxPages = root?[PdfMaxPagesKey] is JsonValue pages && pages.TryGetValue<int>(out var value) && value is >= 1 and <= AppSettings.MaxPdfMaxPages
                    ? value
                    : AppSettings.DefaultPdfMaxPages,
                // On unless stored as false.
                PdfAllowColumns = root?[PdfAllowColumnsKey] is not JsonValue columns || !columns.TryGetValue<bool>(out var allowColumns) || allowColumns,
                SearchMatchCase = ReadFlag(root, SearchMatchCaseKey),
                SearchIncludeFolders = ReadFlag(root, SearchIncludeFoldersKey),
                SearchShowAbsolutePaths = ReadFlag(root, SearchShowAbsolutePathsKey),
                // On unless stored as false.
                CheckSecretsBeforeExport = root?[CheckSecretsBeforeExportKey] is not JsonValue check || !check.TryGetValue<bool>(out var checkSecrets) || checkSecrets,
                // Only a language the application offers; anything else follows Windows.
                Language = root?[LanguageKey] is JsonValue language && language.TryGetValue<string>(out var languageName) && UiCulture.SupportedLanguages.Contains(languageName)
                    ? languageName
                    : UiCulture.SystemLanguage
            };
        }
    }

    public void SaveSettings(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        lock (_syncRoot)
        {
            Update(root =>
            {
                root[CreateManifestKey] = settings.CreateManifest;
                root[SaveFileWhenCopyingKey] = settings.SaveFileWhenCopying;
                root[IncludeReportInArchiveKey] = settings.IncludeReportInArchive;
                root[PdfMaxPagesKey] = settings.PdfMaxPages;
                root[PdfAllowColumnsKey] = settings.PdfAllowColumns;
                root[SearchMatchCaseKey] = settings.SearchMatchCase;
                root[SearchIncludeFoldersKey] = settings.SearchIncludeFolders;
                root[SearchShowAbsolutePathsKey] = settings.SearchShowAbsolutePaths;
                root[CheckSecretsBeforeExportKey] = settings.CheckSecretsBeforeExport;
                root[LanguageKey] = settings.Language;
            });
        }
    }

    public QuickReportState LoadQuickReport()
    {
        lock (_syncRoot)
        {
            if (Read()?[QuickReportKey] is not JsonObject quick)
            {
                return QuickReportState.Default;
            }

            var defaults = QuickReportState.Default;
            return new QuickReportState
            {
                Text = quick[QuickReportTextKey] is JsonValue text && text.TryGetValue<string>(out var value) ? value : defaults.Text,
                // Only the two modes a quick report offers; anything else is the default.
                Mode = quick[QuickReportModeKey] is JsonValue mode && mode.TryGetValue<string>(out var modeName) &&
                    Enum.TryParse<CollectionMode>(modeName, ignoreCase: true, out var parsed) && parsed is CollectionMode.Full or CollectionMode.Signatures
                    ? parsed
                    : defaults.Mode,
                ApplyPresetFilters = quick[QuickReportApplyFiltersKey] is not JsonValue filters || !filters.TryGetValue<bool>(out var apply) || apply,
                Prefix = quick[QuickReportPrefixKey] is JsonValue prefix && prefix.TryGetValue<string>(out var prefixValue) && IsValidPrefix(prefixValue)
                    ? prefixValue
                    : defaults.Prefix
            };
        }
    }

    public void SaveQuickReport(QuickReportState state)
    {
        ArgumentNullException.ThrowIfNull(state);
        lock (_syncRoot)
        {
            Update(root => root[QuickReportKey] = new JsonObject
            {
                [QuickReportTextKey] = state.Text,
                [QuickReportModeKey] = state.Mode.ToString(),
                [QuickReportApplyFiltersKey] = state.ApplyPresetFilters,
                [QuickReportPrefixKey] = state.Prefix
            });
        }
    }

    private static bool IsValidPrefix(string prefix)
    {
        return prefix is QuickReportState.SameAsMainWindowPrefix or QuickReportState.NoPrefix || Guid.TryParse(prefix, out _);
    }

    /// <summary>A setting that is on only when stored as <c>true</c>; anything else is the default (off).</summary>
    private static bool ReadFlag(JsonObject? root, string key)
    {
        return root?[key] is JsonValue value && value.TryGetValue<bool>(out var flag) && flag;
    }

    private string GetPath()
    {
        return Path.Combine(_appPaths.LocalDataDirectory, "settings.json");
    }

    /// <summary>The settings file as an object; null when it is missing or cannot be read.</summary>
    private JsonObject? Read()
    {
        try
        {
            var path = GetPath();
            return File.Exists(path) ? JsonNode.Parse(File.ReadAllText(path)) as JsonObject : null;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private void Update(Action<JsonObject> change)
    {
        var root = Read() ?? [];
        change(root);
        Directory.CreateDirectory(_appPaths.LocalDataDirectory);
        var path = GetPath();
        var temporaryPath = path + ".tmp";
        File.WriteAllText(temporaryPath, root.ToJsonString(WriteOptions), new UTF8Encoding(false));
        File.Move(temporaryPath, path, true);
    }
}
