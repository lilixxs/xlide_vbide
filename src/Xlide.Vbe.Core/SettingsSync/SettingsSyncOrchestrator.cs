using System.Globalization;

namespace Xlide.Vbe.Core.SettingsSync;

/// <summary>
/// Ephemeral preview token produced by step 1 of sync/import and consumed once in step 2.
/// </summary>
public sealed record PendingSyncPreview(
    string PreviewId,
    string SourceKind,
    string? ProviderId,
    DateTimeOffset ExpiresAt,
    string LocalFingerprint,
    SettingsBackupEnvelope LocalSnapshot,
    SettingsBackupEnvelope RemoteSnapshot,
    RemoteBackupReadResult? RemoteMeta,
    MergeDiffResult Diff,
    bool EncryptionEnabled
);

/// <summary>
/// Outcome of committing a prepared preview.
/// </summary>
public sealed record CommitSyncResult(
    bool AppliedLocally,
    bool UploadedRemotely,
    bool RemoteCommitPendingLocalSync,
    SettingsBackupEnvelope FinalSnapshot,
    RemoteBackupWriteResult? WriteResult
);

/// <summary>
/// Outcome of a single background automatic sync cycle.
/// </summary>
public sealed record AutoSyncRunResult(string Status, string? Message, bool Changed, DateTimeOffset? NextRetryAt);

/// <summary>
/// Coordinates two-step preview/commit transactions, conflict gating, delete phrase checks,
/// and conflict-safe automatic sync scheduling.
/// </summary>
public sealed class SettingsSyncOrchestrator
{
    public const string DeleteConfirmationPhrase = "DELETE";
    public static readonly TimeSpan PreviewLifetime = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromHours(24);
    private readonly object _gate = new();
    private readonly Func<DateTimeOffset> _clock;
    private PendingSyncPreview? _pending;

    public SettingsSyncOrchestrator(Func<DateTimeOffset>? clock = null) =>
        _clock = clock ?? (() => DateTimeOffset.UtcNow);

    public PendingSyncPreview PrepareLocalImport(SettingsBackupEnvelope localSnapshot, string incomingRawJson)
    {
        ArgumentNullException.ThrowIfNull(localSnapshot);
        var incoming = SettingsBackupSerializer.ParseAndValidate(incomingRawJson, localSnapshot.Scope);
        var diff = SettingsThreeWayMerge.BuildDiff(localSnapshot, incoming, baseline: null);

        var preview = new PendingSyncPreview(
            PreviewId: Guid
                .NewGuid()
                .ToString("N"),
            SourceKind: "local",
            ProviderId: null,
            ExpiresAt: _clock().Add(PreviewLifetime),
            LocalFingerprint: SettingsBackupSerializer.ComputeFingerprint(localSnapshot),
            LocalSnapshot: localSnapshot,
            RemoteSnapshot: incoming,
            RemoteMeta: null,
            Diff: diff,
            EncryptionEnabled: false
        );

        lock (_gate)
        {
            _pending = preview;
        }

        return preview;
    }

    public async Task<PendingSyncPreview> PrepareCloudSyncAsync(
        ISettingsSyncProvider provider,
        SettingsBackupEnvelope localSnapshot,
        SettingsBackupEnvelope? baseline,
        bool encryptionEnabled,
        string? passphrase,
        CancellationToken cancellation
    )
    {
        ArgumentNullException.ThrowIfNull(provider);
        ArgumentNullException.ThrowIfNull(localSnapshot);

        if (encryptionEnabled)
        {
            SettingsSyncCrypto.ValidatePassphrase(passphrase);
        }

        var remoteMeta = await provider
            .ReadAsync(cancellation)
            .ConfigureAwait(false);
        SettingsBackupEnvelope remoteSnapshot;

        if (!remoteMeta.Exists || string.IsNullOrWhiteSpace(remoteMeta.Content))
        {
            // No remote backup yet: synthesize an empty remote envelope so the user can review
            // or upload local settings directly.
            remoteSnapshot = new SettingsBackupEnvelope { Scope = localSnapshot.Scope };
        }

        else
        {
            var plaintext = SettingsSyncCrypto.IsEncryptedEnvelope(remoteMeta.Content)
                ? SettingsSyncCrypto.Decrypt(remoteMeta.Content, passphrase)
                : remoteMeta.Content;
            remoteSnapshot = SettingsBackupSerializer.ParseAndValidate(plaintext, localSnapshot.Scope);
        }

        var diff = SettingsThreeWayMerge.BuildDiff(localSnapshot, remoteSnapshot, baseline);
        var preview = new PendingSyncPreview(
            PreviewId: Guid
                .NewGuid()
                .ToString("N"),
            SourceKind: "cloud",
            ProviderId: provider.ProviderId,
            ExpiresAt: _clock().Add(PreviewLifetime),
            LocalFingerprint: SettingsBackupSerializer.ComputeFingerprint(localSnapshot),
            LocalSnapshot: localSnapshot,
            RemoteSnapshot: remoteSnapshot,
            RemoteMeta: remoteMeta,
            Diff: diff,
            EncryptionEnabled: encryptionEnabled
        );

        lock (_gate)
        {
            _pending = preview;
        }

        return preview;
    }

