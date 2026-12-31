using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Xlide.Vbe.Core.SettingsSync;
using Xlide.Vbe.Core.Updates;

namespace Xlide.Vbe.Shim.SettingsSync;

/// <summary>
/// GitHub Secret Gist settings sync provider enforcing public=false, gist scope audit,
/// version re-check before update/delete, and single-file removal when a Gist holds other files.
/// </summary>
internal sealed class GitHubGistSyncProvider : ISettingsSyncProvider, IDisposable
{
    public const string BackupFileName = "xlide-settings.json";
    public const string DefaultApiBase = "https://api.github.com";
    private static readonly string[] ExcessiveScopes = ["repo", "delete_repo", "admin:org", "workflow", "user"];
    private readonly string _token;
    private readonly string _apiBase;
    private readonly HttpClient _http;
    private readonly bool _ownsHttp;
    private string _gistId;

    public GitHubGistSyncProvider(
        string token,
        string? gistId,
        string? apiBaseOverride = null,
        HttpClient? httpClient = null
    )
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            throw new SyncProviderException(SyncProviderErrorCode.AuthFailed, "GitHub token is required.");
        }

        _token = token.Trim();
        _gistId = gistId?.Trim() ?? string.Empty;
        _apiBase = ResolveApiBase(apiBaseOverride);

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

    public string ProviderId => SettingsSyncDocument.BackendGist;
    public string ActiveGistId => _gistId;

    public async Task<ProviderTestResult> TestConnectionAsync(CancellationToken cancellation)
    {
        string? scopeWarning = null;

        using (var userReq = CreateRequest(HttpMethod.Get, $"{_apiBase}/user"))
        using (var userResp = await SendAsync(userReq, cancellation).ConfigureAwait(false))
        {
            if (!userResp.IsSuccessStatusCode)
            {
                ThrowForStatus(userResp.StatusCode);
            }

            if (userResp.Headers.TryGetValues("X-OAuth-Scopes", out var scopeValues))
            {
                var scopes = string
                    .Join(',', scopeValues)
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

                if (!scopes.Contains("gist", StringComparer.OrdinalIgnoreCase))
                {
                    throw new SyncProviderException(
                        SyncProviderErrorCode.Forbidden,
                        "GitHub token is missing the required 'gist' scope."
                    );
                }

                var excessive = scopes
                    .Where(s => ExcessiveScopes.Contains(s, StringComparer.OrdinalIgnoreCase))
                    .ToArray();

                if (excessive.Length > 0)
                {
                    scopeWarning = $"Token has broader scopes than needed ({string.Join(", ", excessive)}).";
                }
            }
        }

        if (!string.IsNullOrEmpty(_gistId))
        {
            var gist = await GetGistByIdAsync(_gistId, cancellation).ConfigureAwait(false);

            if (gist is null)
            {
                throw new SyncProviderException(SyncProviderErrorCode.NotFound, "Configured Gist ID was not found.");
            }

            AssertSecretGist(gist);
            return new ProviderTestResult(true, null, scopeWarning, _gistId);
        }

        var discovered = await DiscoverSecretGistIdAsync(cancellation).ConfigureAwait(false);

        if (!string.IsNullOrEmpty(discovered))
        {
            _gistId = discovered;
        }

        return new ProviderTestResult(true, null, scopeWarning, discovered);
    }

    public async Task<RemoteBackupReadResult> ReadAsync(CancellationToken cancellation)
    {
        if (string.IsNullOrEmpty(_gistId))
        {
            var discovered = await DiscoverSecretGistIdAsync(cancellation).ConfigureAwait(false);

            if (string.IsNullOrEmpty(discovered))
            {
                return new RemoteBackupReadResult(false, null, null, null, false, null);
            }

            _gistId = discovered;
        }

        var gist = await GetGistByIdAsync(_gistId, cancellation).ConfigureAwait(false);

        if (gist is null)
        {
            return new RemoteBackupReadResult(false, null, null, null, false, _gistId);
        }

        AssertSecretGist(gist);

        if (gist.Files is null || !gist.Files.TryGetValue(BackupFileName, out var file) || file is null)
        {
            return new RemoteBackupReadResult(false, null, ExtractVersion(gist), null, true, _gistId);
        }

        var content = file.Content ?? string.Empty;

        if (file.Truncated && !string.IsNullOrWhiteSpace(file.RawUrl))
        {
            content = await FetchRawGistFileAsync(file.RawUrl, cancellation).ConfigureAwait(false);
        }

        var version = ExtractVersion(gist);
        return new RemoteBackupReadResult(
            Exists: true,
            Content: content,
            Version: version,
            ContentSha256: ComputeSha256(content),
            HasStrongVersion: !string.IsNullOrEmpty(version),
            Location: _gistId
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

        if (string.IsNullOrEmpty(_gistId))
        {
            var existingId = await DiscoverSecretGistIdAsync(cancellation).ConfigureAwait(false);

            if (!string.IsNullOrEmpty(existingId))
            {
                throw new SyncProviderException(
                    SyncProviderErrorCode.Conflict,
                    "A Secret Gist with XLIDE settings already exists. Please preview again."
                );
            }

            var createBody = new GistCreateRequest(
                Description: "XLIDE Settings Backup (Secret)",
                Public: false,
                Files: new Dictionary<string, GistFileWrite>(StringComparer.Ordinal) { [BackupFileName] = new(content) }
            );

            using var createReq = CreateRequest(HttpMethod.Post, $"{_apiBase}/gists");
            createReq.Content = new StringContent(
                JsonSerializer.Serialize(createBody, GistJsonContext.Default.GistCreateRequest),
                new UTF8Encoding(false),
                "application/json"
            );

            using var createResp = await SendAsync(createReq, cancellation).ConfigureAwait(false);

            if (!createResp.IsSuccessStatusCode)
            {
                ThrowForStatus(createResp.StatusCode);
            }

            var createdRaw = await createResp.Content
                .ReadAsStringAsync(cancellation)
                .ConfigureAwait(false);
            var created = JsonSerializer.Deserialize(createdRaw, GistJsonContext.Default.GistResponse)
                ?? throw new SyncProviderException(SyncProviderErrorCode.Unknown, "Empty response when creating Gist.");
            _gistId = created.Id;
        }

        else
        {
            var current = await GetGistByIdAsync(_gistId, cancellation).ConfigureAwait(false)
                ?? throw new SyncProviderException(SyncProviderErrorCode.NotFound, "Target Gist no longer exists.");
            AssertSecretGist(current);

            var currentVersion = ExtractVersion(current);

            if (
                expectedPrevious is { Exists: true }
                && !string.IsNullOrEmpty(expectedPrevious.Version)
                && !string.Equals(expectedPrevious.Version, currentVersion, StringComparison.Ordinal)
            )
            {
                throw new SyncProviderException(SyncProviderErrorCode.Conflict, "Secret Gist changed before update.");
            }

            var patchBody = new GistPatchRequest(
                Files: new Dictionary<string, GistFileWrite?>(StringComparer.Ordinal)
                {
                    [BackupFileName] = new(content)
                }
            );

            using var patchReq = CreateRequest(HttpMethod.Patch, $"{_apiBase}/gists/{Uri.EscapeDataString(_gistId)}");
            patchReq.Content = new StringContent(
                JsonSerializer.Serialize(patchBody, GistJsonContext.Default.GistPatchRequest),
                new UTF8Encoding(false),
                "application/json"
            );

            using var patchResp = await SendAsync(patchReq, cancellation).ConfigureAwait(false);

            if (!patchResp.IsSuccessStatusCode)
            {
                ThrowForStatus(patchResp.StatusCode);
            }
        }

        // Verify written content by reading back.
        var expectedHash = ComputeSha256(content);
        var verified = await ReadAsync(cancellation).ConfigureAwait(false);

        if (!verified.Exists || !string.Equals(verified.ContentSha256, expectedHash, StringComparison.Ordinal))
        {
            throw new SyncProviderException(SyncProviderErrorCode.Conflict, "Post-write Gist verification failed.");
        }

        return new RemoteBackupWriteResult(verified.Version, expectedHash, _gistId);
    }

    public async Task DeleteAsync(RemoteBackupReadResult expectedPrevious, CancellationToken cancellation)
    {
        ArgumentNullException.ThrowIfNull(expectedPrevious);

        if (string.IsNullOrEmpty(_gistId))
        {
            return;
        }

        var current = await GetGistByIdAsync(_gistId, cancellation).ConfigureAwait(false);

        if (current is null)
        {
            return;
        }

        AssertSecretGist(current);
        var currentVersion = ExtractVersion(current);

        if (
            !string.IsNullOrEmpty(expectedPrevious.Version)
            && !string.Equals(expectedPrevious.Version, currentVersion, StringComparison.Ordinal)
        )
        {
            throw new SyncProviderException(SyncProviderErrorCode.Conflict, "Secret Gist changed before delete.");
        }

        var fileCount = current.Files?.Count ?? 0;

        if (fileCount <= 1)
        {
            using var delReq = CreateRequest(HttpMethod.Delete, $"{_apiBase}/gists/{Uri.EscapeDataString(_gistId)}");
            using var delResp = await SendAsync(delReq, cancellation).ConfigureAwait(false);

            if (delResp.StatusCode != HttpStatusCode.NotFound && !delResp.IsSuccessStatusCode)
            {
                ThrowForStatus(delResp.StatusCode);
            }
        }

        else
        {
            // Preserve other files in a shared Secret Gist by removing only the XLIDE backup file.
            var patchBody = new GistPatchRequest(
                Files: new Dictionary<string, GistFileWrite?>(StringComparer.Ordinal) { [BackupFileName] = null }
            );
            using var patchReq = CreateRequest(HttpMethod.Patch, $"{_apiBase}/gists/{Uri.EscapeDataString(_gistId)}");
            patchReq.Content = new StringContent(
                JsonSerializer.Serialize(patchBody, GistJsonContext.Default.GistPatchRequest),
                new UTF8Encoding(false),
                "application/json"
            );
            using var patchResp = await SendAsync(patchReq, cancellation).ConfigureAwait(false);

            if (!patchResp.IsSuccessStatusCode)
            {
                ThrowForStatus(patchResp.StatusCode);
            }
        }
    }

    public void Dispose()
    {
        if (_ownsHttp)
        {
            _http.Dispose();
        }
    }

    private async Task<GistResponse?> GetGistByIdAsync(string gistId, CancellationToken cancellation)
    {
        using var req = CreateRequest(HttpMethod.Get, $"{_apiBase}/gists/{Uri.EscapeDataString(gistId)}");
        using var resp = await SendAsync(req, cancellation).ConfigureAwait(false);

        if (resp.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        if (!resp.IsSuccessStatusCode)
        {
            ThrowForStatus(resp.StatusCode);
        }

        var raw = await resp.Content
            .ReadAsStringAsync(cancellation)
            .ConfigureAwait(false);
        return JsonSerializer.Deserialize(raw, GistJsonContext.Default.GistResponse);
    }

    private async Task<string?> DiscoverSecretGistIdAsync(CancellationToken cancellation)
    {
        var matches = new List<string>();
        using var req = CreateRequest(HttpMethod.Get, $"{_apiBase}/gists?per_page=100");
        using var resp = await SendAsync(req, cancellation).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            ThrowForStatus(resp.StatusCode);
        }

        var raw = await resp.Content
            .ReadAsStringAsync(cancellation)
            .ConfigureAwait(false);
        var list = JsonSerializer.Deserialize(raw, GistJsonContext.Default.ListGistResponse);

        if (list is null)
        {
            return null;
        }

        foreach (var gist in list)
        {
            if (gist.Public)
            {
                continue;
            }

            if (gist.Files is not null && gist.Files.ContainsKey(BackupFileName))
            {
                matches.Add(gist.Id);
            }
        }

        if (matches.Count > 1)
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.MultipleGistsFound,
                "Multiple Secret Gists contain xlide-settings.json. Please specify a Gist ID."
            );
        }

        return matches.Count == 1 ? matches[0] : null;
    }

    private async Task<string> FetchRawGistFileAsync(string rawUrl, CancellationToken cancellation)
    {
        if (!Uri.TryCreate(rawUrl, UriKind.Absolute, out var uri))
        {
            throw new SyncProviderException(SyncProviderErrorCode.Unknown, "Invalid Gist raw_url.");
        }

        var isLoopback = uri.IsLoopback && _apiBase.StartsWith("http://127.0.0.1", StringComparison.OrdinalIgnoreCase);

        if (
            !isLoopback
            && (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(uri.Host, "gist.githubusercontent.com", StringComparison.OrdinalIgnoreCase))
        )
        {
            throw new SyncProviderException(SyncProviderErrorCode.Forbidden, "Unexpected Gist raw_url host.");
        }

        // Never send the GitHub PAT to raw_url downloads.
        using var req = new HttpRequestMessage(HttpMethod.Get, uri);
        using var resp = await SendAsync(req, cancellation).ConfigureAwait(false);

        if (!resp.IsSuccessStatusCode)
        {
            ThrowForStatus(resp.StatusCode);
        }

        return await resp.Content
            .ReadAsStringAsync(cancellation)
            .ConfigureAwait(false);
    }

    private static void AssertSecretGist(GistResponse gist)
    {
        if (gist.Public)
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.PublicGistRejected,
                "Public Gists are rejected for settings sync. Use a Secret Gist."
            );
        }
    }

    private static string? ExtractVersion(GistResponse gist)
    {
        if (gist.History is { Count: > 0 } && !string.IsNullOrWhiteSpace(gist.History[0].Version))
        {
            return gist.History[0].Version;
        }

        return string.IsNullOrWhiteSpace(gist.UpdatedAt) ? null : gist.UpdatedAt;
    }

    private HttpRequestMessage CreateRequest(HttpMethod method, string url)
    {
        var req = new HttpRequestMessage(method, url);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _token);
        req.Headers.Accept.ParseAdd("application/vnd.github+json");
        req.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        return req;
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
                    "GitHub API returned an unexpected redirect."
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
                "GitHub API request timed out after 30 seconds."
            );
        }

        catch (HttpRequestException ex)
        {
            throw new SyncProviderException(
                SyncProviderErrorCode.NetworkError,
                $"GitHub network error: {ex.Message.Trim()}"
            );
        }
    }

    private static string ResolveApiBase(string? apiBaseOverride)
    {
        if (!string.IsNullOrWhiteSpace(apiBaseOverride))
        {
            return apiBaseOverride.TrimEnd('/');
        }
#if DEBUG
        if (Environment.GetEnvironmentVariable("XLIDE_TEST_GITHUB_API_BASE") is { Length: > 0 } envBase)
        {
            return envBase.TrimEnd('/');
        }
#endif
        return DefaultApiBase;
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
            HttpStatusCode.TooManyRequests => SyncProviderErrorCode.RateLimited,
            _ => SyncProviderErrorCode.Unknown
        };

        throw new SyncProviderException(
            code,
            string.Create(CultureInfo.InvariantCulture, $"GitHub API returned HTTP {(int)status}.")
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

internal sealed record GistFileWrite([property: JsonPropertyName("content")] string Content);

internal sealed record GistCreateRequest(
    [property: JsonPropertyName("description")] string Description,
    [property: JsonPropertyName("public")] bool Public,
    [property: JsonPropertyName("files")] Dictionary<string, GistFileWrite> Files
);

internal sealed record GistPatchRequest([property: JsonPropertyName("files")] Dictionary<string, GistFileWrite?> Files);

internal sealed record GistFileResponse(
    [property: JsonPropertyName("content")] string? Content,
    [property: JsonPropertyName("truncated")] bool Truncated,
    [property: JsonPropertyName("raw_url")] string? RawUrl
);

internal sealed record GistHistoryEntry([property: JsonPropertyName("version")] string? Version);

internal sealed record GistResponse(
    [property: JsonPropertyName("id")] string Id,
    [property: JsonPropertyName("public")] bool Public,
    [property: JsonPropertyName("updated_at")] string? UpdatedAt,
    [property: JsonPropertyName("files")] Dictionary<string, GistFileResponse?>? Files,
    [property: JsonPropertyName("history")] List<GistHistoryEntry>? History
);

[JsonSourceGenerationOptions(WriteIndented = false, DefaultIgnoreCondition = JsonIgnoreCondition.Never)]
[JsonSerializable(typeof(GistCreateRequest))]
[JsonSerializable(typeof(GistPatchRequest))]
[JsonSerializable(typeof(GistResponse))]
[JsonSerializable(typeof(List<GistResponse>))]
internal sealed partial class GistJsonContext : JsonSerializerContext;
