using System.Text.Json;
using Xlide.Vbe.Core.Editor;
using Xlide.Vbe.Core.SettingsSync;
using Xunit;

namespace Xlide.Vbe.Core.Tests;

public sealed class SettingsSyncTests
{
    [Fact]
    public void SnapshotExcludesMachineLocalKeysAndRespectsScope()
    {
        var settings = new ProductSettings
        {
            VimMode = true,
            FormatIndentSize = 2,
            ApiEnabled = true,
            IgnoredProjects = [@"C:\secret\book.xlsm"],
            SyncEngine = "git",
            LanguageWelcomeDismissed = true,
            CodeStyleWelcomeDismissed = true,
            EditorKeybindings = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["format.document"] = "Ctrl+Alt+F"
            },
            CustomThemes = new Dictionary<string, CustomThemeDefinition>(StringComparer.Ordinal)
            {
                ["nord"] = new CustomThemeDefinition
                {
                    Name = "Nord",
                    Base = "dark",
                    Accent = "#88c0d0"
                }
            },
            AnalysisRuleSeverityOverrides = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["VBA001"] = "off"
            }
        };

        var uiState = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["snippets"] = """{"err":{"body":"On Error GoTo ErrHandler"}}""",
            ["paneLayout"] = """{"right":{"width":320}}"""
        };

        var scope = new SettingsSyncScope
        {
            CustomThemes = true,
            Keybindings = false,
            Toolbar = true,
            RuleOverrides = false,
            Snippets = true,
            PaneLayout = false
        };

        var envelope = SettingsBackupSerializer.CreateSnapshot(settings, uiState, scope);

        Assert.Equal(SettingsBackupEnvelope.ExpectedFormat, envelope.Format);
        Assert.Equal(SettingsBackupEnvelope.CurrentSchemaVersion, envelope.SchemaVersion);
        Assert.True(envelope.Settings.ContainsKey("editor.vimMode"));
        Assert.True(envelope.Settings.ContainsKey("appearance.customThemes"));
        Assert.False(envelope.Settings.ContainsKey("editor.keybindings"));
        Assert.False(envelope.Settings.ContainsKey("analysis.ruleSeverityOverrides"));
        Assert.False(envelope.Settings.ContainsKey("projects.ignored"));
        Assert.False(envelope.Settings.ContainsKey("api.enabled"));
        Assert.False(envelope.Settings.ContainsKey("sync.engine"));
        Assert.False(envelope.Settings.ContainsKey("language.welcomeDismissed"));
        Assert.False(envelope.Settings.ContainsKey("codeStyle.welcomeDismissed"));
        Assert.True(envelope.UiState.ContainsKey("snippets"));
        Assert.False(envelope.UiState.ContainsKey("paneLayout"));
    }

    [Fact]
    public void ApplyToSettingsPreservesLocalOnlyFieldsEvenIfPayloadContainsThem()
    {
        var current = new ProductSettings
        {
            VimMode = false,
            ApiEnabled = true,
            IgnoredProjects = [@"D:\work\private.xlsm"],
            SyncEngine = "git",
            LanguageWelcomeDismissed = true,
            CodeStyleWelcomeDismissed = true
        };

        var maliciousJson = """
            {
              "format": "xlide-settings-backup",
              "schemaVersion": 1,
              "settings": {
                "editor.vimMode": true,
                "api.enabled": false,
                "projects.ignored": ["C:\\other.xlsm"],
                "sync.engine": "folder",
                "codeStyle.welcomeDismissed": false
              },
              "uiState": {}
            }
            """;

        var parsed = SettingsBackupSerializer.ParseAndValidate(maliciousJson);
        var applied = SettingsBackupSerializer.ApplyToSettings(current, parsed);

        Assert.True(applied.VimMode);
        Assert.True(applied.ApiEnabled);
        Assert.Equal([@"D:\work\private.xlsm"], applied.IgnoredProjects);
        Assert.Equal("git", applied.SyncEngine);
        Assert.True(applied.LanguageWelcomeDismissed);
        Assert.True(applied.CodeStyleWelcomeDismissed);
    }

    [Fact]
    public void ParseAndValidateRejectsOversizedOrInvalidFormat()
    {
        Assert.Throws<FormatException>(() => SettingsBackupSerializer.ParseAndValidate("not json"));
        Assert.Throws<FormatException>(
            () => SettingsBackupSerializer.ParseAndValidate("""{"format":"other","schemaVersion":1,"settings":{}}""")
        );
        Assert.Throws<FormatException>(
            () => SettingsBackupSerializer.ParseAndValidate(
                """{"format":"xlide-settings-backup","schemaVersion":99,"settings":{}}"""
            )
        );

        var oversized = new string('a', SettingsBackupSerializer.MaxBackupBytes + 16);
        Assert.Throws<FormatException>(() => SettingsBackupSerializer.ParseAndValidate(oversized));
    }

    [Fact]
    public void CryptoRoundTripAndRejectsWrongPassphraseOrTampering()
    {
        var plaintext = """{"format":"xlide-settings-backup","schemaVersion":1,"settings":{"editor.vimMode":true}}""";
        var encrypted = SettingsSyncCrypto.Encrypt(plaintext, "strong-pass-123");

        Assert.True(SettingsSyncCrypto.IsEncryptedEnvelope(encrypted));
        Assert.DoesNotContain("editor.vimMode", encrypted, StringComparison.Ordinal);

        var decrypted = SettingsSyncCrypto.Decrypt(encrypted, "strong-pass-123");
        Assert.Equal(plaintext, decrypted);

        var wrongEx = Assert.Throws<SettingsSyncCryptoException>(
            () => SettingsSyncCrypto.Decrypt(encrypted, "wrong-pass-456")
        );
        Assert.Equal(SettingsSyncCryptoError.InvalidPassphrase, wrongEx.ErrorCode);

        var missingEx = Assert.Throws<SettingsSyncCryptoException>(() => SettingsSyncCrypto.Decrypt(encrypted, ""));
        Assert.Equal(SettingsSyncCryptoError.PassphraseRequired, missingEx.ErrorCode);

        var shortEx = Assert.Throws<SettingsSyncCryptoException>(() => SettingsSyncCrypto.Encrypt(plaintext, "123"));
        Assert.Equal(SettingsSyncCryptoError.PassphraseTooShort, shortEx.ErrorCode);

        // Tamper ciphertext byte deterministically via JSON round-trip.
        var env = JsonSerializer.Deserialize(encrypted, SettingsSyncJsonContext.Default.EncryptedSyncEnvelope)!;
        var ctBytes = Convert.FromBase64String(env.Ciphertext);
        ctBytes[0] ^= 0xFF;
        var tampered = JsonSerializer.Serialize(
            env with { Ciphertext = Convert.ToBase64String(ctBytes) },
            SettingsSyncJsonContext.Default.EncryptedSyncEnvelope
        );
        var tamperEx = Assert.Throws<SettingsSyncCryptoException>(
            () => SettingsSyncCrypto.Decrypt(tampered, "strong-pass-123")
        );
        Assert.Equal(SettingsSyncCryptoError.InvalidPassphrase, tamperEx.ErrorCode);
    }

    [Fact]
    public void ThreeWayMergeDetectsConflictAndAutoResolvesSingleSideChanges()
    {
        var scope = new SettingsSyncScope
        {
            CustomThemes = true,
            Keybindings = true,
            Snippets = true,
            PaneLayout = true
        };
        var baseline = SettingsBackupSerializer.CreateSnapshot(
            new ProductSettings
            {
                FormatIndentSize = 4,
                Minimap = true,
                VimMode = false
            },
            null,
            scope
        );
        var local = SettingsBackupSerializer.CreateSnapshot(
            new ProductSettings
            {
                FormatIndentSize = 2,
                Minimap = true,
                VimMode = true
            },
            null,
            scope
        );
        var remote = SettingsBackupSerializer.CreateSnapshot(
            new ProductSettings
            {
                FormatIndentSize = 8,
                Minimap = false,
                VimMode = false
            },
            null,
            scope
        );

        var diff = SettingsThreeWayMerge.BuildDiff(local, remote, baseline);

        Assert.False(diff.IsNoOp);
        Assert.Equal(1, diff.ConflictCount);

        var indentItem = Assert.Single(diff.Items, i => i.Path == "format.indentSize");
        Assert.Equal("conflict", indentItem.Kind);
        Assert.Null(indentItem.Recommended);

        var minimapItem = Assert.Single(diff.Items, i => i.Path == "editor.minimap");
        Assert.Equal("cloud", minimapItem.Recommended);

        var vimItem = Assert.Single(diff.Items, i => i.Path == "editor.vimMode");
        Assert.Equal("local", vimItem.Recommended);

        // Resolving with missing conflict throws
        var incompleteChoices = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["editor.minimap"] = "cloud",
            ["editor.vimMode"] = "local"
        };
        Assert.Throws<InvalidOperationException>(
            () => SettingsThreeWayMerge.Resolve(local, remote, diff, incompleteChoices)
        );

        // Completing conflict succeeds and merges both sides
        incompleteChoices["format.indentSize"] = "cloud";
        var merged = SettingsThreeWayMerge.Resolve(local, remote, diff, incompleteChoices);
        var applied = SettingsBackupSerializer.ApplyToSettings(new ProductSettings(), merged);

        Assert.Equal(8, applied.FormatIndentSize);
        Assert.False(applied.Minimap);
        Assert.True(applied.VimMode);
    }

    [Fact]
    public async Task OrchestratorEnforcesSingleUseExpiryFingerprintAndDeletePhrase()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var orchestrator = new SettingsSyncOrchestrator(() => now);
        var provider = new FakeSyncProvider();
        var scope = SettingsSyncScope.Default;

        var local = SettingsBackupSerializer.CreateSnapshot(new ProductSettings { VimMode = false }, null, scope);
        var remote = SettingsBackupSerializer.CreateSnapshot(new ProductSettings { VimMode = true }, null, scope);
        provider.Seed(SettingsBackupSerializer.SerializeEnvelope(remote), "v1");

        var preview = await orchestrator.PrepareCloudSyncAsync(
            provider,
            local,
            local,
            false,
            null,
            CancellationToken.None
        );
        Assert.Equal(0, preview.Diff.ConflictCount);

        // Advance past 10-minute lifetime -> must reject
        now = now.AddMinutes(11);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => orchestrator.CommitPreviewAsync(
                preview.PreviewId,
                "cloud",
                new Dictionary<string, string>(StringComparer.Ordinal),
                local,
                provider,
                null,
                _ => { },
                _ => { },
                CancellationToken.None
            )
        );

        // Fresh preview with matching fingerprint succeeds
        var preview2 = await orchestrator.PrepareCloudSyncAsync(
            provider,
            local,
            local,
            false,
            null,
            CancellationToken.None
        );
        SettingsBackupEnvelope? applied = null;
        var commit = await orchestrator.CommitPreviewAsync(
            preview2.PreviewId,
            "cloud",
            new Dictionary<string, string>(StringComparer.Ordinal),
            local,
            provider,
            null,
            snap => applied = snap,
            _ => { },
            CancellationToken.None
        );

        Assert.True(commit.AppliedLocally);
        Assert.NotNull(applied);

        // Delete requires exact DELETE phrase
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => SettingsSyncOrchestrator.DeleteRemoteBackupAsync(provider, "delete", CancellationToken.None)
        );
        await SettingsSyncOrchestrator.DeleteRemoteBackupAsync(provider, "DELETE", CancellationToken.None);
        Assert.False(provider.Exists);
    }

    [Fact]
    public async Task AutoSyncPausesOnConflictAndBacksOffOnError()
    {
        var now = new DateTimeOffset(2026, 12, 30, 12, 0, 0, TimeSpan.Zero);
        var orchestrator = new SettingsSyncOrchestrator(() => now);
        var provider = new FakeSyncProvider();
        var scope = SettingsSyncScope.Default;

        var baseline = SettingsBackupSerializer.CreateSnapshot(
            new ProductSettings { FormatIndentSize = 4 },
            null,
            scope
        );
        var local = SettingsBackupSerializer.CreateSnapshot(new ProductSettings { FormatIndentSize = 2 }, null, scope);
        var remote = SettingsBackupSerializer.CreateSnapshot(new ProductSettings { FormatIndentSize = 8 }, null, scope);
        provider.Seed(SettingsBackupSerializer.SerializeEnvelope(remote), "v1");

        var conflictRun = await orchestrator.RunAutoSyncOnceAsync(
            provider,
            local,
            baseline,
            false,
            null,
            60,
            0,
            _ => { },
            _ => { },
            CancellationToken.None
        );
        Assert.Equal("conflict", conflictRun.Status);
        Assert.False(conflictRun.Changed);

        provider.FailReads = true;
        var errorRun = await orchestrator.RunAutoSyncOnceAsync(
            provider,
            local,
            baseline,
            false,
            null,
            60,
            1,
            _ => { },
            _ => { },
            CancellationToken.None
        );
        Assert.Equal("error", errorRun.Status);
        Assert.Equal(now.AddMinutes(120), errorRun.NextRetryAt);
    }

    private sealed class FakeSyncProvider : ISettingsSyncProvider
    {
        private string? _content;
        private string? _version;

        public bool FailReads { get; set; }
        public bool Exists => _content is not null;
        public string ProviderId => "webdav";

        public void Seed(string content, string version)
        {
            _content = content;
            _version = version;
        }

        public Task<ProviderTestResult> TestConnectionAsync(CancellationToken cancellation) =>
            Task.FromResult(new ProviderTestResult(true));

        public Task<RemoteBackupReadResult> ReadAsync(CancellationToken cancellation)
        {
            if (FailReads)
            {
                throw new SyncProviderException(SyncProviderErrorCode.NetworkError, "Offline");
            }

            return Task.FromResult(
                new RemoteBackupReadResult(
                    Exists: _content is not null,
                    Content: _content,
                    Version: _version,
                    ContentSha256: _content is null ? null : "hash-" + _content.Length,
                    HasStrongVersion: _version is not null
                )
            );
        }

        public Task<RemoteBackupWriteResult> WriteAsync(
            string content,
            RemoteBackupReadResult? expectedPrevious,
            CancellationToken cancellation
        )
        {
            _content = content;
            _version = "v"
                + Guid
                    .NewGuid()
                    .ToString("N")[..6];
            return Task.FromResult(new RemoteBackupWriteResult(_version, "hash-" + content.Length));
        }

        public Task DeleteAsync(RemoteBackupReadResult expectedPrevious, CancellationToken cancellation)
        {
            _content = null;
            _version = null;
            return Task.CompletedTask;
        }
    }
}