    public async Task<CommitSyncResult> CommitPreviewAsync(
        string previewId,
        string direction,
        IReadOnlyDictionary<string, string> choices,
        SettingsBackupEnvelope currentLocalSnapshot,
        ISettingsSyncProvider? provider,
        string? passphrase,
        Action<SettingsBackupEnvelope> applyLocal,
        Action<SettingsBackupEnvelope> rollbackLocal,
        CancellationToken cancellation
    )
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(previewId);
        ArgumentNullException.ThrowIfNull(currentLocalSnapshot);
        ArgumentNullException.ThrowIfNull(applyLocal);
        ArgumentNullException.ThrowIfNull(rollbackLocal);

        PendingSyncPreview preview;

        lock (_gate)
        {
            if (_pending is null || !string.Equals(_pending.PreviewId, previewId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("Sync preview has expired or was already consumed.");
            }

            // Single-use: consume immediately before performing side effects.
            preview = _pending;
            _pending = null;
        }

        if (_clock() > preview.ExpiresAt)
        {
            throw new InvalidOperationException("Sync preview has expired. Please preview again.");
        }

        var currentFingerprint = SettingsBackupSerializer.ComputeFingerprint(currentLocalSnapshot);

        if (!string.Equals(currentFingerprint, preview.LocalFingerprint, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "Local settings changed after the preview was generated. Please preview again."
            );
        }

        SettingsBackupEnvelope finalSnapshot;

        if (direction == "cloud")
        {
            finalSnapshot = preview.RemoteSnapshot;
        }

        else if (direction == "local")
        {
            finalSnapshot = preview.LocalSnapshot;
        }

        else
        {
            finalSnapshot = SettingsThreeWayMerge.Resolve(
                preview.LocalSnapshot,
                preview.RemoteSnapshot,
                preview.Diff,
                choices
            );
        }

        var finalFingerprint = SettingsBackupSerializer.ComputeFingerprint(finalSnapshot);
        var localNeedsUpdate = !string.Equals(finalFingerprint, preview.LocalFingerprint, StringComparison.Ordinal);

        if (preview.SourceKind == "local")
        {
            if (localNeedsUpdate)
            {
                applyLocal(finalSnapshot);
            }

            return new CommitSyncResult(
                AppliedLocally: localNeedsUpdate,
                UploadedRemotely: false,
                RemoteCommitPendingLocalSync: false,
                FinalSnapshot: finalSnapshot,
                WriteResult: null
            );
        }

        if (provider is null || !string.Equals(provider.ProviderId, preview.ProviderId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Provider mismatch for pending cloud sync preview.");
        }

        // Re-verify remote version before writing to prevent silent overwrite.
        var latestRemote = await provider
            .ReadAsync(cancellation)
            .ConfigureAwait(false);

        if (!SameRemoteVersion(preview.RemoteMeta, latestRemote))
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.Conflict,
                "Cloud backup changed since preview was generated. Please preview again."
            );
        }

        var remoteFingerprint = preview.RemoteMeta is { Exists: true }
            ? SettingsBackupSerializer.ComputeFingerprint(preview.RemoteSnapshot)
            : string.Empty;
        var remoteNeedsUpload = preview.RemoteMeta is not { Exists: true }
            || !string.Equals(finalFingerprint, remoteFingerprint, StringComparison.Ordinal)
            || (preview.EncryptionEnabled
                != SettingsSyncCrypto.IsEncryptedEnvelope(preview.RemoteMeta.Content ?? string.Empty));

        RemoteBackupWriteResult? writeResult = null;

        if (remoteNeedsUpload)
        {
            var payload = SettingsBackupSerializer.SerializeEnvelope(finalSnapshot);

            if (preview.EncryptionEnabled)
            {
                payload = SettingsSyncCrypto.Encrypt(payload, passphrase!);
            }

            writeResult = await provider
                .WriteAsync(payload, preview.RemoteMeta, cancellation)
                .ConfigureAwait(false);
        }

        if (localNeedsUpdate)
        {
            try
            {
                applyLocal(finalSnapshot);
            }

            catch
            {
                try
                {
                    rollbackLocal(preview.LocalSnapshot);
                }

                catch
                {
                    // Best-effort rollback; surface pending sync state to caller.
                }

                return new CommitSyncResult(
                    AppliedLocally: false,
                    UploadedRemotely: writeResult is not null,
                    RemoteCommitPendingLocalSync: writeResult is not null,
                    FinalSnapshot: finalSnapshot,
                    WriteResult: writeResult
                );
            }
        }

