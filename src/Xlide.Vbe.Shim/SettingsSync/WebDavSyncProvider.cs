using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Xlide.Vbe.Core.SettingsSync;
using Xlide.Vbe.Core.Updates;

namespace Xlide.Vbe.Shim.SettingsSync;

/// <summary>
/// WebDAV settings sync provider with strict redirect blocking, read-only PROPFIND testing,
/// ETag / SHA-256 optimistic concurrency, and post-write verification.
/// </summary>
internal sealed class WebDavSyncProvider : ISettingsSyncProvider, IDisposable
{
    public const string BackupFileName = "xlide-settings.json";
    private static readonly HttpMethod PropfindMethod = new("PROPFIND");
    private static readonly HttpMethod MkcolMethod = new("MKCOL");
    private readonly Uri _baseDirectoryUri;
    private readonly Uri _backupFileUri;
    private readonly string _basicAuthHeader;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;

    public WebDavSyncProvider(
        string url,
        string username,
        string password,
        bool allowInsecureHttp,
        HttpClient? httpClient = null
    )
    {
        _baseDirectoryUri = ValidateAndNormalizeUrl(url, allowInsecureHttp);

        if (string.IsNullOrWhiteSpace(username) || username.Contains(':', StringComparison.Ordinal))
        {
            throw new SyncProviderException(SyncProviderErrorCode.AuthFailed, "WebDAV username is invalid.");
        }

        if (string.IsNullOrEmpty(password))
        {
            throw new SyncProviderException(SyncProviderErrorCode.AuthFailed, "WebDAV password is required.");
        }

        _backupFileUri = new Uri(_baseDirectoryUri, BackupFileName);
        _basicAuthHeader = Convert.ToBase64String(Encoding.UTF8.GetBytes($"{username}:{password}"));

        if (httpClient is not null)
        {
            _http = httpClient;
            _ownsHttp = false;
        }

        else
        {
            _http = CreateHttpClient();
            _ownsHttp = true;
        }
    }

    public string ProviderId => SettingsSyncDocument.BackendWebDav;

