using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xlide.Vbe.Core.Editor;
using Xlide.Vbe.Core.SettingsSync;
using Xlide.Vbe.Shim.Diagnostics;
using Xlide.Vbe.Shim.Editor;
using Xlide.Vbe.Shim.Interop;
using Xlide.Vbe.Shim.SettingsSync;

namespace Xlide.Vbe.Shim.AddIn;

internal sealed partial class AddInSession
{
    private readonly SettingsSyncOrchestrator _settingsSyncOrchestrator = new();
    private readonly SemaphoreSlim _settingsSyncGate = new(1, 1);
    private SettingsSyncDocument _settingsSyncState = new();
    private string _savedSettingsSyncJson = "{}";
    private System.Threading.Timer? _settingsAutoSyncTimer;
    private CancellationTokenSource? _settingsSyncCts;

    private void InitializeSettingsSync()
    {
        try
        {
            var raw = UserPreferences.Read(UserStateStore.SettingsSyncFile);
            _settingsSyncState = SettingsSyncDocument.Parse(raw);
            _savedSettingsSyncJson = _settingsSyncState.ToJson();
        }

        catch (Exception ex)
        {
            Log.Error("settings-sync: failed to load settings-sync.json", ex);
            _settingsSyncState = new SettingsSyncDocument();
            _savedSettingsSyncJson = _settingsSyncState.ToJson();
        }

        _settingsSyncCts?.Dispose();
        _settingsSyncCts = new CancellationTokenSource();
        RescheduleSettingsAutoSync();
    }

    private void DisposeSettingsSync()
    {
        try
        {
            _settingsAutoSyncTimer?.Dispose();
            _settingsAutoSyncTimer = null;
        }

        catch
        {
            // Ignore timer disposal failures during shutdown.
        }

        try
        {
            _settingsSyncCts?.Cancel();
            _settingsSyncCts?.Dispose();
            _settingsSyncCts = null;
        }

        catch
        {
            // Ignore cancellation failures during shutdown.
        }
    }

    private void SaveSettingsSyncState()
    {
        try
        {
            var nextJson = _settingsSyncState.ToJson();
            var merged = UserPreferences.ApplyChanges(
                UserStateStore.SettingsSyncFile,
                _savedSettingsSyncJson,
                nextJson
            );
            _settingsSyncState = SettingsSyncDocument.Parse(merged);
            _savedSettingsSyncJson = _settingsSyncState.ToJson();
        }

        catch (Exception ex)
        {
            Log.Error("settings-sync: failed to persist settings-sync.json", ex);
        }
    }

    private void RescheduleSettingsAutoSync()
    {
        _settingsAutoSyncTimer?.Dispose();
        _settingsAutoSyncTimer = null;

        if (!_settingsSyncState.AutoSyncEnabled)
        {
            return;
        }

        var interval = TimeSpan.FromMinutes(_settingsSyncState.AutoSyncIntervalMinutes);
        _settingsAutoSyncTimer = new System.Threading.Timer(
            _ => _ = RunAutoSyncTimerTickAsync(),
            null,
            interval,
            interval
        );
    }

    private async Task RunAutoSyncTimerTickAsync()
    {
        var token = _settingsSyncCts?.Token ?? CancellationToken.None;

        if (token.IsCancellationRequested)
        {
            return;
        }

        try
        {
            var result = await ExecuteAutoSyncAsync(forced: false, token).ConfigureAwait(false);

            if (result is not null)
            {
                _editorSurface?.RunOnHostThread(() =>
                {
                    var statusJson = JsonSerializer.Serialize(BuildSettingsSyncStatusReply(), SettingsSyncRpcJsonContext.Default.SettingsSyncStatusReply);
                    _editorSurface?.ShowSettingsSyncResult(0, statusJson);
                });
            }
        }

        catch (Exception ex)
        {
            Log.Verbose($"settings-sync: auto-sync tick skipped ({ex.GetType().Name}: {ex.Message})");
        }
    }

    private void OnSettingsSyncRequested(int requestId, IReadOnlyDictionary<string, string> arguments, string body)
    {
        arguments.TryGetValue("action", out var action);
        var normalizedAction = action ?? string.Empty;

        // Win32 file dialogs must run on the host thread, never inside WebMessageReceived re-entrancy.
        if (normalizedAction is "exportFile" or "importFile")
        {
            _editorSurface?.RunOnHostThread(
                () => HandleLocalFileActionOnHostThread(requestId, normalizedAction, arguments)
            );
            return;
        }

        _ = Task.Run(async () =>
        {
            var token = _settingsSyncCts?.Token ?? CancellationToken.None;
            string replyJson;

            try
            {
                replyJson = await DispatchSettingsSyncAsync(normalizedAction, arguments, body, token).ConfigureAwait(false);
            }

            catch (SettingsSyncCryptoException ex)
            {
                replyJson = SerializeError(ex.ErrorCode.ToString(), ex.Message);
            }

            catch (SyncProviderException ex)
            {
                replyJson = SerializeError(ex.Code.ToString(), ex.Message);
            }

            catch (Exception ex)
            {
                Log.Error($"settings-sync: action '{normalizedAction}' failed", ex);
                replyJson = SerializeError("Error", ex.Message.Trim());
            }

            _editorSurface?.RunOnHostThread(() => _editorSurface?.ShowSettingsSyncResult(requestId, replyJson));
        });
    }

