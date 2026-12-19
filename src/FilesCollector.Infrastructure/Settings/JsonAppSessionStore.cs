using System.Text.Json;
using System.Text.Json.Nodes;
using FilesCollector.Core;
using FilesCollector.Core.Settings;

namespace FilesCollector.Infrastructure.Settings;

/// <summary>
/// <c>settings.json</c> in the local data folder: the session (the last preset) and the
/// application-wide settings.
/// </summary>
/// <remarks>
/// Each change reads the file, changes its own values and writes everything back, so the
/// session and the settings never overwrite each other, and values written by a newer
/// version of the application survive a run of an older one. A file that cannot be read
/// counts as empty. The file is replaced atomically (written under a temporary name first).
/// </remarks>
public sealed class JsonAppSessionStore : IAppSessionStore, IAppSettingsStore
{
    private const string LastPresetIdKey = "LastPresetId";
    private const string CreateManifestKey = "CreateManifest";
    private const string SaveFileWhenCopyingKey = "SaveFileWhenCopying";
    private const string IncludeReportInArchiveKey = "IncludeReportInArchive";
    private const string PdfMaxPagesKey = "PdfMaxPages";
    private const string PdfAllowColumnsKey = "PdfAllowColumns";
    private const string SearchMatchCaseKey = "SearchMatchCase";
    private const string SearchIncludeFoldersKey = "SearchIncludeFolders";
    private const string SearchShowAbsolutePathsKey = "SearchShowAbsolutePaths";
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
                SearchShowAbsolutePaths = ReadFlag(root, SearchShowAbsolutePathsKey)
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
            });
        }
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
