using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Web;

namespace Jellyfin.Plugin.Nebula.Tests;

public class NebulaClientTests
{
    private static readonly TimeSpan _patience = TimeSpan.FromSeconds(10);

    private readonly FakeNebula _nebula = new();
    private readonly NebulaClient _client;

    public NebulaClientTests()
        => _client = new NebulaClient(_nebula, new AccountStore(Path.Combine(Path.GetTempPath(), Path.GetRandomFileName())));

    [Theory]
    [InlineData("abc%0Adef")]
    [InlineData("abc%0D%0Adef")]
    [InlineData("abc\ndef")]
    [InlineData("abc%00")]
    [InlineData("abc%7F")]
    [InlineData("abc%20def")]
    [InlineData("abc def")]
    [InlineData("abc%C3%A9")]
    public async Task MalformedKeysAreNotSent(string input)
    {
        await Assert.ThrowsAsync<NebulaAuthException>(() => VerifyAsync(NebulaController.CleanApiKey(input)));
        Assert.Empty(_nebula.Keys);
    }

    [Fact]
    public async Task OverlongKeysAreNotSent()
    {
        await Assert.ThrowsAsync<NebulaAuthException>(() => VerifyAsync(new string('a', 1025)));
        Assert.Empty(_nebula.Keys);
        await VerifyAsync(new string('a', 1024));
        await VerifyAsync("!~azAZ09+/=._-");
        Assert.Equal(2, _nebula.Keys.Count);
    }

    [Fact]
    public async Task AHangingKeyHoldsUpNobodyElse()
    {
        await VerifyAsync("cached");
        var hang = new TaskCompletionSource();
        _nebula.Delays["slow"] = hang.Task;
        var slow = VerifyAsync("slow");

        await VerifyAsync("cached").WaitAsync(_patience);
        await VerifyAsync("other").WaitAsync(_patience);
        Assert.False(slow.IsCompleted);
        Assert.Single(_nebula.Keys, "cached");

        hang.SetResult();
        await slow.WaitAsync(_patience);
    }

    [Fact]
    public async Task RequestsForTheSameKeyShareOneAuthorization()
    {
        var hang = new TaskCompletionSource();
        _nebula.Delays["key"] = hang.Task;
        using var cancellation = new CancellationTokenSource();
        var cancelled = _client.VerifyApiKeyAsync("key", cancellation.Token);
        var others = Enumerable.Range(0, 5).Select(_ => VerifyAsync("key")).ToList();

        await cancellation.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => cancelled);
        hang.SetResult();
        await Task.WhenAll(others).WaitAsync(_patience);
        Assert.Equal(["key"], _nebula.Keys);
    }

    [Fact]
    public async Task NothingIsKeptForRejectedKeys()
    {
        await Assert.ThrowsAsync<NebulaAuthException>(() => VerifyAsync("unknown"));
        await Assert.ThrowsAsync<NebulaAuthException>(() => VerifyAsync("unknown"));

        Assert.Equal(["unknown", "unknown"], _nebula.Keys);
        Assert.Equal(0, _client.KnownKeys);
        await VerifyAsync("known");
        Assert.Equal(1, _client.KnownKeys);
    }

    [Fact]
    public void LinkAttemptsAreLimitedPerUser()
    {
        var clock = new FakeClock();
        var limiter = new LinkLimiter(clock);
        var (alice, bob) = (Guid.NewGuid(), Guid.NewGuid());

        Assert.Null(limiter.TryBegin(alice));
        Assert.Contains("still running", limiter.TryBegin(alice), StringComparison.Ordinal);
        Assert.Null(limiter.TryBegin(bob));
        limiter.End(alice);
        for (var i = 1; i < LinkLimiter.MaxAttempts; i++)
        {
            Assert.Null(limiter.TryBegin(alice));
            limiter.End(alice);
        }

        Assert.Contains("too often", limiter.TryBegin(alice), StringComparison.Ordinal);
        clock.Advance(LinkLimiter.Window);
        Assert.Null(limiter.TryBegin(alice));
    }

    private Task VerifyAsync(string key) => _client.VerifyApiKeyAsync(key, CancellationToken.None);
}
