using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.Nebula.Accounts;
using MediaBrowser.Common.Net;

namespace Jellyfin.Plugin.Nebula.Api;

/// <summary>Talks to Nebula's (undocumented) web API.</summary>
public sealed class NebulaClient(IHttpClientFactory httpClientFactory, AccountStore accounts)
{
    private const int PageSize = 50;
    private const int MaxApiKeyLength = 1024;

    private static readonly TimeSpan _requestTimeout = TimeSpan.FromSeconds(30);

    // Overridable so that the plugin can be run against a stand-in during development.
    private static readonly Uri _authorizationUrl = Endpoint("NEBULA_AUTHORIZATION_URL", "https://users.api.nebula.app/api/v1/authorization/");
    private static readonly Uri _content = Endpoint("NEBULA_CONTENT_URL", "https://content.api.nebula.app/");

    private readonly ConcurrentDictionary<string, AccessToken> _tokens = new(StringComparer.Ordinal);

    /// <summary>The requests for a token that are under way, by API key.</summary>
    private readonly Dictionary<string, Task<AccessToken>> _authorizations = new(StringComparer.Ordinal);
    private readonly Lock _authorizationLock = new();

    /// <summary>Gets how many keys something is held in memory for.</summary>
    internal int KnownKeys
    {
        get
        {
            lock (_authorizationLock)
            {
                return _tokens.Keys.Union(_authorizations.Keys).Count();
            }
        }
    }

    /// <summary>Checks that an API key belongs to a signed-in Nebula account.</summary>
    public Task VerifyApiKeyAsync(string apiKey, CancellationToken cancellationToken)
        => GetTokenAsync(apiKey, TimeSpan.Zero, cancellationToken);

    /// <summary>Loads a list, following pages until <paramref name="limit"/> entries.</summary>
    public async Task<IReadOnlyList<T>> GetListAsync<T>(
        Guid userId, string path, IEnumerable<(string Key, string Value)> query, int limit, CancellationToken cancellationToken)
    {
        var parameters = query.Append(("page_size", Math.Min(limit, PageSize).ToString(System.Globalization.CultureInfo.InvariantCulture)));
        var url = new Uri(_content, path + "?" + string.Join('&', parameters.Select(p => $"{p.Item1}={Uri.EscapeDataString(p.Item2)}")));

        var results = new List<T>();
        while (true)
        {
            var page = await GetAsync<NebulaPage<T>>(userId, url, cancellationToken).ConfigureAwait(false);
            results.AddRange(page.Results ?? []);
            if (results.Count >= limit || page.Results is not { Count: > 0 } || string.IsNullOrEmpty(page.Next))
            {
                return results.Count > limit ? results.GetRange(0, limit) : results;
            }

            var next = new Uri(url, page.Next);
            if (next == url || !string.Equals(next.Authority, _content.Authority, StringComparison.OrdinalIgnoreCase) || next.Scheme != _content.Scheme)
            {
                // The access token goes along with the request, so never follow a link to somewhere else.
                throw new NebulaException("Nebula returned an unexpected link to the next page.");
            }

            url = next;
        }
    }

    /// <summary>Gets how far the user got in each video. Unwatched videos are left out.</summary>
    public async Task<IReadOnlyDictionary<string, NebulaProgress>> GetProgressAsync(
        Guid userId, IEnumerable<string> videoIds, CancellationToken cancellationToken)
    {
        var progress = new Dictionary<string, NebulaProgress>(StringComparer.Ordinal);
        foreach (var chunk in videoIds.Distinct(StringComparer.Ordinal).Chunk(PageSize))
        {
            var results = await GetListAsync<NebulaEngagement>(
                userId, "video_episodes/engagement/", [("ids", string.Join(',', chunk))], chunk.Length, cancellationToken).ConfigureAwait(false);
            foreach (var result in results)
            {
                if (result.Progress is not null)
                {
                    progress[result.Id] = result.Progress;
                }
            }
        }

        return progress;
    }

    /// <summary>Stores a playback position in seconds.</summary>
    public Task SetPositionAsync(Guid userId, string videoId, int seconds, CancellationToken cancellationToken)
        => PatchProgressAsync(userId, videoId, new { value = seconds }, cancellationToken);

    /// <summary>Marks a video as watched.</summary>
    public Task SetCompletedAsync(Guid userId, string videoId, CancellationToken cancellationToken)
        => PatchProgressAsync(userId, videoId, new { completed = true }, cancellationToken);

    /// <summary>Marks a video as not watched.</summary>
    public Task ClearProgressAsync(Guid userId, string videoId, CancellationToken cancellationToken)
        => PatchProgressAsync(userId, videoId, new { value = 0, completed = false }, cancellationToken);