        return new CommitSyncResult(
            AppliedLocally: localNeedsUpdate,
            UploadedRemotely: writeResult is not null,
            RemoteCommitPendingLocalSync: false,
            FinalSnapshot: finalSnapshot,
            WriteResult: writeResult
        );
    }

    public void CancelPreview()
    {
        lock (_gate)
        {
            _pending = null;
        }
    }

    public static async Task DeleteRemoteBackupAsync(
        ISettingsSyncProvider provider,
        string confirmationPhrase,
        CancellationToken cancellation
    )
    {
        ArgumentNullException.ThrowIfNull(provider);

        if (!string.Equals(confirmationPhrase, DeleteConfirmationPhrase, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("Confirmation phrase must match DELETE.");
        }

        var existing = await provider
            .ReadAsync(cancellation)
            .ConfigureAwait(false);

        if (!existing.Exists)
        {
            return;
        }

        await provider
            .DeleteAsync(existing, cancellation)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Runs one conflict-safe automatic sync cycle. Never overwrites on conflict or passphrase error.
    /// </summary>
    public async Task<AutoSyncRunResult> RunAutoSyncOnceAsync(
        ISettingsSyncProvider provider,
        SettingsBackupEnvelope localSnapshot,
        SettingsBackupEnvelope? baseline,
        bool encryptionEnabled,
        string? passphrase,
        int intervalMinutes,
        int previousFailures,
        Action<SettingsBackupEnvelope> applyLocal,
        Action<SettingsBackupEnvelope> rollbackLocal,
        CancellationToken cancellation
    )
    {
        try
        {
            var preview = await PrepareCloudSyncAsync(
                provider,
                localSnapshot,
                baseline,
                encryptionEnabled,
                passphrase,
                cancellation
            ).ConfigureAwait(false);

            if (preview.Diff.ConflictCount > 0)
            {
                CancelPreview();
                return new AutoSyncRunResult("conflict", "Conflicts require manual resolution.", false, null);
            }

            if (preview.Diff.IsNoOp && preview.RemoteMeta is { Exists: true })
            {
                CancelPreview();
                return new AutoSyncRunResult("synced", null, false, null);
            }

            var choices = new Dictionary<string, string>(StringComparer.Ordinal);

            foreach (var item in preview.Diff.Items)
            {
                if (item.Recommended is null)
                {
                    CancelPreview();
                    return new AutoSyncRunResult("conflict", "Conflicts require manual resolution.", false, null);
                }

                choices[item.Id] = item.Recommended;
            }

            var commit = await CommitPreviewAsync(
                preview.PreviewId,
                "smart",
                choices,
                localSnapshot,
                provider,
                passphrase,
                applyLocal,
                rollbackLocal,
                cancellation
            ).ConfigureAwait(false);

            return new AutoSyncRunResult(
                commit.RemoteCommitPendingLocalSync ? "error" : "synced",
                commit.RemoteCommitPendingLocalSync ? "Remote updated, but local apply failed." : null,
                commit.AppliedLocally || commit.UploadedRemotely,
                null
            );
        }

        catch (SettingsSyncCryptoException ex) when (
            ex.ErrorCode is SettingsSyncCryptoError.PassphraseRequired
                or SettingsSyncCryptoError.InvalidPassphrase
        )
        {
            return new AutoSyncRunResult("passphrase-locked", ex.Message, false, null);
        }

        catch (Exception ex)
        {
            var failures = Math.Max(1, previousFailures + 1);
            var minutes = Math.Max(30, intervalMinutes);
            var factor = Math.Pow(2, Math.Min(failures - 1, 10));
            var delay = TimeSpan.FromMinutes(minutes * factor);

            if (delay > MaxBackoff)
            {
                delay = MaxBackoff;
            }

            return new AutoSyncRunResult(
                "error",
                string.Create(CultureInfo.InvariantCulture, $"{ex.Message}"),
                false,
                _clock().Add(delay)
            );
        }
    }

    private static bool SameRemoteVersion(RemoteBackupReadResult? expected, RemoteBackupReadResult actual)
    {
        if (expected is null || !expected.Exists)
        {
            return !actual.Exists;
        }

        if (!actual.Exists)
        {
            return false;
        }

        if (!string.IsNullOrEmpty(expected.Version) || !string.IsNullOrEmpty(actual.Version))
        {
            return string.Equals(expected.Version, actual.Version, StringComparison.Ordinal);
        }

        return string.Equals(expected.ContentSha256, actual.ContentSha256, StringComparison.Ordinal);
    }
}