    private void HandleLocalFileActionOnHostThread(
        int requestId,
        string action,
        IReadOnlyDictionary<string, string> arguments
    )
    {
        string replyJson;

        try
        {
            if (action == "exportFile")
            {
                replyJson = HandleExportFileOnHostThread(arguments);
            }

            else
            {
                replyJson = HandleImportFileOnHostThread(arguments);
            }
        }

        catch (Exception ex)
        {
            Log.Error($"settings-sync: local file action '{action}' failed", ex);
            replyJson = SerializeError("Error", ex.Message.Trim());
        }

        _editorSurface?.ShowSettingsSyncResult(requestId, replyJson);
    }

    private string HandleExportFileOnHostThread(IReadOnlyDictionary<string, string> arguments)
    {
        string? targetPath = null;
#if DEBUG
        if (arguments.TryGetValue("path", out var testPath) && !string.IsNullOrWhiteSpace(testPath))
        {
            targetPath = testPath;
        }
#endif
        if (targetPath is null)
        {
            var defaultName = string.Create(
                CultureInfo.InvariantCulture,
                $"xlide-settings-{DateTime.Now:yyyy-MM-dd}.json"
            );
            targetPath = FilePicker.Save(
                owner: CodePaneTracker.MainWindow(),
                title: HostText("ui.vbide.settings.backup.exportDialogTitle", "Export XLIDE Settings Backup"),
                filter: [(HostText("ui.vbide.settings.backup.jsonFilter", "JSON files"), "*.json")],
                defaultFileName: defaultName,
                defaultExtension: "json",
                startAt: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            );
        }

        if (string.IsNullOrWhiteSpace(targetPath))
        {
            return JsonSerializer.Serialize(
                new SettingsSyncFileReply(true, Canceled: true, Path: null, Bytes: 0),
                SettingsSyncRpcJsonContext.Default.SettingsSyncFileReply
            );
        }

        var snapshot = CaptureCurrentLocalSnapshot();
        var json = SettingsBackupSerializer.SerializeEnvelope(snapshot);
        var bytes = new UTF8Encoding(false).GetBytes(json);
        File.WriteAllBytes(targetPath, bytes);

        return JsonSerializer.Serialize(
            new SettingsSyncFileReply(true, Canceled: false, Path: targetPath, Bytes: bytes.Length),
            SettingsSyncRpcJsonContext.Default.SettingsSyncFileReply
        );
    }

    private string HandleImportFileOnHostThread(IReadOnlyDictionary<string, string> arguments)
    {
        string? sourcePath = null;
#if DEBUG
        if (arguments.TryGetValue("path", out var testPath) && !string.IsNullOrWhiteSpace(testPath))
        {
            sourcePath = testPath;
        }
#endif
        if (sourcePath is null)
        {
            sourcePath = FilePicker.Choose(
                owner: CodePaneTracker.MainWindow(),
                title: HostText("ui.vbide.settings.backup.importDialogTitle", "Import XLIDE Settings Backup"),
                filter: [(HostText("ui.vbide.settings.backup.jsonFilter", "JSON files"), "*.json")],
                startAt: Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)
            );
        }

        if (string.IsNullOrWhiteSpace(sourcePath))
        {
            return JsonSerializer.Serialize(
                new SettingsSyncFileReply(true, Canceled: true, Path: null, Bytes: 0),
                SettingsSyncRpcJsonContext.Default.SettingsSyncFileReply
            );
        }

        var info = new FileInfo(sourcePath);

        if (!info.Exists)
        {
            return SerializeError("NotFound", "Selected backup file does not exist.");
        }

        if (info.Length > SettingsBackupSerializer.MaxBackupBytes)
        {
            return SerializeError("PayloadTooLarge", "Selected backup file exceeds the 2 MiB limit.");
        }

