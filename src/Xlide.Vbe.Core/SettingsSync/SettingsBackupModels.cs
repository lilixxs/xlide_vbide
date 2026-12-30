using System.Text.Json;
using System.Text.Json.Serialization;

namespace Xlide.Vbe.Core.SettingsSync;

/// <summary>
/// Controls which optional preference domains are included in exports and cloud sync snapshots.
/// Core editor settings are always included.
/// </summary>
public sealed record SettingsSyncScope
{
    [JsonPropertyName("customThemes")]
    public bool CustomThemes { get; set; } = true;

    [JsonPropertyName("keybindings")]
    public bool Keybindings { get; set; } = true;

    [JsonPropertyName("toolbar")]
    public bool Toolbar { get; set; } = true;

    [JsonPropertyName("ruleOverrides")]
    public bool RuleOverrides { get; set; }

    [JsonPropertyName("snippets")]
    public bool Snippets { get; set; } = true;

    [JsonPropertyName("paneLayout")]
    public bool PaneLayout { get; set; }

    public static SettingsSyncScope Default => new();
}

/// <summary>
/// Versioned portable backup envelope written by local JSON export and cloud sync.
/// Machine-specific keys (projects.ignored, api.enabled, sync.engine, window bounds, sync.json)
/// and connection credentials are never included.
/// </summary>
public sealed record SettingsBackupEnvelope
{
    public const string ExpectedFormat = "xlide-settings-backup";
    public const int CurrentSchemaVersion = 1;

    [JsonPropertyName("format")]
    public string Format { get; set; } = ExpectedFormat;

    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = CurrentSchemaVersion;

    [JsonPropertyName("exportedAt")]
    public string ExportedAt { get; set; } = string.Empty;

    [JsonPropertyName("scope")]
    public SettingsSyncScope Scope { get; set; } = SettingsSyncScope.Default;

    [JsonPropertyName("settings")]
    public Dictionary<string, JsonElement> Settings { get; set; } = new(StringComparer.Ordinal);

    [JsonPropertyName("uiState")]
    public Dictionary<string, JsonElement> UiState { get; set; } = new(StringComparer.Ordinal);
}

/// <summary>
/// Authenticated AES-256-GCM envelope used when cloud sync encryption is enabled.
/// </summary>
public sealed record EncryptedSyncEnvelope
{
    public const string ExpectedFormat = "xlide-settings-encrypted";
    public const int CurrentVersion = 1;

    [JsonPropertyName("format")]
    public string Format { get; set; } = ExpectedFormat;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    [JsonPropertyName("kdf")]
    public string Kdf { get; set; } = "pbkdf2-sha256";

    [JsonPropertyName("iterations")]
    public int Iterations { get; set; } = 600_000;

    [JsonPropertyName("salt")]
    public string Salt { get; set; } = string.Empty;

    [JsonPropertyName("iv")]
    public string Iv { get; set; } = string.Empty;

    [JsonPropertyName("ciphertext")]
    public string Ciphertext { get; set; } = string.Empty;

    [JsonPropertyName("tag")]
    public string Tag { get; set; } = string.Empty;
}

/// <summary>
/// Local-only WebDAV connection and sync state persisted in settings-sync.json.
/// Secrets are stored as DPAPI-protected Base64 strings, never in plaintext.
/// </summary>
public sealed record WebDavBackendState
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("username")]
    public string Username { get; set; } = string.Empty;

    [JsonPropertyName("protectedPassword")]
    public string ProtectedPassword { get; set; } = string.Empty;

    [JsonPropertyName("allowInsecureHttp")]
    public bool AllowInsecureHttp { get; set; }

    [JsonPropertyName("connectionRevision")]
    public string ConnectionRevision { get; set; } = string.Empty;

    [JsonPropertyName("lastSyncedAt")]
    public string? LastSyncedAt { get; set; }

    [JsonPropertyName("lastRemoteVersion")]
    public string? LastRemoteVersion { get; set; }

    [JsonPropertyName("baselineJson")]
    public string? BaselineJson { get; set; }

    [JsonPropertyName("cloudExists")]
    public bool CloudExists { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "idle";

    [JsonPropertyName("lastError")]
    public string? LastError { get; set; }

    [JsonPropertyName("consecutiveFailures")]
    public int ConsecutiveFailures { get; set; }

    [JsonPropertyName("nextRetryAt")]
    public string? NextRetryAt { get; set; }

    [JsonPropertyName("remoteCommitPendingLocalSync")]
    public bool RemoteCommitPendingLocalSync { get; set; }

    public bool IsConfigured =>
        !string.IsNullOrWhiteSpace(Url)
        && !string.IsNullOrWhiteSpace(Username)
        && !string.IsNullOrWhiteSpace(ProtectedPassword);
}

/// <summary>
/// Local-only GitHub Secret Gist connection and sync state persisted in settings-sync.json.
/// </summary>
public sealed record GitHubGistBackendState
{
    [JsonPropertyName("protectedToken")]
    public string ProtectedToken { get; set; } = string.Empty;

    [JsonPropertyName("gistId")]
    public string GistId { get; set; } = string.Empty;

    [JsonPropertyName("connectionRevision")]
    public string ConnectionRevision { get; set; } = string.Empty;

    [JsonPropertyName("lastSyncedAt")]
    public string? LastSyncedAt { get; set; }

    [JsonPropertyName("lastRemoteVersion")]
    public string? LastRemoteVersion { get; set; }