    public static Uri ValidateAndNormalizeUrl(string rawUrl, bool allowInsecureHttp)
    {
        if (string.IsNullOrWhiteSpace(rawUrl) || rawUrl.Length > 4096)
        {
            throw new SyncProviderException(SyncProviderErrorCode.NotConfigured, "WebDAV URL is required.");
        }

        if (!Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            throw new SyncProviderException(SyncProviderErrorCode.NotConfigured, "WebDAV URL is not a valid address.");
        }

        if (
            !string.IsNullOrEmpty(uri.UserInfo)
            || !string.IsNullOrEmpty(uri.Query)
            || !string.IsNullOrEmpty(uri.Fragment)
        )
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.NotConfigured,
                "WebDAV URL must not contain embedded credentials, query strings, or fragments."
            );
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.OrdinalIgnoreCase))
        {
            if (!allowInsecureHttp)
            {
                throw new SyncProviderException(
                    SyncProviderErrorCode.InsecureHttpNotAllowed,
                    "Plain HTTP WebDAV URLs require explicit user confirmation."
                );
            }
        }

        else if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.NotConfigured,
                "WebDAV URL must use https:// or http://."
            );
        }

        var normalized = uri.AbsoluteUri.EndsWith('/') ? uri.AbsoluteUri : uri.AbsoluteUri + "/";
        return new Uri(normalized, UriKind.Absolute);
    }

    public async Task<ProviderTestResult> TestConnectionAsync(CancellationToken cancellation)
    {
        using var request = CreateRequest(PropfindMethod, _baseDirectoryUri);
        request.Headers.Add("Depth", "0");
        request.Content = new StringContent(
            "<?xml version=\"1.0\" encoding=\"utf-8\"?><d:propfind xmlns:d=\"DAV:\"><d:prop><d:resourcetype/></d:prop></d:propfind>",
            Encoding.UTF8,
            "application/xml"
        );

        using var response = await SendAsync(request, cancellation).ConfigureAwait(false);

        if (response.StatusCode is HttpStatusCode.MultiStatus or HttpStatusCode.OK)
        {
            return new ProviderTestResult(true, null, null, _backupFileUri.AbsoluteUri);
        }

        ThrowForStatus(response.StatusCode);
        return new ProviderTestResult(false);
    }

    public async Task<RemoteBackupReadResult> ReadAsync(CancellationToken cancellation)
    {
        using var request = CreateRequest(HttpMethod.Get, _backupFileUri);
        using var response = await SendAsync(request, cancellation).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return new RemoteBackupReadResult(false, null, null, null, false, _backupFileUri.AbsoluteUri);
        }

        if (!response.IsSuccessStatusCode)
        {
            ThrowForStatus(response.StatusCode);
        }

        var text = await ReadLimitedStringAsync(response, cancellation).ConfigureAwait(false);
        var sha256 = ComputeSha256(text);
        var etag = ExtractStrongEtag(response.Headers.ETag);
        return new RemoteBackupReadResult(
            Exists: true,
            Content: text,
            Version: etag,
            ContentSha256: sha256,
            HasStrongVersion: etag is not null,
            Location: _backupFileUri.AbsoluteUri
        );
    }

    public async Task<RemoteBackupWriteResult> WriteAsync(
        string content,
        RemoteBackupReadResult? expectedPrevious,
        CancellationToken cancellation
    )
    {
        ArgumentNullException.ThrowIfNull(content);

        if (Encoding.UTF8.GetByteCount(content) > SettingsBackupSerializer.MaxBackupBytes)
        {
            throw new SyncProviderException(SyncProviderErrorCode.PayloadTooLarge, "Backup exceeds 2 MiB limit.");
        }

        if (expectedPrevious is { Exists: true, HasStrongVersion: false })
        {
            // Server does not provide strong ETag: verify content hash before writing.
            var latest = await ReadAsync(cancellation).ConfigureAwait(false);

            if (
                !latest.Exists
                || !string.Equals(latest.ContentSha256, expectedPrevious.ContentSha256, StringComparison.Ordinal)
            )
            {
                throw new SyncProviderException(SyncProviderErrorCode.Conflict, "Remote backup changed before write.");
            }
        }

        var response = await PutOnceAsync(content, expectedPrevious, cancellation).ConfigureAwait(false);

        using (response)
        {
            if (
                response.StatusCode is HttpStatusCode.NotFound
                    or HttpStatusCode.Conflict
                    && expectedPrevious is not { Exists: true }
            )
            {
                await EnsureParentCollectionAsync(cancellation).ConfigureAwait(false);
                using var retry = await PutOnceAsync(content, expectedPrevious, cancellation).ConfigureAwait(false);

                if (!retry.IsSuccessStatusCode)
                {
                    ThrowForStatus(retry.StatusCode);
                }
            }

            else if (!response.IsSuccessStatusCode)
            {
                ThrowForStatus(response.StatusCode);
            }
        }

        // Read back to verify written content matches byte-for-byte.
        var expectedHash = ComputeSha256(content);
        var verified = await ReadAsync(cancellation).ConfigureAwait(false);

        if (!verified.Exists || !string.Equals(verified.ContentSha256, expectedHash, StringComparison.Ordinal))
        {
            throw new SyncProviderException(SyncProviderErrorCode.Conflict, "Post-write verification failed.");
        }

        return new RemoteBackupWriteResult(verified.Version, expectedHash, _backupFileUri.AbsoluteUri);
    }

    public async Task DeleteAsync(RemoteBackupReadResult expectedPrevious, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(expectedPrevious);

        if (!expectedPrevious.Exists)
        {
            return;
        }

        if (!expectedPrevious.HasStrongVersion)
        {
            var latest = await ReadAsync(cancellation).ConfigureAwait(false);

            if (!latest.Exists)
            {
                return;
            }

            if (!string.Equals(latest.ContentSha256, expectedPrevious.ContentSha256, StringComparison.Ordinal))
            {
                throw new SyncProviderException(SyncProviderErrorCode.Conflict, "Remote backup changed before delete.");
            }
        }

        using var request = CreateRequest(HttpMethod.Delete, _backupFileUri);

        if (expectedPrevious.HasStrongVersion && !string.IsNullOrEmpty(expectedPrevious.Version))
        {
            request.Headers.TryAddWithoutValidation("If-Match", expectedPrevious.Version);
        }

        using var response = await SendAsync(request, cancellation).ConfigureAwait(false);

        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return;
        }

        if (!response.IsSuccessStatusCode)
        {
            ThrowForStatus(response.StatusCode);
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private async Task<HttpResponseMessage> PutOnceAsync(
        string content,
        RemoteBackupReadResult? expectedPrevious,
        CancellationToken cancellation
    )
    {
        using var request = CreateRequest(HttpMethod.Put, _backupFileUri);

        if (expectedPrevious is null || !expectedPrevious.Exists)
        {
            request.Headers.TryAddWithoutValidation("If-None-Match", "*");
        }

        else if (expectedPrevious.HasStrongVersion && !string.IsNullOrEmpty(expectedPrevious.Version))
        {
            request.Headers.TryAddWithoutValidation("If-Match", expectedPrevious.Version);
        }

        request.Content = new StringContent(content, new UTF8Encoding(false), "application/json");
        return await SendAsync(request, cancellation).ConfigureAwait(false);
    }

    private async Task EnsureParentCollectionAsync(CancellationToken cancellation)
    {
        var segments = _baseDirectoryUri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);

        if (segments.Length <= 1)
        {
            // Never attempt to MKCOL the server root collection.
            return;
        }

        var builder = new StringBuilder();

        for (var i = 0; i < segments.Length; i++)
        {
            builder
                .Append('/')
                .Append(segments[i])
                .Append('/');

            if (i == 0)
            {
                continue;
            }

            var colUri = new Uri(_baseDirectoryUri.GetLeftPart(UriPartial.Authority) + builder);
            using var req = CreateRequest(MkcolMethod, colUri);
            using var resp = await SendAsync(req, cancellation).ConfigureAwait(false);

            if (resp.StatusCode is not (HttpStatusCode.Created or HttpStatusCode.MethodNotAllowed or HttpStatusCode.OK))
            {
                // Ignore if collection already exists; surface hard auth/network errors.
                if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    ThrowForStatus(resp.StatusCode);
                }
            }
        }
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, Uri uri)
    {
        var request = new HttpRequestMessage(method, uri);
        request.Headers.Authorization = new AuthenticationHeaderValue("Basic", _basicAuthHeader);
        return request;
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromSeconds(30));

        try
        {
            var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, deadline.Token)
                .ConfigureAwait(false);

            var status = (int)response.StatusCode;

            if (status is >= 300 and < 400)
            {
                response.Dispose();
                throw new SyncProviderException(
                    SyncProviderErrorCode.RedirectBlocked,
                    "WebDAV server returned a redirect, which is blocked to protect credentials."
                );
            }

            return response;
        }

        catch (SyncProviderException)
        {
            throw;
        }

        catch (OperationCanceledException) when (!cancellation.IsCancellationRequested)
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.Timeout,
                "WebDAV request timed out after 30 seconds."
            );
        }

        catch (HttpRequestException ex)
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.NetworkError,
                $"WebDAV network error: {ex.Message.Trim()}"
            );
        }
    }

    private static async Task<string> ReadLimitedStringAsync(
        HttpResponseMessage response,
        CancellationToken cancellation
    )
    {
        if (response.Content.Headers.ContentLength is > SettingsBackupSerializer.MaxBackupBytes)
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.PayloadTooLarge,
                "Remote backup exceeds 2 MiB limit."
            );
        }

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellation)
            .ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;

        while (
            (read = await stream
                .ReadAsync(buffer, cancellation)
                .ConfigureAwait(false))
            > 0
        )
        {
            if (ms.Length + read > SettingsBackupSerializer.MaxBackupBytes)
            {
                throw new SyncProviderException(
                    SyncProviderErrorCode.PayloadTooLarge,
                    "Remote backup exceeds 2 MiB limit."
                );
            }

            ms.Write(buffer, 0, read);
        }

        return Encoding.UTF8.GetString(ms.GetBuffer(), 0, (int)ms.Length);
    }

    private static string? ExtractStrongEtag(EntityTagHeaderValue? etag)
    {
        if (etag is null || etag.IsWeak || string.IsNullOrWhiteSpace(etag.Tag))
        {
            return null;
        }

        return etag.Tag;
    }

    private static string ComputeSha256(string text)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(text));
        return Convert
            .ToHexString(hash)
            .ToLowerInvariant();
    }

    private static void ThrowForStatus(HttpStatusCode status)
    {
        var code = status switch
        {
            HttpStatusCode.Unauthorized => SyncProviderErrorCode.AuthFailed,
            HttpStatusCode.Forbidden => SyncProviderErrorCode.Forbidden,
            HttpStatusCode.NotFound => SyncProviderErrorCode.NotFound,
            HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed => SyncProviderErrorCode.Conflict,
            HttpStatusCode.Locked => SyncProviderErrorCode.Locked,
            HttpStatusCode.InsufficientStorage => SyncProviderErrorCode.QuotaExceeded,
            HttpStatusCode.TooManyRequests => SyncProviderErrorCode.RateLimited,
            _ => SyncProviderErrorCode.Unknown
        };

        throw new SyncProviderException(
            code,
            string.Create(CultureInfo.InvariantCulture, $"WebDAV server returned HTTP {(int)status}.")
        );
    }

    private static HttpClient CreateHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(15),
            PooledConnectionLifetime = TimeSpan.FromMinutes(5)
        };
        var client = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(
            string.Create(CultureInfo.InvariantCulture, $"xlide_vbide/{ProductVersion.Current}")
        );
        return client;
    }
}