        var raw = File.ReadAllText(sourcePath, Encoding.UTF8);
        var localSnapshot = CaptureCurrentLocalSnapshot();
        var preview = _settingsSyncOrchestrator.PrepareLocalImport(localSnapshot, raw);
        return SerializePreview(preview);
    }

    private async Task<string> DispatchSettingsSyncAsync(
        string action,
        IReadOnlyDictionary<string, string> arguments,
        string body,
        CancellationToken cancellation
    )
    {
        await _settingsSyncGate
            .WaitAsync(cancellation)
            .ConfigureAwait(false);

        try
        {
            return action switch
            {
                "status" => SerializeStatus(),
                "setScope" => HandleSetScope(body),
                "setBackend" => HandleSetBackend(arguments),
                "setEncryption" => HandleSetEncryption(body),
                "setAutoSync" => HandleSetAutoSync(body),
                "importText" => HandleImportText(body),
                "testConnection" => await HandleTestConnectionAsync(body, save: false, cancellation).ConfigureAwait(
                    false
                ),
                "saveConnection" => await HandleTestConnectionAsync(body, save: true, cancellation).ConfigureAwait(
                    false
                ),
                "clearConnection" => HandleClearConnection(arguments),
                "prepareSync" => await HandlePrepareSyncAsync(cancellation).ConfigureAwait(false),
                "commitPreview" => await HandleCommitPreviewAsync(body, cancellation).ConfigureAwait(false),
                "cancelPreview" => HandleCancelPreview(),
                "deleteCloud" => await HandleDeleteCloudAsync(body, cancellation).ConfigureAwait(false),
                "runAutoSyncNow" => await HandleRunAutoSyncNowAsync(cancellation).ConfigureAwait(false),
                _ => SerializeError("UnknownAction", $"Unknown settings sync action '{action}'.")
            };
        }

        finally
        {
            _settingsSyncGate.Release();
        }
    }

    private string HandleSetScope(string body)
    {
        var scope = JsonSerializer.Deserialize(body, SettingsSyncJsonContext.Default.SettingsSyncScope)
            ?? SettingsSyncScope.Default;
        _settingsSyncState = _settingsSyncState with { Scope = scope };
        SaveSettingsSyncState();
        return SerializeStatus();
    }

    private string HandleSetBackend(IReadOnlyDictionary<string, string> arguments)
    {
        if (
            arguments.TryGetValue("backend", out var backend)
            && backend is SettingsSyncDocument.BackendWebDav or SettingsSyncDocument.BackendGist
        )
        {
            _settingsSyncState = _settingsSyncState with { ActiveBackend = backend };
            SaveSettingsSyncState();
        }

        return SerializeStatus();
    }

    private string HandleSetEncryption(string body)
    {
        var req = JsonSerializer.Deserialize(body, SettingsSyncRpcJsonContext.Default.SetEncryptionRequest)
            ?? throw new InvalidOperationException("Invalid encryption request.");

        if (!req.Enabled)
        {
            _settingsSyncState = _settingsSyncState with { EncryptionEnabled = false };
            SaveSettingsSyncState();
            return SerializeStatus();
        }

        var protectedPass = _settingsSyncState.ProtectedPassphrase;

        if (!string.IsNullOrEmpty(req.Passphrase))
        {
            SettingsSyncCrypto.ValidatePassphrase(req.Passphrase);
            protectedPass = DpapiSecretProtector.Protect(req.Passphrase);
        }

        else if (string.IsNullOrEmpty(protectedPass))
        {
            throw new SettingsSyncCryptoException(
                SettingsSyncCryptoError.PassphraseRequired,
                "Please set an encryption passphrase first."
            );
        }

        _settingsSyncState = _settingsSyncState with
        {
            EncryptionEnabled = true,
            ProtectedPassphrase = protectedPass
        };
        ClearActiveBackendError();
        SaveSettingsSyncState();
        return SerializeStatus();
    }

    private string HandleSetAutoSync(string body)
    {
        var req = JsonSerializer.Deserialize(body, SettingsSyncRpcJsonContext.Default.SetAutoSyncRequest)
            ?? throw new InvalidOperationException("Invalid auto-sync request.");
        var interval = req.IntervalMinutes is 30 or 60 or 360 or 1440 ? req.IntervalMinutes : 60;
        _settingsSyncState = _settingsSyncState with
        {
            AutoSyncEnabled = req.Enabled,
            AutoSyncIntervalMinutes = interval
        };
        SaveSettingsSyncState();
        RescheduleSettingsAutoSync();
        return SerializeStatus();
    }

    private string HandleImportText(string body)
    {
        var localSnapshot = CaptureCurrentLocalSnapshot();
        var preview = _settingsSyncOrchestrator.PrepareLocalImport(localSnapshot, body);
        return SerializePreview(preview);
    }

    private async Task<string> HandleTestConnectionAsync(string body, bool save, CancellationToken cancellation)
    {
        var req = JsonSerializer.Deserialize(body, SettingsSyncRpcJsonContext.Default.ConnectionRequest)
            ?? throw new InvalidOperationException("Invalid connection payload.");

        var backend = req.Backend is SettingsSyncDocument.BackendWebDav or SettingsSyncDocument.BackendGist
            ? req.Backend
            : _settingsSyncState.ActiveBackend;

        if (backend == SettingsSyncDocument.BackendWebDav)
        {
            var url = req.Url?.Trim() ?? string.Empty;
            var username = req.Username?.Trim() ?? string.Empty;
            var password = req.Password;
            var existing = _settingsSyncState.WebDav;

            if (
                string.IsNullOrEmpty(password)
                && string.Equals(url, existing.Url, StringComparison.Ordinal)
                && string.Equals(username, existing.Username, StringComparison.Ordinal)
                && !string.IsNullOrEmpty(existing.ProtectedPassword)
            )
            {
                password = DpapiSecretProtector.Unprotect(existing.ProtectedPassword);
            }

            using var provider = new WebDavSyncProvider(url, username, password ?? string.Empty, req.AllowInsecureHttp);
            var test = await provider
                .TestConnectionAsync(cancellation)
                .ConfigureAwait(false);

            if (save && test.Ok)
            {
                var updated = existing with
                {
                    Url = url,
                    Username = username,
                    ProtectedPassword = DpapiSecretProtector.Protect(password!),
                    AllowInsecureHttp = req.AllowInsecureHttp,
                    ConnectionRevision = Guid
                        .NewGuid()
                        .ToString("N"),
                    Status = "idle",
                    LastError = null,
                    ConsecutiveFailures = 0,
                    NextRetryAt = null
                };
                _settingsSyncState = _settingsSyncState with { WebDav = updated };
                SaveSettingsSyncState();
            }

            return JsonSerializer.Serialize(
                new ConnectionTestReply(
                    Ok: test.Ok,
                    ErrorCode: null,
                    Message: test.Message,
                    ScopeWarning: test.ScopeWarning,
                    DiscoveredLocation: test.DiscoveredLocation,
                    Status: BuildSettingsSyncStatusReply()
                ),
                SettingsSyncRpcJsonContext.Default.ConnectionTestReply
            );
        }

        else
        {
            var token = req.Token?.Trim() ?? string.Empty;
            var gistId = req.GistId?.Trim() ?? string.Empty;
            var existing = _settingsSyncState.Gist;

            if (string.IsNullOrEmpty(token) && !string.IsNullOrEmpty(existing.ProtectedToken))
            {
                token = DpapiSecretProtector.Unprotect(existing.ProtectedToken);
            }

            using var provider = new GitHubGistSyncProvider(token, gistId);
            var test = await provider
                .TestConnectionAsync(cancellation)
                .ConfigureAwait(false);

            if (save && test.Ok)
            {
                var resolvedGistId = !string.IsNullOrEmpty(gistId) ? gistId : (test.DiscoveredLocation ?? string.Empty);
                var updated = existing with
                {
                    ProtectedToken = DpapiSecretProtector.Protect(token),
                    GistId = resolvedGistId,
                    ConnectionRevision = Guid
                        .NewGuid()
                        .ToString("N"),
                    Status = "idle",
                    LastError = null,
                    ScopeWarning = test.ScopeWarning,
                    ConsecutiveFailures = 0,
                    NextRetryAt = null
                };
                _settingsSyncState = _settingsSyncState with { Gist = updated };
                SaveSettingsSyncState();
            }

            return JsonSerializer.Serialize(
                new ConnectionTestReply(
                    Ok: test.Ok,
                    ErrorCode: null,
                    Message: test.Message,
                    ScopeWarning: test.ScopeWarning,
                    DiscoveredLocation: test.DiscoveredLocation,
                    Status: BuildSettingsSyncStatusReply()
                ),
                SettingsSyncRpcJsonContext.Default.ConnectionTestReply
            );
        }
    }

    private string HandleClearConnection(IReadOnlyDictionary<string, string> arguments)
    {
        var backend = arguments.TryGetValue("backend", out var b)
            && b is SettingsSyncDocument.BackendWebDav or SettingsSyncDocument.BackendGist
            ? b
            : _settingsSyncState.ActiveBackend;

        if (backend == SettingsSyncDocument.BackendWebDav)
        {
            _settingsSyncState = _settingsSyncState with { WebDav = new WebDavBackendState() };
        }

        else
        {
            _settingsSyncState = _settingsSyncState with { Gist = new GitHubGistBackendState() };
        }

        _settingsSyncOrchestrator.CancelPreview();
        SaveSettingsSyncState();
        return SerializeStatus();
    }

    private async Task<string> HandlePrepareSyncAsync(CancellationToken cancellation)
    {
        var localSnapshot = CaptureCurrentLocalSnapshot();
        var passphrase = _settingsSyncState.EncryptionEnabled
            ? DpapiSecretProtector.Unprotect(_settingsSyncState.ProtectedPassphrase)
            : null;
        var baseline = LoadActiveBaseline();

        using var providerHandle = CreateActiveProvider();

        try
        {
            var preview = await _settingsSyncOrchestrator
                .PrepareCloudSyncAsync(
                    providerHandle.Provider,
                    localSnapshot,
                    baseline,
                    _settingsSyncState.EncryptionEnabled,
                    passphrase,
                    cancellation
                )
                .ConfigureAwait(false);

            return SerializePreview(preview);
        }

        catch (SettingsSyncCryptoException ex)
        {
            RecordActiveBackendStatus("passphrase-locked", ex.Message);
            throw;
        }

        catch (Exception ex)
        {
            RecordActiveBackendStatus("error", ex.Message);
            throw;
        }
    }

    private async Task<string> HandleCommitPreviewAsync(string body, CancellationToken cancellation)
    {
        var req = JsonSerializer.Deserialize(body, SettingsSyncRpcJsonContext.Default.CommitPreviewRequest)
            ?? throw new InvalidOperationException("Invalid commit request.");

        var currentLocal = CaptureCurrentLocalSnapshot();
        var passphrase = _settingsSyncState.EncryptionEnabled
            ? DpapiSecretProtector.Unprotect(_settingsSyncState.ProtectedPassphrase)
            : null;

        ProviderLease? providerLease = null;

        if (req.SourceKind == "cloud")
        {
            providerLease = CreateActiveProvider();
        }

        using (providerLease)
        {
            var result = await _settingsSyncOrchestrator
                .CommitPreviewAsync(
                    req.PreviewId,
                    req.Direction,
                    req.Choices ?? new Dictionary<string, string>(StringComparer.Ordinal),
                    currentLocal,
                    providerLease?.Provider,
                    passphrase,
                    applyLocal: ApplySnapshotOnHostThreadSync,
                    rollbackLocal: ApplySnapshotOnHostThreadSync,
                    cancellation: cancellation
                )
                .ConfigureAwait(false);

            if (req.SourceKind == "cloud")
            {
                var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);
                var baselineJson = SettingsBackupSerializer.SerializeEnvelope(result.FinalSnapshot);
                var discoveredGistId = providerLease?.Provider is GitHubGistSyncProvider gp ? gp.ActiveGistId : null;

                if (_settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav)
                {
                    _settingsSyncState = _settingsSyncState with
                    {
                        WebDav = _settingsSyncState.WebDav with
                        {
                            LastSyncedAt = now,
                            LastRemoteVersion = result.WriteResult?.Version
                                ?? _settingsSyncState.WebDav.LastRemoteVersion,
                            BaselineJson = baselineJson,
                            CloudExists = true,
                            Status = result.RemoteCommitPendingLocalSync ? "error" : "synced",
                            LastError = result.RemoteCommitPendingLocalSync
                                ? "Remote updated, but local apply failed."
                                : null,
                            ConsecutiveFailures = 0,
                            NextRetryAt = null,
                            RemoteCommitPendingLocalSync = result.RemoteCommitPendingLocalSync
                        }
                    };
                }

                else
                {
                    _settingsSyncState = _settingsSyncState with
                    {
                        Gist = _settingsSyncState.Gist with
                        {
                            GistId = !string.IsNullOrEmpty(discoveredGistId)
                                ? discoveredGistId
                                : _settingsSyncState.Gist.GistId,
                            LastSyncedAt = now,
                            LastRemoteVersion = result.WriteResult?.Version
                                ?? _settingsSyncState.Gist.LastRemoteVersion,
                            BaselineJson = baselineJson,
                            CloudExists = true,
                            Status = result.RemoteCommitPendingLocalSync ? "error" : "synced",
                            LastError = result.RemoteCommitPendingLocalSync
                                ? "Remote updated, but local apply failed."
                                : null,
                            ConsecutiveFailures = 0,
                            NextRetryAt = null,
                            RemoteCommitPendingLocalSync = result.RemoteCommitPendingLocalSync
                        }
                    };
                }

                SaveSettingsSyncState();
            }

            return JsonSerializer.Serialize(
                new CommitPreviewReply(
                    Ok: true,
                    AppliedLocally: result.AppliedLocally,
                    UploadedRemotely: result.UploadedRemotely,
                    RemoteCommitPendingLocalSync: result.RemoteCommitPendingLocalSync,
                    Status: BuildSettingsSyncStatusReply()
                ),
                SettingsSyncRpcJsonContext.Default.CommitPreviewReply
            );
        }
    }

    private string HandleCancelPreview()
    {
        _settingsSyncOrchestrator.CancelPreview();
        return SerializeStatus();
    }

    private async Task<string> HandleDeleteCloudAsync(string body, CancellationToken cancellation)
    {
        var req = JsonSerializer.Deserialize(body, SettingsSyncRpcJsonContext.Default.DeleteCloudRequest)
            ?? throw new InvalidOperationException("Invalid delete request.");

        using var lease = CreateActiveProvider();
        await SettingsSyncOrchestrator
            .DeleteRemoteBackupAsync(lease.Provider, req.Phrase ?? string.Empty, cancellation)
            .ConfigureAwait(false);

        // Keep local settings and connection; pause automatic sync so the next tick does not re-upload.
        if (_settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav)
        {
            _settingsSyncState = _settingsSyncState with
            {
                AutoSyncEnabled = false,
                WebDav = _settingsSyncState.WebDav with
                {
                    CloudExists = false,
                    BaselineJson = null,
                    LastRemoteVersion = null,
                    Status = "idle",
                    LastError = null,
                    RemoteCommitPendingLocalSync = false
                }
            };
        }

        else
        {
            _settingsSyncState = _settingsSyncState with
            {
                AutoSyncEnabled = false,
                Gist = _settingsSyncState.Gist with
                {
                    CloudExists = false,
                    BaselineJson = null,
                    LastRemoteVersion = null,
                    Status = "idle",
                    LastError = null,
                    RemoteCommitPendingLocalSync = false
                }
            };
        }

        SaveSettingsSyncState();
        RescheduleSettingsAutoSync();
        return SerializeStatus();
    }

    private async Task<string> HandleRunAutoSyncNowAsync(CancellationToken cancellation)
    {
        var run = await ExecuteAutoSyncAsync(forced: true, cancellation).ConfigureAwait(false);
        return JsonSerializer.Serialize(
            new AutoSyncReply(
                Ok: run is not null && run.Status is "synced" or "idle",
                RunStatus: run?.Status ?? "idle",
                Message: run?.Message,
                Changed: run?.Changed ?? false,
                Status: BuildSettingsSyncStatusReply()
            ),
            SettingsSyncRpcJsonContext.Default.AutoSyncReply
        );
    }

    private async Task<AutoSyncRunResult?> ExecuteAutoSyncAsync(bool forced, CancellationToken cancellation)
    {
        var isWebDav = _settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav;
        var configured = isWebDav ? _settingsSyncState.WebDav.IsConfigured : _settingsSyncState.Gist.IsConfigured;

        if (!configured)
        {
            return null;
        }

        var currentStatus = isWebDav ? _settingsSyncState.WebDav.Status : _settingsSyncState.Gist.Status;

        if (!forced && currentStatus is "conflict" or "passphrase-locked")
        {
            return null;
        }

        var nextRetry = isWebDav ? _settingsSyncState.WebDav.NextRetryAt : _settingsSyncState.Gist.NextRetryAt;

        if (
            !forced
            && !string.IsNullOrEmpty(nextRetry)
            && DateTimeOffset.TryParse(
                nextRetry,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind,
                out var retryAt
            )
            && DateTimeOffset.UtcNow < retryAt
        )
        {
            return null;
        }

        var localSnapshot = CaptureCurrentLocalSnapshot();
        var passphrase = _settingsSyncState.EncryptionEnabled
            ? DpapiSecretProtector.Unprotect(_settingsSyncState.ProtectedPassphrase)
            : null;
        var baseline = LoadActiveBaseline();
        var prevFailures = isWebDav
            ? _settingsSyncState.WebDav.ConsecutiveFailures
            : _settingsSyncState.Gist.ConsecutiveFailures;

        using var lease = CreateActiveProvider();
        var run = await _settingsSyncOrchestrator
            .RunAutoSyncOnceAsync(
                lease.Provider,
                localSnapshot,
                baseline,
                _settingsSyncState.EncryptionEnabled,
                passphrase,
                _settingsSyncState.AutoSyncIntervalMinutes,
                prevFailures,
                applyLocal: ApplySnapshotOnHostThreadSync,
                rollbackLocal: ApplySnapshotOnHostThreadSync,
                cancellation: cancellation
            )
            .ConfigureAwait(false);

        var now = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture);

        if (isWebDav)
        {
            _settingsSyncState = _settingsSyncState with
            {
                WebDav = _settingsSyncState.WebDav with
                {
                    Status = run.Status,
                    LastError = run.Message,
                    LastSyncedAt = run.Status == "synced" ? now : _settingsSyncState.WebDav.LastSyncedAt,
                    CloudExists = run.Status == "synced" || _settingsSyncState.WebDav.CloudExists,
                    BaselineJson = run.Status == "synced"
                        ? SettingsBackupSerializer.SerializeEnvelope(CaptureCurrentLocalSnapshot())
                        : _settingsSyncState.WebDav.BaselineJson,
                    ConsecutiveFailures = run.Status == "error" ? prevFailures + 1 : 0,
                    NextRetryAt = run.NextRetryAt?.ToString("O", CultureInfo.InvariantCulture)
                }
            };
        }

        else
        {
            var discoveredGistId = lease.Provider is GitHubGistSyncProvider gp ? gp.ActiveGistId : null;
            _settingsSyncState = _settingsSyncState with
            {
                Gist = _settingsSyncState.Gist with
                {
                    GistId = !string.IsNullOrEmpty(discoveredGistId)
                        ? discoveredGistId
                        : _settingsSyncState.Gist.GistId,
                    Status = run.Status,
                    LastError = run.Message,
                    LastSyncedAt = run.Status == "synced" ? now : _settingsSyncState.Gist.LastSyncedAt,
                    CloudExists = run.Status == "synced" || _settingsSyncState.Gist.CloudExists,
                    BaselineJson = run.Status == "synced"
                        ? SettingsBackupSerializer.SerializeEnvelope(CaptureCurrentLocalSnapshot())
                        : _settingsSyncState.Gist.BaselineJson,
                    ConsecutiveFailures = run.Status == "error" ? prevFailures + 1 : 0,
                    NextRetryAt = run.NextRetryAt?.ToString("O", CultureInfo.InvariantCulture)
                }
            };
        }

        SaveSettingsSyncState();
        return run;
    }

    private SettingsBackupEnvelope CaptureCurrentLocalSnapshot()
    {
        var uiState = LoadUiState();
        return SettingsBackupSerializer.CreateSnapshot(_settings, uiState, _settingsSyncState.Scope);
    }

    private void ApplySnapshotOnHostThreadSync(SettingsBackupEnvelope snapshot)
    {
        var done = new ManualResetEventSlim(false);
        Exception? failure = null;

        void Apply()
        {
            try
            {
                var updatedSettings = SettingsBackupSerializer.ApplyToSettings(_settings, snapshot);
                OnSettingsChanged(updatedSettings);

                var uiUpdates = new Dictionary<string, string>(StringComparer.Ordinal);

                if (snapshot.UiState.TryGetValue(SettingsBackupSerializer.UiKeySnippets, out var snippets))
                {
                    var raw = snippets.GetRawText();
                    SaveUiState(SettingsBackupSerializer.UiKeySnippets, raw);
                    uiUpdates[SettingsBackupSerializer.UiKeySnippets] = raw;
                }

                if (snapshot.UiState.TryGetValue(SettingsBackupSerializer.UiKeyPaneLayout, out var layout))
                {
                    var raw = layout.GetRawText();
                    SaveUiState(SettingsBackupSerializer.UiKeyPaneLayout, raw);
                    uiUpdates[SettingsBackupSerializer.UiKeyPaneLayout] = raw;
                }

                if (uiUpdates.Count > 0)
                {
                    _editorSurface?.ShowUiState(uiUpdates, preferShared: true);
                }
            }

            catch (Exception ex)
            {
                failure = ex;
            }

            finally
            {
                done.Set();
            }
        }

        if (_editorSurface?.RunOnHostThread(Apply) != true)
        {
            Apply();
        }

        else
        {
            done.Wait(TimeSpan.FromSeconds(10));
        }

        if (failure is not null)
        {
            throw failure;
        }
    }

    private SettingsBackupEnvelope? LoadActiveBaseline()
    {
        var raw = _settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav
            ? _settingsSyncState.WebDav.BaselineJson
            : _settingsSyncState.Gist.BaselineJson;

        if (string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        try
        {
            return SettingsBackupSerializer.ParseAndValidate(raw, _settingsSyncState.Scope);
        }

        catch
        {
            return null;
        }
    }

    private void RecordActiveBackendStatus(string status, string? error)
    {
        if (_settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav)
        {
            _settingsSyncState = _settingsSyncState with
            {
                WebDav = _settingsSyncState.WebDav with
                {
                    Status = status,
                    LastError = error
                }
            };
        }

        else
        {
            _settingsSyncState = _settingsSyncState with
            {
                Gist = _settingsSyncState.Gist with
                {
                    Status = status,
                    LastError = error
                }
            };
        }

        SaveSettingsSyncState();
    }

    private void ClearActiveBackendError()
    {
        if (_settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav)
        {
            _settingsSyncState = _settingsSyncState with
            {
                WebDav = _settingsSyncState.WebDav with
                {
                    Status = "idle",
                    LastError = null
                }
            };
        }

        else
        {
            _settingsSyncState = _settingsSyncState with
            {
                Gist = _settingsSyncState.Gist with
                {
                    Status = "idle",
                    LastError = null
                }
            };
        }
    }

    private ProviderLease CreateActiveProvider()
    {
        if (_settingsSyncState.ActiveBackend == SettingsSyncDocument.BackendWebDav)
        {
            var cfg = _settingsSyncState.WebDav;

            if (!cfg.IsConfigured)
            {
                throw new SyncProviderException(
                    SyncProviderErrorCode.NotConfigured,
                    "WebDAV connection is not configured."
                );
            }

            var password = DpapiSecretProtector.Unprotect(cfg.ProtectedPassword);
            var provider = new WebDavSyncProvider(cfg.Url, cfg.Username, password, cfg.AllowInsecureHttp);
            return new ProviderLease(provider, provider);
        }

        else
        {
            var cfg = _settingsSyncState.Gist;

            if (!cfg.IsConfigured)
            {
                throw new SyncProviderException(
                    SyncProviderErrorCode.NotConfigured,
                    "GitHub Gist connection is not configured."
                );
            }

            var token = DpapiSecretProtector.Unprotect(cfg.ProtectedToken);
            var provider = new GitHubGistSyncProvider(token, cfg.GistId);
            return new ProviderLease(provider, provider);
        }
    }

    private SettingsSyncStatusReply BuildSettingsSyncStatusReply()
    {
        var s = _settingsSyncState;
        return new SettingsSyncStatusReply(
            Ok: true,
            ActiveBackend: s.ActiveBackend,
            Scope: s.Scope,
            EncryptionEnabled: s.EncryptionEnabled,
            HasPassphrase: !string.IsNullOrEmpty(s.ProtectedPassphrase),
            AutoSyncEnabled: s.AutoSyncEnabled,
            AutoSyncIntervalMinutes: s.AutoSyncIntervalMinutes,
            WebDav: new WebDavStatusSummary(
                Configured: s.WebDav.IsConfigured,
                Url: s.WebDav.Url,
                Username: s.WebDav.Username,
                AllowInsecureHttp: s.WebDav.AllowInsecureHttp,
                LastSyncedAt: s.WebDav.LastSyncedAt,
                CloudExists: s.WebDav.CloudExists,
                Status: s.WebDav.Status,
                LastError: s.WebDav.LastError,
                RemoteCommitPendingLocalSync: s.WebDav.RemoteCommitPendingLocalSync
            ),
            Gist: new GistStatusSummary(
                Configured: s.Gist.IsConfigured,
                GistId: s.Gist.GistId,
                LastSyncedAt: s.Gist.LastSyncedAt,
                CloudExists: s.Gist.CloudExists,
                Status: s.Gist.Status,
                LastError: s.Gist.LastError,
                ScopeWarning: s.Gist.ScopeWarning,
                RemoteCommitPendingLocalSync: s.Gist.RemoteCommitPendingLocalSync
            )
        );
    }

    private string SerializeStatus() =>
        JsonSerializer.Serialize(
            BuildSettingsSyncStatusReply(),
            SettingsSyncRpcJsonContext.Default.SettingsSyncStatusReply
        );

    private static string SerializePreview(PendingSyncPreview preview) =>
        JsonSerializer.Serialize(
            new PreviewReply(
                Ok: true,
                PreviewId: preview.PreviewId,
                SourceKind: preview.SourceKind,
                ProviderId: preview.ProviderId,
                RemoteExists: preview.RemoteMeta?.Exists ?? true,
                ExpiresAt: preview.ExpiresAt.ToString("O", CultureInfo.InvariantCulture),
                Diff: preview.Diff
            ),
            SettingsSyncRpcJsonContext.Default.PreviewReply
        );

    private static string SerializeError(string errorCode, string message) =>
        JsonSerializer.Serialize(
            new SettingsSyncErrorReply(false, errorCode, message),
            SettingsSyncRpcJsonContext.Default.SettingsSyncErrorReply
        );

    private sealed class ProviderLease(ISettingsSyncProvider provider, IDisposable disposable) : IDisposable
    {
        public ISettingsSyncProvider Provider { get; } = provider;

        public void Dispose() => disposable.Dispose();
    }
}