    /// <summary>Gets a video's HLS master playlist and the address it was finally served from.</summary>
    public async Task<(string Playlist, Uri Address)> GetManifestAsync(Guid userId, string videoId, CancellationToken cancellationToken)
    {
        // The playlist is requested right before playing, but a token close to expiry could cut that short.
        var token = await GetTokenAsync(GetApiKey(userId), TimeSpan.FromMinutes(5), cancellationToken).ConfigureAwait(false);
        var url = new Uri(_content, $"video_episodes/{Uri.EscapeDataString(videoId)}/manifest.m3u8?token={Uri.EscapeDataString(token.Value)}&platform=web&all_manifest=true");
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
        {
            _tokens.TryRemove(GetApiKey(userId), out _);
            throw new NebulaException("Nebula refused to play this video. Check that the account has an active subscription.", response.StatusCode);
        }

        EnsureSuccess(response);
        return (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), response.RequestMessage?.RequestUri ?? url);
    }

    /// <summary>Downloads a text file that a playlist refers to. No credentials are sent.</summary>
    public async Task<(string Text, Uri Address)> GetTextAsync(Uri url, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        using var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
        EnsureSuccess(response);
        return (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false), response.RequestMessage?.RequestUri ?? url);
    }

    private static Uri Endpoint(string variable, string fallback)
        => new(Environment.GetEnvironmentVariable(variable) is { Length: > 0 } value ? value : fallback);

    /// <summary>Unlike JsonContent this sends a Content-Length, which not every server can do without.</summary>
    private static StringContent ToJson(object body)
        => new(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (!response.IsSuccessStatusCode)
        {
            // Path only: the query can hold a token.
            throw new NebulaException(
                $"Nebula answered {(int)response.StatusCode} for {response.RequestMessage?.RequestUri?.AbsolutePath}", response.StatusCode);
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(cancellationToken).ConfigureAwait(false)
                ?? throw new NebulaException("Nebula returned an empty answer.");
        }
        catch (JsonException ex)
        {
            throw new NebulaException($"Nebula returned an answer in an unknown format: {ex.Message}");
        }
    }

    private async Task<T> GetAsync<T>(Guid userId, Uri url, CancellationToken cancellationToken)
    {
        using var response = await SendAuthorizedAsync(userId, () => new HttpRequestMessage(HttpMethod.Get, url), cancellationToken).ConfigureAwait(false);
        return await ReadAsync<T>(response, cancellationToken).ConfigureAwait(false);
    }

    private async Task PatchProgressAsync(Guid userId, string videoId, object body, CancellationToken cancellationToken)
    {
        var url = new Uri(_content, $"video_episodes/{Uri.EscapeDataString(videoId)}/progress/");
        using var response = await SendAuthorizedAsync(
            userId,
            () => new HttpRequestMessage(HttpMethod.Patch, url) { Content = ToJson(body) },
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Sends a request with the user's token, retrying once with a new token if it is rejected.</summary>
    private async Task<HttpResponseMessage> SendAuthorizedAsync(
        Guid userId, Func<HttpRequestMessage> createRequest, CancellationToken cancellationToken)
    {
        var apiKey = GetApiKey(userId);
        for (var attempt = 0; ; attempt++)
        {
            var token = await GetTokenAsync(apiKey, TimeSpan.FromMinutes(1), cancellationToken).ConfigureAwait(false);
            using var request = createRequest();
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.Value);
            var response = await SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                return response;
            }

            using (response)
            {
                if (attempt == 0 && response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                {
                    _tokens.TryRemove(apiKey, out _);
                    continue;
                }

                EnsureSuccess(response);
            }
        }
    }

    private string GetApiKey(Guid userId)
        => accounts.Get(userId)?.ApiKey ?? throw new NebulaAuthException("No Nebula account is linked.");

    private Task<AccessToken> GetTokenAsync(string apiKey, TimeSpan minimumLifetime, CancellationToken cancellationToken)
    {
        lock (_authorizationLock)
        {
            var now = DateTimeOffset.UtcNow;
            if (_tokens.TryGetValue(apiKey, out var cached)
                && (cached.ExpiresAt - now > minimumLifetime || now - cached.IssuedAt < TimeSpan.FromSeconds(10)))
            {
                return Task.FromResult(cached);
            }

            if (!_authorizations.TryGetValue(apiKey, out var authorization))
            {
                // Others may come to wait for it, so it goes on when this caller gives up.
                authorization = Task.Run(() => AuthorizeAsync(apiKey), CancellationToken.None);
                _authorizations[apiKey] = authorization;
            }

            return authorization.WaitAsync(cancellationToken);
        }
    }

    private async Task<AccessToken> AuthorizeAsync(string apiKey)
    {
        try
        {
            // Anything else can't be a key, and could change the request.
            if (apiKey.Length > MaxApiKeyLength || !apiKey.All(c => c is > ' ' and <= '~'))
            {
                throw new NebulaAuthException("That is not a valid Nebula API key.");
            }

            var now = DateTimeOffset.UtcNow;
            using var request = new HttpRequestMessage(HttpMethod.Post, _authorizationUrl);
            request.Headers.TryAddWithoutValidation("Authorization", $"Token {apiKey}");
            using var response = await SendAsync(request, CancellationToken.None).ConfigureAwait(false);
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new NebulaAuthException("Nebula no longer accepts this login. Link the account again.", response.StatusCode);
            }

            EnsureSuccess(response);
            var authorization = await ReadAsync<AuthorizationResponse>(response, CancellationToken.None).ConfigureAwait(false);
            var token = AccessToken.Parse(authorization.Token ?? string.Empty, now);
            if (token.IsAnonymous)
            {
                // Nebula hands out guest tokens for keys it doesn't recognize.
                throw new NebulaAuthException("Nebula no longer accepts this login. Link the account again.");
            }

            foreach (var expired in _tokens.Where(t => t.Value.ExpiresAt < now))
            {
                _tokens.TryRemove(expired);
            }

            _tokens[apiKey] = token;
            return token;
        }
        finally
        {
            lock (_authorizationLock)
            {
                _authorizations.Remove(apiKey);
            }
        }
    }

    private async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_requestTimeout);
        try
        {
            return await httpClientFactory.CreateClient(NamedClient.Default).SendAsync(request, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new NebulaException($"Nebula took too long to answer {request.RequestUri?.AbsolutePath}");
        }
        catch (HttpRequestException ex)
        {
            throw new NebulaException($"Could not reach Nebula: {ex.Message}");
        }
    }

    private sealed record AuthorizationResponse([property: JsonPropertyName("token")] string? Token);
}
