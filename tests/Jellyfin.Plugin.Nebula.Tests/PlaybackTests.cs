using System.Reflection;
using System.Security.Claims;
using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Channels;
using Jellyfin.Plugin.Nebula.Playback;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Entities;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Jellyfin.Plugin.Nebula.Tests;

public sealed class PlaybackTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("nebula-tests").FullName;
    private readonly FakeClock _clock = new();

    public void Dispose() => Directory.Delete(_folder, true);

    [Fact]
    public async Task OnlyTheOwnerGetsAMediaSource()
    {
        var accounts = new AccountStore(Path.Combine(_folder, "accounts.json"));
        var alice = accounts.Link(Guid.NewGuid(), "alice", "a");
        var http = new HttpContextAccessor();
        var streams = new StreamService(new NebulaClient(new FakeNebula(), accounts), DispatchProxy.Create<IServerApplicationHost, Stub>());
        var provider = new NebulaMediaSourceProvider(accounts, streams, http, NullLogger<NebulaMediaSourceProvider>.Instance);
        var item = new Video { Id = Guid.NewGuid(), ChannelId = Guid.NewGuid(), RunTimeTicks = 5, ExternalId = ItemPath.Root(alice).AppendVideo("1").ToString() };

        async Task<int> CountAsync(HttpContext? request)
        {
            http.HttpContext = request;
            return (await provider.GetMediaSources(item, CancellationToken.None)).Count();
        }

        // Twice, as nobody may get what was loaded for the owner.
        for (var i = 0; i < 2; i++)
        {
            Assert.Equal(0, await CountAsync(Request(Guid.NewGuid())));
            Assert.Equal(0, await CountAsync(new DefaultHttpContext()));
            Assert.Equal(0, await CountAsync(new DefaultHttpContext { Request = { Path = $"/Videos/{item.Id}/stream" } }));
            Assert.Equal(0, await CountAsync(new DefaultHttpContext { Request = { Path = $"/Videos/{item.Id}/{item.Id:N}/Subtitles/0/0/Stream.vtt" } }));
            Assert.Equal(0, await CountAsync(Request(Guid.Empty)));
            Assert.Equal(0, await CountAsync(Request(alice.UserId, login: false)));
            Assert.Equal(1, await CountAsync(Request(alice.UserId)));
            Assert.Equal(1, await CountAsync(Request(Guid.Empty, apiKey: true)));
            Assert.Equal(1, await CountAsync(null));
        }

        var source = Assert.Single(await provider.GetMediaSources(item, CancellationToken.None));
        Assert.Equal((item.Id.ToString("N"), 5), (source.Id, source.RunTimeTicks));

        item.ExternalId = $"{alice.UserId:N}/v=1";
        Assert.Equal(0, await CountAsync(Request(alice.UserId)));
    }

    [Fact]
    public void TicketsEndHoweverOftenTheyAreUsed()
    {
        var tickets = new StreamTickets(_clock);
        var user = Guid.NewGuid();
        var first = tickets.Issue(user, "1");
        Assert.NotEqual(first, tickets.Issue(user, "2"));

        Assert.InRange(StreamTickets.MaxLifetime, TimeSpan.Zero, TimeSpan.FromDays(7));
        var step = TimeSpan.FromHours(12);
        for (var age = TimeSpan.Zero; age < StreamTickets.MaxLifetime - StreamTickets.MinRemaining; age += step)
        {
            _clock.Advance(step);
            Assert.Equal((user, "1"), tickets.Redeem(first));
            Assert.Equal(first, tickets.Issue(user, "1"));
        }

        _clock.Advance(step);
        var second = tickets.Issue(user, "1");
        Assert.NotEqual(first, second);
        Assert.Equal((user, "1"), tickets.Redeem(first));

        _clock.Advance(StreamTickets.MinRemaining - step);
        Assert.NotNull(tickets.Redeem(first));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(tickets.Redeem(first));
        Assert.Equal((user, "1"), tickets.Redeem(second));
        Assert.Equal(second, tickets.Issue(user, "1"));
    }

    [Fact]
    public void AVideoCanBePausedOverAWeekend()
    {
        var tickets = new StreamTickets(_clock);
        var user = Guid.NewGuid();
        var ticket = tickets.Issue(user, "1");

        // Even if the ticket is as old as it can be when it is given out again.
        for (var i = 0; i < 2; i++)
        {
            _clock.Advance((StreamTickets.MaxLifetime - StreamTickets.MinRemaining) / 2);
            Assert.Equal(ticket, tickets.Issue(user, "1"));
        }

        _clock.Advance(new DateTime(2026, 1, 5, 9, 0, 0) - new DateTime(2026, 1, 2, 18, 0, 0)); // Friday evening to Monday morning.
        Assert.NotNull(tickets.Redeem(ticket));
    }

    [Fact]
    public void UnusedAndRevokedTicketsEnd()
    {
        var tickets = new StreamTickets(_clock);
        var (alice, bob) = (Guid.NewGuid(), Guid.NewGuid());
        var (first, second) = (tickets.Issue(alice, "1"), tickets.Issue(bob, "1"));

        tickets.Revoke(alice);
        Assert.Null(tickets.Redeem(first));
        Assert.NotNull(tickets.Redeem(second));
        _clock.Advance(StreamTickets.IdleLifetime + TimeSpan.FromSeconds(1));
        Assert.Null(tickets.Redeem(second));
    }

    private static DefaultHttpContext Request(Guid user, bool apiKey = false, bool login = true)
        => new()
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim("Jellyfin-UserId", user.ToString("N")), new Claim("Jellyfin-IsApiKey", apiKey.ToString())], login ? "Jellyfin" : null))
        };
}
