using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Channels;
using Jellyfin.Plugin.Nebula.Web;

namespace Jellyfin.Plugin.Nebula.Tests;

public sealed class AccountTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("nebula-tests").FullName;

    private string StorePath => Path.Combine(_folder, "accounts.json");

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public void AccountsSurviveRestart()
    {
        var account = new NebulaAccount(Guid.NewGuid(), "alice", "secret", DateTime.UtcNow);
        new AccountStore(StorePath).Set(account);

        Assert.Equal(account, new AccountStore(StorePath).Get(account.UserId));
        Assert.DoesNotContain("secret", account.ToString(), StringComparison.Ordinal);
        if (!OperatingSystem.IsWindows())
        {
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(StorePath));
        }

        Assert.True(new AccountStore(StorePath).Remove(account.UserId));
        Assert.Empty(new AccountStore(StorePath).GetAll());
    }

    [Fact]
    public void SlotsAreReusedOnceReleased()
    {
        var store = new AccountStore(StorePath);
        var (alice, bob) = (Guid.NewGuid(), Guid.NewGuid());
        store.Set(new NebulaAccount(alice, "alice", "a", DateTime.UtcNow));
        store.Set(new NebulaAccount(bob, "bob", "b", DateTime.UtcNow));
        var slots = new ChannelSlots(new AccountStore(StorePath), 1);

        Assert.Equal(alice, slots.GetAccount(0)!.UserId);
        Assert.True(slots.Assign(alice));
        Assert.False(slots.Assign(bob));
        slots.Release(alice);
        Assert.Null(slots.GetAccount(0));
        Assert.True(slots.Assign(bob));
    }

    [Theory]
    [InlineData(" abc123\n", "abc123")]
    [InlineData("\"abc123\"", "abc123")]
    [InlineData("nebula_auth.apiToken=abc123; other=1", "abc123")]
    [InlineData("nebula_auth.apiToken:\"abc123\"", "abc123")]
    [InlineData("nebula_auth.apiToken\tabc123", "abc123")]
    [InlineData("abc%3D", "abc=")]
    [InlineData(null, "")]
    public void AcceptsKeyAsCopied(string? input, string expected)
        => Assert.Equal(expected, NebulaController.CleanApiKey(input));

    [Fact]
    public void ItemPathRoundTrips()
    {
        var path = ItemPath.Root(Guid.NewGuid()).Append("channels").AppendVideo("video_episode:1");
        var parsed = ItemPath.TryParse(path.ToString())!.Value;

        Assert.Equal((path.UserId, "video_episode:1", path.ToString()), (parsed.UserId, parsed.VideoId, parsed.ToString()));
        Assert.Null(ItemPath.TryParse("something/else"));
        Assert.Null(ItemPath.TryParse(null));
    }

    [Fact]
    public void ReadsAccessToken()
    {
        // {"exp":1800000000,"is_anonymous":true}
        var token = AccessToken.Parse("e30.eyJleHAiOjE4MDAwMDAwMDAsImlzX2Fub255bW91cyI6dHJ1ZX0.sig", DateTimeOffset.UtcNow);

        Assert.Equal((1800000000, true), (token.ExpiresAt.ToUnixTimeSeconds(), token.IsAnonymous));
        Assert.Throws<NebulaException>(() => AccessToken.Parse("nonsense", DateTimeOffset.UtcNow));
    }
}
