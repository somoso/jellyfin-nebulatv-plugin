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
        var account = new AccountStore(StorePath).Link(Guid.NewGuid(), "alice", "secret");

        Assert.Equal(account, new AccountStore(StorePath).Get(account.UserId));
        Assert.DoesNotContain("secret", account.ToString(), StringComparison.Ordinal);
        Assert.DoesNotContain(account.ItemSecret, account.ToString(), StringComparison.Ordinal);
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
        store.Link(alice, "alice", "a");
        store.Link(bob, "bob", "b");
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
    public void LinkingAgainKeepsNameAndSecret()
    {
        var store = new AccountStore(StorePath);
        var first = store.Link(Guid.NewGuid(), "alice", "old");
        var second = store.Link(first.UserId, "renamed", "new");

        Assert.Equal(first with { ApiKey = "new", LinkedAt = second.LinkedAt }, second);
        Assert.Equal(64, first.ItemSecret.Length);
        Assert.NotEqual(first.ItemSecret, store.Link(Guid.NewGuid(), "bob", "b").ItemSecret);
    }

    [Fact]
    public void AccountsOfEarlierVersionsGetASecretOnce()
    {
        var (alice, bob) = (Guid.NewGuid(), Guid.NewGuid());
        File.WriteAllText(StorePath, $$"""
            [{"UserId":"{{alice}}","UserName":"alice","ApiKey":"a","LinkedAt":"2026-01-02T03:04:05Z"},
             {"UserId":"{{bob}}","UserName":"bob","ApiKey":"b","LinkedAt":"2026-01-03T03:04:05Z"}]
            """);
        var accounts = new AccountStore(StorePath).GetAll();

        Assert.Equal([(alice, "alice", "a"), (bob, "bob", "b")], accounts.Select(a => (a.UserId, a.UserName, a.ApiKey)));
        Assert.All(accounts, a => Assert.Equal(64, a.ItemSecret.Length));
        Assert.NotEqual(accounts[0].ItemSecret, accounts[1].ItemSecret);
        Assert.Equal(accounts, new AccountStore(StorePath).GetAll());
    }

    [Theory]
    [InlineData("alice", "Alice", "Alice 2")]
    [InlineData("\u212Aim", "kim", "kim 2")] // The Kelvin sign, which only has a lower case in common with a k.
    [InlineData("alice", "alic", "alic")]
    public void ChannelNamesAreUnique(string first, string second, string expected)
    {
        var store = new AccountStore(StorePath);
        store.Link(Guid.NewGuid(), first, "a");
        var other = store.Link(Guid.NewGuid(), second, "b");

        Assert.Equal(expected, other.UserName);
        Assert.Equal(expected, new AccountStore(StorePath).Get(other.UserId)!.UserName);
    }

    [Fact]
    public void NamesSharedInEarlierVersionsAreToldApart()
    {
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToList();
        string[] names = ["ALICE", "alice", "Alice 2", "bob"];
        int[] order = [2, 1, 3, 4];
        File.WriteAllText(StorePath, "[" + string.Join(',', ids.Select((id, i) =>
            $$"""{"UserId":"{{id}}","UserName":"{{names[i]}}","ApiKey":"k","LinkedAt":"2026-01-0{{order[i]}}T00:00:00Z"}""")) + "]");

        foreach (var store in new[] { new AccountStore(StorePath), new AccountStore(StorePath) })
        {
            Assert.Equal(["ALICE 3", "alice", "Alice 2", "bob"], ids.Select(id => store.Get(id)!.UserName));
        }
    }

    [Fact]
    public void ItemPathRoundTrips()
    {
        var store = new AccountStore(StorePath);
        var path = ItemPath.Root(store.Link(Guid.NewGuid(), "alice", "a")).Append("channels").AppendVideo("video_episode:1");
        var parsed = ItemPath.TryParse(path.ToString(), store)!.Value;

        Assert.Equal((path.UserId, "video_episode:1", path.ToString()), (parsed.UserId, parsed.VideoId, parsed.ToString()));
        Assert.Null(ItemPath.TryParse("something/else/entirely", store));
        Assert.Null(ItemPath.TryParse(null, store));
    }

    [Fact]
    public void ItemIdsDependOnTheSecret()
    {
        var store = new AccountStore(StorePath);
        var account = store.Link(Guid.NewGuid(), "alice", "a");
        var id = ItemPath.Root(account).AppendVideo("1").ToString();
        var other = ItemPath.Root(account with { ItemSecret = "other" }).AppendVideo("1").ToString();

        Assert.NotEqual(id, other);
        Assert.DoesNotContain(account.ItemSecret, id, StringComparison.Ordinal);
        Assert.NotNull(ItemPath.TryParse(id, store));
        Assert.Null(ItemPath.TryParse(other, store));
        Assert.Null(ItemPath.TryParse($"{account.UserId:N}/v=1", store)); // As in version 1.0.1.
        Assert.Null(ItemPath.TryParse(id.Replace("v=1", "v=2", StringComparison.Ordinal), store));
        store.Remove(account.UserId);
        Assert.Null(ItemPath.TryParse(id, store));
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