internal sealed record SettingsSyncErrorReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("errorCode")] string ErrorCode,
    [property: JsonPropertyName("message")] string Message
);

internal sealed record SettingsSyncFileReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("canceled")] bool Canceled,
    [property: JsonPropertyName("path")] string? Path,
    [property: JsonPropertyName("bytes")] int Bytes
);

internal sealed record WebDavStatusSummary(
    [property: JsonPropertyName("configured")] bool Configured,
    [property: JsonPropertyName("url")] string Url,
    [property: JsonPropertyName("username")] string Username,
    [property: JsonPropertyName("allowInsecureHttp")] bool AllowInsecureHttp,
    [property: JsonPropertyName("lastSyncedAt")] string? LastSyncedAt,
    [property: JsonPropertyName("cloudExists")] bool CloudExists,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("lastError")] string? LastError,
    [property: JsonPropertyName("remoteCommitPendingLocalSync")] bool RemoteCommitPendingLocalSync
);

internal sealed record GistStatusSummary(
    [property: JsonPropertyName("configured")] bool Configured,
    [property: JsonPropertyName("gistId")] string GistId,
    [property: JsonPropertyName("lastSyncedAt")] string? LastSyncedAt,
    [property: JsonPropertyName("cloudExists")] bool CloudExists,
    [property: JsonPropertyName("status")] string Status,
    [property: JsonPropertyName("lastError")] string? LastError,
    [property: JsonPropertyName("scopeWarning")] string? ScopeWarning,
    [property: JsonPropertyName("remoteCommitPendingLocalSync")] bool RemoteCommitPendingLocalSync
);

