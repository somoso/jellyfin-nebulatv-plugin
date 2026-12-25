using System.Buffers.Text;
using System.Net;
using System.Reflection;
using System.Text;

namespace Jellyfin.Plugin.Nebula.Tests;

/// <summary>A clock that only moves when told to.</summary>
internal sealed class FakeClock : TimeProvider
{
    private DateTimeOffset _now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public override DateTimeOffset GetUtcNow() => _now;

    public void Advance(TimeSpan time) => _now += time;
}

/// <summary>Answers HTTP requests in place of Nebula, and keeps the keys it was sent.</summary>
internal sealed class FakeNebula : HttpMessageHandler, IHttpClientFactory
{
    public const string Playlist = "#EXTM3U\n#EXT-X-STREAM-INF:BANDWIDTH=800000,RESOLUTION=640x360,CODECS=\"avc1.42c01e,mp4a.40.2\"\nv.m3u8\n";

    private readonly List<string> _keys = [];

    /// <summary>Gets what the answer for a key waits for.</summary>
    public Dictionary<string, Task> Delays { get; } = [];

    public IReadOnlyList<string> Keys
    {
        get
        {
            lock (_keys)
            {
                return [.. _keys];
            }
        }
    }

    public static string CreateToken(bool anonymous = false)
        => $"e30.{Base64Url.EncodeToString(Encoding.UTF8.GetBytes($$"""{"exp":{{DateTimeOffset.UtcNow.AddHours(1).ToUnixTimeSeconds()}},"is_anonymous":{{(anonymous ? "true" : "false")}}}"""))}.sig";

    public HttpClient CreateClient(string name) => new(this, false);

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        if (!request.RequestUri!.AbsolutePath.EndsWith("/authorization/", StringComparison.Ordinal))
        {
            return Answer(request, Playlist);
        }

        var key = request.Headers.GetValues("Authorization").Single()["Token ".Length..];
        lock (_keys)
        {
            _keys.Add(key);
        }

        if (Delays.TryGetValue(key, out var delay))
        {
            await delay.WaitAsync(cancellationToken);
        }

        return Answer(request, $$"""{"token":"{{CreateToken(key.StartsWith("unknown", StringComparison.Ordinal))}}"}""");
    }

    private static HttpResponseMessage Answer(HttpRequestMessage request, string text)
        => new(HttpStatusCode.OK) { Content = new StringContent(text), RequestMessage = request };
}

/// <summary>Implements an interface with members that return their type's default value.</summary>
public class Stub : DispatchProxy
{
    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        => targetMethod!.ReturnType.IsValueType && targetMethod.ReturnType != typeof(void) ? Activator.CreateInstance(targetMethod.ReturnType) : null;
}