    [JsonPropertyName("baselineJson")]
    public string? BaselineJson { get; set; }

    [JsonPropertyName("cloudExists")]
    public bool CloudExists { get; set; }

    [JsonPropertyName("status")]
    public string Status { get; set; } = "idle";

    [JsonPropertyName("lastError")]
    public string? LastError { get; set; }

    [JsonPropertyName("scopeWarning")]
    public string? ScopeWarning { get; set; }

    [JsonPropertyName("consecutiveFailures")]
    public int ConsecutiveFailures { get; set; }

    [JsonPropertyName("nextRetryAt")]
    public string? NextRetryAt { get; set; }

    [JsonPropertyName("remoteCommitPendingLocalSync")]
    public bool RemoteCommitPendingLocalSync { get; set; }

    public bool IsConfigured => !string.IsNullOrWhiteSpace(ProtectedToken);
}

/// <summary>
/// Root document stored in settings-sync.json (isolated from VBA source sync.json).
/// </summary>
public sealed record SettingsSyncDocument
{
    public const string BackendWebDav = "webdav";
    public const string BackendGist = "gist";

    [JsonPropertyName("activeBackend")]
    public string ActiveBackend { get; set; } = BackendWebDav;

    [JsonPropertyName("scope")]
    public SettingsSyncScope Scope { get; set; } = SettingsSyncScope.Default;

    [JsonPropertyName("encryptionEnabled")]
    public bool EncryptionEnabled { get; set; }

    [JsonPropertyName("protectedPassphrase")]
    public string ProtectedPassphrase { get; set; } = string.Empty;

    [JsonPropertyName("autoSyncEnabled")]
    public bool AutoSyncEnabled { get; set; }

    [JsonPropertyName("autoSyncIntervalMinutes")]
    public int AutoSyncIntervalMinutes { get; set; } = 60;

    [JsonPropertyName("webdav")]
    public WebDavBackendState WebDav { get; set; } = new();

    [JsonPropertyName("gist")]
    public GitHubGistBackendState Gist { get; set; } = new();

    public SettingsSyncDocument Normalized()
    {
        var backend = ActiveBackend is BackendWebDav or BackendGist ? ActiveBackend : BackendWebDav;
        var interval = AutoSyncIntervalMinutes is 30 or 60 or 360 or 1440 ? AutoSyncIntervalMinutes : 60;
        return this with
        {
            ActiveBackend = backend,
            Scope = Scope ?? SettingsSyncScope.Default,
            AutoSyncIntervalMinutes = interval,
            WebDav = WebDav ?? new WebDavBackendState(),
            Gist = Gist ?? new GitHubGistBackendState()
        };
    }

    public static SettingsSyncDocument Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return new SettingsSyncDocument();
        }

        try
        {
            var parsed = JsonSerializer.Deserialize(raw, SettingsSyncJsonContext.Default.SettingsSyncDocument);
            return (parsed ?? new SettingsSyncDocument()).Normalized();
        }
        catch (JsonException)
        {
            return new SettingsSyncDocument();
        }
    }

    public string ToJson() =>
        JsonSerializer.Serialize(Normalized(), SettingsSyncJsonContext.Default.SettingsSyncDocument);
}

/// <summary>
/// One field- or entry-level difference produced by the three-way merge engine.
/// </summary>
public sealed record MergeDiffItem(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("path")] string Path,
    [property: JsonPropertyName("group")] string Group,
    [property: JsonPropertyName("entryName")] string? EntryName,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("localValue")] string LocalValue,
    [property: JsonPropertyName("remoteValue")] string RemoteValue,
    [property: JsonPropertyName("recommended")] string? Recommended
);

/// <summary>
/// One row in the two-column plaintext Git-style diff preview.
/// </summary>
public sealed record MergeDiffRow(
    [property: JsonPropertyName("localLine")] int? LocalLine,
    [property: JsonPropertyName("localText")] string LocalText,
    [property: JsonPropertyName("remoteLine")] int? RemoteLine,
    [property: JsonPropertyName("remoteText")] string RemoteText,
    [property: JsonPropertyName("kind")] string Kind,
    [property: JsonPropertyName("itemId")] string? ItemId
);

/// <summary>
/// Complete result of comparing local, remote, and optional baseline snapshots.
/// </summary>
public sealed record MergeDiffResult(
    [property: JsonPropertyName("items")] IReadOnlyList<MergeDiffItem> Items,
    [property: JsonPropertyName("rows")] IReadOnlyList<MergeDiffRow> Rows,
    [property: JsonPropertyName("conflictCount")] int ConflictCount,
    [property: JsonPropertyName("isNoOp")] bool IsNoOp
);

[JsonSourceGenerationOptions(WriteIndented = true)]
[JsonSerializable(typeof(SettingsSyncScope))]
[JsonSerializable(typeof(SettingsBackupEnvelope))]
[JsonSerializable(typeof(EncryptedSyncEnvelope))]
[JsonSerializable(typeof(WebDavBackendState))]
[JsonSerializable(typeof(GitHubGistBackendState))]
[JsonSerializable(typeof(SettingsSyncDocument))]
[JsonSerializable(typeof(MergeDiffItem))]
[JsonSerializable(typeof(MergeDiffRow))]
[JsonSerializable(typeof(MergeDiffResult))]
[JsonSerializable(typeof(Dictionary<string, JsonElement>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
public sealed partial class SettingsSyncJsonContext : JsonSerializerContext;
