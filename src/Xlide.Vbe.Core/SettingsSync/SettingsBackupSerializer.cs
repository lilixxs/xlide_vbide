using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Xlide.Vbe.Core.Editor;

namespace Xlide.Vbe.Core.SettingsSync;

/// <summary>
/// Projects portable XLIDE settings and UI state into a validated backup envelope,
/// and applies merged snapshots back without touching excluded local-only keys.
/// </summary>
public static class SettingsBackupSerializer
{
    public const int MaxBackupBytes = 2 * 1024 * 1024;
    public const int MaxUiStateEntryChars = 65_536;

    /// <summary>
    /// Keys in settings.json that are machine-specific, security-sensitive, or deprecated
    /// and therefore never exported or imported.
    /// </summary>
    public static readonly IReadOnlySet<string> ExcludedSettingsKeys = new HashSet<string>(StringComparer.Ordinal)
    {
        "projects.ignored", "api.enabled", "sync.engine", "language.welcomeDismissed", "codeStyle.welcomeDismissed",
        "explorer.pinPersonalToBottom", "format.useTabs", "format.canonicalKeywords"
    };
    public const string KeyCustomThemes = "appearance.customThemes";
    public const string KeyKeybindings = "editor.keybindings";
    public const string KeyToolbar = "toolbar.pinnedCommands";
    public const string KeyRuleOverrides = "analysis.ruleSeverityOverrides";
    public const string UiKeySnippets = "snippets";
    public const string UiKeyPaneLayout = "paneLayout";

    /// <summary>
    /// Creates a normalized portable backup envelope according to the selected scope.
    /// </summary>
    public static SettingsBackupEnvelope CreateSnapshot(
        ProductSettings settings,
        IReadOnlyDictionary<string, string>? uiState,
        SettingsSyncScope? scope,
        DateTimeOffset? exportedAt = null
    )
    {
        ArgumentNullException.ThrowIfNull(settings);
        var activeScope = scope ?? SettingsSyncScope.Default;
        var normalized = settings.Normalized();
        var exportedSettings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        using (var doc = JsonDocument.Parse(normalized.ToJson()))
        {
            foreach (var prop in doc.RootElement.EnumerateObject())
            {
                if (!ShouldIncludeSettingKey(prop.Name, activeScope))
                {
                    continue;
                }

                exportedSettings[prop.Name] = prop.Value.Clone();
            }
        }

        var exportedUi = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        if (uiState is not null)
        {
            if (activeScope.Snippets && uiState.TryGetValue(UiKeySnippets, out var snippetsRaw))
            {
                TryAddValidUiObject(exportedUi, UiKeySnippets, snippetsRaw);
            }

            if (activeScope.PaneLayout && uiState.TryGetValue(UiKeyPaneLayout, out var layoutRaw))
            {
                TryAddValidUiObject(exportedUi, UiKeyPaneLayout, layoutRaw);
            }
        }

        return new SettingsBackupEnvelope
        {
            Format = SettingsBackupEnvelope.ExpectedFormat,
            SchemaVersion = SettingsBackupEnvelope.CurrentSchemaVersion,
            ExportedAt = (exportedAt ?? DateTimeOffset.UtcNow).ToString("O", CultureInfo.InvariantCulture),
            Scope = activeScope,
            Settings = exportedSettings,
            UiState = exportedUi
        };
    }

    public static string SerializeEnvelope(SettingsBackupEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        return JsonSerializer.Serialize(envelope, SettingsSyncJsonContext.Default.SettingsBackupEnvelope);
    }