internal sealed record SettingsSyncStatusReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("activeBackend")] string ActiveBackend,
    [property: JsonPropertyName("scope")] SettingsSyncScope Scope,
    [property: JsonPropertyName("encryptionEnabled")] bool EncryptionEnabled,
    [property: JsonPropertyName("hasPassphrase")] bool HasPassphrase,
    [property: JsonPropertyName("autoSyncEnabled")] bool AutoSyncEnabled,
    [property: JsonPropertyName("autoSyncIntervalMinutes")] int AutoSyncIntervalMinutes,
    [property: JsonPropertyName("webdav")] WebDavStatusSummary WebDav,
    [property: JsonPropertyName("gist")] GistStatusSummary Gist
);

internal sealed record SetEncryptionRequest(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("passphrase")] string? Passphrase
);

internal sealed record SetAutoSyncRequest(
    [property: JsonPropertyName("enabled")] bool Enabled,
    [property: JsonPropertyName("intervalMinutes")] int IntervalMinutes
);

internal sealed record ConnectionRequest(
    [property: JsonPropertyName("backend")] string Backend,
    [property: JsonPropertyName("url")] string? Url,
    [property: JsonPropertyName("username")] string? Username,
    [property: JsonPropertyName("password")] string? Password,
    [property: JsonPropertyName("allowInsecureHttp")] bool AllowInsecureHttp,
    [property: JsonPropertyName("token")] string? Token,
    [property: JsonPropertyName("gistId")] string? GistId
);

