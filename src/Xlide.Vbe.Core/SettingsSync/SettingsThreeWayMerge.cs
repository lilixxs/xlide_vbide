using System.Text;
using System.Text.Json;

namespace Xlide.Vbe.Core.SettingsSync;

/// <summary>
/// Three-way comparison and conflict resolution engine modeled after FluentRead's driveSync.ts.
/// Compares local, remote, and optional baseline snapshots, expanding map-like domains
/// (customThemes, keybindings, ruleOverrides, snippets) into entry-level items.
/// </summary>
public static class SettingsThreeWayMerge
{
    public const string SideLocal = "local";
    public const string SideRemote = "cloud";
    private static readonly HashSet<string> ExpandableSettingMaps = new(StringComparer.Ordinal)
    {
        SettingsBackupSerializer.KeyCustomThemes, SettingsBackupSerializer.KeyKeybindings,
        SettingsBackupSerializer.KeyRuleOverrides
    };

    /// <summary>
    /// Computes field- and entry-level diffs plus a side-by-side plaintext JSON diff table.
    /// </summary>
    public static MergeDiffResult BuildDiff(
        SettingsBackupEnvelope local,
        SettingsBackupEnvelope remote,
        SettingsBackupEnvelope? baseline = null
    )
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);

        var localFlat = Flatten(local);
        var remoteFlat = Flatten(remote);
        var baseFlat = baseline is not null ? Flatten(baseline) : null;

        var allKeys = new SortedSet<string>(StringComparer.Ordinal);

        foreach (var k in localFlat.Keys) allKeys.Add(k);

        foreach (var k in remoteFlat.Keys) allKeys.Add(k);

        var items = new List<MergeDiffItem>();
        var rows = new List<MergeDiffRow> { new(1, "{", 1, "{", "same", null) };

        var lineLocal = 2;
        var lineRemote = 2;
        var conflicts = 0;

        foreach (var flatKey in allKeys)
        {
            var hasLocal = localFlat.TryGetValue(flatKey, out var localVal);
            var hasRemote = remoteFlat.TryGetValue(flatKey, out var remoteVal);
            var localText = hasLocal ? CanonicalText(localVal) : string.Empty;
            var remoteText = hasRemote ? CanonicalText(remoteVal) : string.Empty;

            if (hasLocal == hasRemote && string.Equals(localText, remoteText, StringComparison.Ordinal))
            {
                continue;
            }

            JsonElement baseVal = default;
            var hasBase = baseFlat is not null && baseFlat.TryGetValue(flatKey, out baseVal);
            var baseText = hasBase ? CanonicalText(baseVal) : string.Empty;

            var localChanged = baseFlat is null
                || hasLocal != hasBase
                || !string.Equals(localText, baseText, StringComparison.Ordinal);
            var remoteChanged = baseFlat is null
                || hasRemote != hasBase
                || !string.Equals(remoteText, baseText, StringComparison.Ordinal);

            string kind;
            string? recommended;

            if (localChanged && remoteChanged)
            {
                if (!hasLocal && hasRemote)
                {
                    kind = "added";
                    recommended = SideRemote;
                }

                else if (hasLocal && !hasRemote)
                {
                    kind = "localOnly";
                    recommended = SideLocal;
                }

                else
                {
                    kind = "conflict";
                    recommended = null;
                    conflicts++;
                }
            }

            else if (remoteChanged)
            {
                kind = !hasLocal ? "added" : "modified";
                recommended = SideRemote;
            }

            else
            {
                kind = !hasRemote ? "localOnly" : "modified";
                recommended = SideLocal;
            }

            var (group, entryName) = ParseFlatKey(flatKey);
            items.Add(
                new MergeDiffItem(
                    Id: flatKey,
                    Path: flatKey,
                    Group: group,
                    EntryName: entryName,
                    Kind: kind,
                    LocalValue: localText,
                    RemoteValue: remoteText,
                    Recommended: recommended
                )
            );

            var rowKind = !hasLocal ? "added" : !hasRemote ? "removed" : "changed";
            var leftLine = hasLocal ? $"  \"{flatKey}\": {localText}" : string.Empty;
            var rightLine = hasRemote ? $"  \"{flatKey}\": {remoteText}" : string.Empty;

            rows.Add(
                new MergeDiffRow(
                    LocalLine: hasLocal ? lineLocal++ : null,
                    LocalText: leftLine,
                    RemoteLine: hasRemote ? lineRemote++ : null,
                    RemoteText: rightLine,
                    Kind: rowKind,
                    ItemId: flatKey
                )
            );
        }

        rows.Add(new MergeDiffRow(lineLocal, "}", lineRemote, "}", "same", null));

        return new MergeDiffResult(Items: items, Rows: rows, ConflictCount: conflicts, IsNoOp: items.Count == 0);
    }

    /// <summary>
    /// Resolves a merge using the user's explicit per-item choices ("local" or "cloud").
    /// Throws if any diff item is left unresolved.
    /// </summary>
    public static SettingsBackupEnvelope Resolve(
        SettingsBackupEnvelope local,
        SettingsBackupEnvelope remote,
        MergeDiffResult diff,
        IReadOnlyDictionary<string, string> choices
    )
    {
        ArgumentNullException.ThrowIfNull(local);
        ArgumentNullException.ThrowIfNull(remote);
        ArgumentNullException.ThrowIfNull(diff);
        ArgumentNullException.ThrowIfNull(choices);

        var localFlat = Flatten(local);
        var remoteFlat = Flatten(remote);
        var mergedFlat = new Dictionary<string, JsonElement>(localFlat, StringComparer.Ordinal);

        foreach (var item in diff.Items)
        {
            if (!choices.TryGetValue(item.Id, out var side) || side is not (SideLocal or SideRemote))
            {
                throw new InvalidOperationException($"Unresolved merge item: {item.Id}");
            }

            if (side == SideLocal)
            {
                if (localFlat.TryGetValue(item.Id, out var lv))
                {
                    mergedFlat[item.Id] = lv.Clone();
                }

                else
                {
                    mergedFlat.Remove(item.Id);
                }
            }

            else
            {
                if (remoteFlat.TryGetValue(item.Id, out var rv))
                {
                    mergedFlat[item.Id] = rv.Clone();
                }

                else
                {
                    mergedFlat.Remove(item.Id);
                }
            }
        }

        return Unflatten(mergedFlat, local.Scope);
    }

    private static Dictionary<string, JsonElement> Flatten(SettingsBackupEnvelope envelope)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var (key, val) in envelope.Settings)
        {
            if (ExpandableSettingMaps.Contains(key) && val.ValueKind == JsonValueKind.Object)
            {
                foreach (var child in val.EnumerateObject())
                {
                    result[$"{key}.{child.Name}"] = child.Value.Clone();
                }
            }

            else
            {
                result[key] = val.Clone();
            }
        }

        foreach (var (uiKey, uiVal) in envelope.UiState)
        {
            if (uiKey == SettingsBackupSerializer.UiKeySnippets && uiVal.ValueKind == JsonValueKind.Object)
            {
                foreach (var child in uiVal.EnumerateObject())
                {
                    result[$"uiState.{uiKey}.{child.Name}"] = child.Value.Clone();
                }
            }

            else
            {
                result[$"uiState.{uiKey}"] = uiVal.Clone();
            }
        }

        return result;
    }

    private static SettingsBackupEnvelope Unflatten(Dictionary<string, JsonElement> flat, SettingsSyncScope scope)
    {
        var settings = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var uiState = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        var groupedSettingMaps = new Dictionary<string, Dictionary<string, JsonElement>>(StringComparer.Ordinal);
        var snippetsMap = new Dictionary<string, JsonElement>(StringComparer.Ordinal);

        foreach (var (flatKey, val) in flat)
        {
            if (flatKey.StartsWith("uiState.snippets.", StringComparison.Ordinal))
            {
                var name = flatKey["uiState.snippets.".Length..];
                snippetsMap[name] = val.Clone();
                continue;
            }

            if (flatKey.StartsWith("uiState.", StringComparison.Ordinal))
            {
                var uiKey = flatKey["uiState.".Length..];
                uiState[uiKey] = val.Clone();
                continue;
            }

            var matchedMap = ExpandableSettingMaps.FirstOrDefault(
                m => flatKey.StartsWith(m + ".", StringComparison.Ordinal)
            );

            if (matchedMap is not null)
            {
                var entryKey = flatKey[(matchedMap.Length + 1)..];

                if (!groupedSettingMaps.TryGetValue(matchedMap, out var bucket))
                {
                    bucket = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
                    groupedSettingMaps[matchedMap] = bucket;
                }

                bucket[entryKey] = val.Clone();
                continue;
            }

            settings[flatKey] = val.Clone();
        }

        foreach (var (mapKey, entries) in groupedSettingMaps)
        {
            settings[mapKey] = BuildObjectElement(entries);
        }

        if (snippetsMap.Count > 0)
        {
            uiState[SettingsBackupSerializer.UiKeySnippets] = BuildObjectElement(snippetsMap);
        }

        return new SettingsBackupEnvelope
        {
            Format = SettingsBackupEnvelope.ExpectedFormat,
            SchemaVersion = SettingsBackupEnvelope.CurrentSchemaVersion,
            ExportedAt = DateTimeOffset.UtcNow.ToString("O", System.Globalization.CultureInfo.InvariantCulture),
            Scope = scope,
            Settings = settings,
            UiState = uiState
        };
    }

    private static JsonElement BuildObjectElement(Dictionary<string, JsonElement> entries)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();

            foreach (var key in entries.Keys.OrderBy(static k => k, StringComparer.Ordinal))
            {
                writer.WritePropertyName(key);
                entries[key].WriteTo(writer);
            }

            writer.WriteEndObject();
        }

        using var doc = JsonDocument.Parse(stream.ToArray());
        return doc.RootElement.Clone();
    }

    private static (string Group, string? EntryName) ParseFlatKey(string flatKey)
    {
        if (flatKey.StartsWith("uiState.snippets.", StringComparison.Ordinal))
        {
            return ("snippets", flatKey["uiState.snippets.".Length..]);
        }

        if (flatKey.StartsWith("uiState.", StringComparison.Ordinal))
        {
            return (flatKey["uiState.".Length..], null);
        }

        foreach (var map in ExpandableSettingMaps)
        {
            if (flatKey.StartsWith(map + ".", StringComparison.Ordinal))
            {
                return (map, flatKey[(map.Length + 1)..]);
            }
        }

        return (flatKey, null);
    }

    private static string CanonicalText(JsonElement element)
    {
        using var stream = new MemoryStream();

        using (var writer = new Utf8JsonWriter(stream))
        {
            WriteCanonical(writer, element);
        }

        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static void WriteCanonical(Utf8JsonWriter writer, JsonElement element)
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
                    WriteCanonical(writer, prop.Value);
                }

                writer.WriteEndObject();
                break;

            case JsonValueKind.Array:
                writer.WriteStartArray();

                foreach (var item in element.EnumerateArray())
                {
                    WriteCanonical(writer, item);
                }

                writer.WriteEndArray();
                break;

            default:
                element.WriteTo(writer);
                break;
        }
    }
}