    /// <summary>
    /// Validates and parses an imported or remote plaintext backup JSON into a normalized envelope.
    /// Accepts versioned xlide-settings-backup v1 envelopes and plain settings.json objects.
    /// </summary>
    public static SettingsBackupEnvelope ParseAndValidate(string rawJson, SettingsSyncScope? filterScope = null)
    {
        if (string.IsNullOrWhiteSpace(rawJson))
        {
            throw new FormatException("Backup JSON is empty.");
        }

        if (Encoding.UTF8.GetByteCount(rawJson) > MaxBackupBytes)
        {
            throw new FormatException("Backup JSON exceeds the 2 MiB size limit.");
        }

        JsonDocument doc;

        try
        {
            doc = JsonDocument.Parse(rawJson);
        }

        catch (JsonException ex)
        {
            throw new FormatException("Backup JSON is not valid JSON.", ex);
        }

        using (doc)
        {
            var root = doc.RootElement;

            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new FormatException("Backup JSON root must be an object.");
            }

            if (root.TryGetProperty("format", out var formatProp))
            {
                var format = formatProp.ValueKind == JsonValueKind.String ? formatProp.GetString() : null;

                if (!string.Equals(format, SettingsBackupEnvelope.ExpectedFormat, StringComparison.Ordinal))
                {
                    throw new FormatException("Unsupported backup format.");
                }

                if (
                    !root.TryGetProperty("schemaVersion", out var versionProp)
                    || versionProp.ValueKind != JsonValueKind.Number
                    || !versionProp.TryGetInt32(out var version)
                    || version != SettingsBackupEnvelope.CurrentSchemaVersion
                )
                {
                    throw new FormatException("Unsupported backup schema version.");
                }

                var declaredScope = SettingsSyncScope.Default;

                if (root.TryGetProperty("scope", out var scopeProp) && scopeProp.ValueKind == JsonValueKind.Object)
                {
                    declaredScope = JsonSerializer.Deserialize(
                        scopeProp.GetRawText(),
                        SettingsSyncJsonContext.Default.SettingsSyncScope
                    )
                        ?? SettingsSyncScope.Default;
                }

                var effectiveScope = filterScope ?? declaredScope;
                var rawSettings = root.TryGetProperty("settings", out var settingsProp)
                    && settingsProp.ValueKind == JsonValueKind.Object
                    ? settingsProp
                    : throw new FormatException("Backup JSON is missing a valid settings object.");

                var cleanSettings = ExtractNormalizedSettings(rawSettings, effectiveScope);
                var cleanUi = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

                if (root.TryGetProperty("uiState", out var uiProp) && uiProp.ValueKind == JsonValueKind.Object)
                {
                    if (
                        effectiveScope.Snippets
                        && uiProp.TryGetProperty(UiKeySnippets, out var sn)
                        && sn.ValueKind == JsonValueKind.Object
                    )
                    {
                        TryAddValidUiObject(cleanUi, UiKeySnippets, sn.GetRawText());
                    }

                    if (
                        effectiveScope.PaneLayout
                        && uiProp.TryGetProperty(UiKeyPaneLayout, out var pl)
                        && pl.ValueKind == JsonValueKind.Object
                    )
                    {
                        TryAddValidUiObject(cleanUi, UiKeyPaneLayout, pl.GetRawText());
                    }
                }

                var exportedAt = root.TryGetProperty("exportedAt", out var expProp)
                    && expProp.ValueKind == JsonValueKind.String
                    ? expProp.GetString() ?? string.Empty
                    : string.Empty;

                return new SettingsBackupEnvelope
                {
                    Format = SettingsBackupEnvelope.ExpectedFormat,
                    SchemaVersion = SettingsBackupEnvelope.CurrentSchemaVersion,
                    ExportedAt = exportedAt,
                    Scope = effectiveScope,
                    Settings = cleanSettings,
                    UiState = cleanUi
                };
            }

            // Fallback: accept a raw settings.json object if it contains at least one recognized key.
            var fallbackScope = filterScope ?? SettingsSyncScope.Default;
            var fallbackSettings = ExtractNormalizedSettings(root, fallbackScope);

            if (fallbackSettings.Count == 0)
            {
                throw new FormatException("JSON does not contain recognized XLIDE settings.");
            }

            return new SettingsBackupEnvelope
            {
                Format = SettingsBackupEnvelope.ExpectedFormat,
                SchemaVersion = SettingsBackupEnvelope.CurrentSchemaVersion,
                ExportedAt = string.Empty,
                Scope = fallbackScope,
                Settings = fallbackSettings,
                UiState = new Dictionary<string, JsonElement>(StringComparer.Ordinal)
            };
        }
    }

    /// <summary>
    /// Computes a stable SHA-256 fingerprint over settings and uiState (ignoring exportedAt).
    /// </summary>
    public static string ComputeFingerprint(SettingsBackupEnvelope envelope)
    {
        ArgumentNullException.ThrowIfNull(envelope);
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            writer.WritePropertyName("settings");
            WriteSortedObject(writer, envelope.Settings);
            writer.WritePropertyName("uiState");
            WriteSortedObject(writer, envelope.UiState);
            writer.WriteEndObject();
        }

        var hash = SHA256.HashData(stream.ToArray());
        return Convert
            .ToHexString(hash)
            .ToLowerInvariant();
    }

    /// <summary>
    /// Applies a merged portable envelope onto the current ProductSettings, preserving all
    /// machine-local keys and any optional sections excluded by scope.
    /// </summary>
    public static ProductSettings ApplyToSettings(ProductSettings current, SettingsBackupEnvelope merged)
    {
        ArgumentNullException.ThrowIfNull(current);
        ArgumentNullException.ThrowIfNull(merged);

        using var currentDoc = JsonDocument.Parse(
            current
                .Normalized()
                .ToJson()
        );
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            var written = new HashSet<string>(StringComparer.Ordinal);

            foreach (var prop in currentDoc.RootElement.EnumerateObject())
            {
                if (ExcludedSettingsKeys.Contains(prop.Name))
                {
                    prop.WriteTo(writer);
                    written.Add(prop.Name);
                    continue;
                }

                if (merged.Settings.TryGetValue(prop.Name, out var replacement))
                {
                    writer.WritePropertyName(prop.Name);
                    replacement.WriteTo(writer);
                    written.Add(prop.Name);
                    continue;
                }

                // Preserve existing value if this key was not part of the merged snapshot.
                prop.WriteTo(writer);
                written.Add(prop.Name);
            }

            foreach (var kv in merged.Settings)
            {
                if (written.Contains(kv.Key) || ExcludedSettingsKeys.Contains(kv.Key))
                {
                    continue;
                }

                writer.WritePropertyName(kv.Key);
                kv.Value.WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        var parsed = ProductSettings.Parse(Encoding.UTF8.GetString(stream.ToArray()));
        // Double-guard local-only properties so they can never be altered by an import.
        return parsed with
        {
            IgnoredProjects = current.IgnoredProjects,
            ApiEnabled = current.ApiEnabled,
            SyncEngine = current.SyncEngine,
            LanguageWelcomeDismissed = current.LanguageWelcomeDismissed,
            CodeStyleWelcomeDismissed = current.CodeStyleWelcomeDismissed
        };
    }

    public static bool ShouldIncludeSettingKey(string key, SettingsSyncScope scope)
    {
        if (ExcludedSettingsKeys.Contains(key))
        {
            return false;
        }

        return key switch
        {
            KeyCustomThemes => scope.CustomThemes,
            KeyKeybindings => scope.Keybindings,
            KeyToolbar => scope.Toolbar,
            KeyRuleOverrides => scope.RuleOverrides,
            _ => true
        };
    }

    private static Dictionary<string, JsonElement> ExtractNormalizedSettings(
        JsonElement rawSettings,
        SettingsSyncScope scope
    )
    {
        // Build a clean JSON containing only allowed keys present in the input, then round-trip
        // through ProductSettings.Parse -> Normalized() to enforce all domain bounds and types.
        var presentKeys = new HashSet<string>(StringComparer.Ordinal);
        using var filteredStream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(filteredStream))
        {
            writer.WriteStartObject();

            foreach (var prop in rawSettings.EnumerateObject())
            {
                if (!ShouldIncludeSettingKey(prop.Name, scope))
                {
                    continue;
                }

                prop.WriteTo(writer);
                presentKeys.Add(prop.Name);
            }

            writer.WriteEndObject();
        }

        var normalized = ProductSettings
            .Parse(Encoding.UTF8.GetString(filteredStream.ToArray()))
            .Normalized();
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        using var normalizedDoc = JsonDocument.Parse(normalized.ToJson());

        foreach (var prop in normalizedDoc.RootElement.EnumerateObject())
        {
            if (presentKeys.Contains(prop.Name) && ShouldIncludeSettingKey(prop.Name, scope))
            {
                result[prop.Name] = prop.Value.Clone();
            }
        }

        return result;
    }

    private static void TryAddValidUiObject(Dictionary<string, JsonElement> target, string key, string rawJson)
    {
        if (string.IsNullOrWhiteSpace(rawJson) || rawJson.Length > MaxUiStateEntryChars)
        {
            return;
        }

        try
        {
            using var doc = JsonDocument.Parse(rawJson);

            if (doc.RootElement.ValueKind == JsonValueKind.Object)
            {
                target[key] = doc.RootElement.Clone();
            }
        }

        catch (JsonException)
        {
            // Ignore malformed UI state entries instead of failing the entire backup.
        }
    }

    private static void WriteSortedObject(Utf8JsonWriter writer, Dictionary<string, JsonElement> map)
    {
        writer.WriteStartObject();

        foreach (var key in map.Keys.OrderBy(static k => k, StringComparer.Ordinal))
        {
            writer.WritePropertyName(key);
            WriteCanonicalElement(writer, map[key]);
        }

        writer.WriteEndObject();
    }

    private static void WriteCanonicalElement(Utf8JsonWriter writer, JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();

                foreach (var prop in element
                    .EnumerateObject()
                    .OrderBy(static p => p.Name, StringComparer.Ordinal))
                {
                    writer.WritePropertyName(prop.Name);
                    WriteCanonicalElement(writer, prop.Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();

                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonicalElement(writer, item);
                }

                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