internal sealed record ConnectionTestReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("errorCode")] string? ErrorCode,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("scopeWarning")] string? ScopeWarning,
    [property: JsonPropertyName("discoveredLocation")] string? DiscoveredLocation,
    [property: JsonPropertyName("status")] SettingsSyncStatusReply Status
);

internal sealed record PreviewReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("previewId")] string PreviewId,
    [property: JsonPropertyName("sourceKind")] string SourceKind,
    [property: JsonPropertyName("providerId")] string? ProviderId,
    [property: JsonPropertyName("remoteExists")] bool RemoteExists,
    [property: JsonPropertyName("expiresAt")] string ExpiresAt,
    [property: JsonPropertyName("diff")] MergeDiffResult Diff
);

internal sealed record CommitPreviewRequest(
    [property: JsonPropertyName("previewId")] string PreviewId,
    [property: JsonPropertyName("sourceKind")] string SourceKind,
    [property: JsonPropertyName("direction")] string Direction,
    [property: JsonPropertyName("choices")] Dictionary<string, string>? Choices
);

internal sealed record CommitPreviewReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("appliedLocally")] bool AppliedLocally,
    [property: JsonPropertyName("uploadedRemotely")] bool UploadedRemotely,
    [property: JsonPropertyName("remoteCommitPendingLocalSync")] bool RemoteCommitPendingLocalSync,
    [property: JsonPropertyName("status")] SettingsSyncStatusReply Status
);

