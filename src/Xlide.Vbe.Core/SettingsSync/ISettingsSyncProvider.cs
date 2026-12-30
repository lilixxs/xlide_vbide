namespace Xlide.Vbe.Core.SettingsSync;

/// <summary>
/// Result of testing a cloud sync provider connection without uploading any data.
/// </summary>
public sealed record ProviderTestResult(
    bool Ok,
    string? Message = null,
    string? ScopeWarning = null,
    string? DiscoveredLocation = null
);

/// <summary>
/// Result of reading the remote settings backup file from a cloud provider.
/// </summary>
public sealed record RemoteBackupReadResult(
    bool Exists,
    string? Content,
    string? Version,
    string? ContentSha256,
    bool HasStrongVersion,
    string? Location = null
);

/// <summary>
/// Result of writing the settings backup file to a cloud provider.
/// </summary>
public sealed record RemoteBackupWriteResult(
    string? Version,
    string ContentSha256,
    string? Location = null
);

/// <summary>
/// Structured error codes returned by cloud sync providers.
/// </summary>
public enum SyncProviderErrorCode
{
    NotConfigured,
    AuthFailed,
    Forbidden,
    NotFound,
    Conflict,
    Locked,
    QuotaExceeded,
    RateLimited,
    PublicGistRejected,
    MultipleGistsFound,
    InsecureHttpNotAllowed,
    RedirectBlocked,
    PayloadTooLarge,
    Timeout,
    NetworkError,
    Unknown
}

/// <summary>
/// Exception thrown by <see cref="ISettingsSyncProvider"/> implementations.
/// </summary>
public sealed class SyncProviderException(SyncProviderErrorCode code, string message) : Exception(message)
{
    public SyncProviderErrorCode Code { get; } = code;
}

/// <summary>
/// Abstraction for remote settings sync backends (WebDAV, GitHub Secret Gist, future providers).
/// </summary>
public interface ISettingsSyncProvider
{
    string ProviderId { get; }

    Task<ProviderTestResult> TestConnectionAsync(CancellationToken cancellation);

    Task<RemoteBackupReadResult> ReadAsync(CancellationToken cancellation);

    Task<RemoteBackupWriteResult> WriteAsync(
        string content,
        RemoteBackupReadResult? expectedPrevious,
        CancellationToken cancellation
    );

    Task DeleteAsync(RemoteBackupReadResult expectedPrevious, CancellationToken cancellation);
}