internal sealed record DeleteCloudRequest([property: JsonPropertyName("phrase")] string? Phrase);

internal sealed record AutoSyncReply(
    [property: JsonPropertyName("ok")] bool Ok,
    [property: JsonPropertyName("runStatus")] string RunStatus,
    [property: JsonPropertyName("message")] string? Message,
    [property: JsonPropertyName("changed")] bool Changed,
    [property: JsonPropertyName("status")] SettingsSyncStatusReply Status
);

[JsonSourceGenerationOptions(WriteIndented = false)]
[JsonSerializable(typeof(SettingsSyncErrorReply))]
[JsonSerializable(typeof(SettingsSyncFileReply))]
[JsonSerializable(typeof(WebDavStatusSummary))]
[JsonSerializable(typeof(GistStatusSummary))]
[JsonSerializable(typeof(SettingsSyncStatusReply))]
[JsonSerializable(typeof(SetEncryptionRequest))]
[JsonSerializable(typeof(SetAutoSyncRequest))]
[JsonSerializable(typeof(ConnectionRequest))]
[JsonSerializable(typeof(ConnectionTestReply))]
[JsonSerializable(typeof(PreviewReply))]
[JsonSerializable(typeof(CommitPreviewRequest))]
[JsonSerializable(typeof(CommitPreviewReply))]
[JsonSerializable(typeof(DeleteCloudRequest))]
[JsonSerializable(typeof(AutoSyncReply))]
internal sealed partial class SettingsSyncRpcJsonContext : JsonSerializerContext;
