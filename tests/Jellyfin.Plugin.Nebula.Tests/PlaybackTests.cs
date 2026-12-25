using Jellyfin.Plugin.Nebula.Playback;

namespace Jellyfin.Plugin.Nebula.Tests;

public class PlaybackTests
{
    private readonly FakeClock _clock = new();

    [Fact]
    public void TicketsEndHoweverOftenTheyAreUsed()
    {
        var tickets = new StreamTickets(_clock);
        var user = Guid.NewGuid();
        var first = tickets.Issue(user, "1");
        Assert.NotEqual(first, tickets.Issue(user, "2"));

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

        _clock.Advance(step);
        Assert.NotNull(tickets.Redeem(first));
        _clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Null(tickets.Redeem(first));
        Assert.Equal((user, "1"), tickets.Redeem(second));
        Assert.Equal(second, tickets.Issue(user, "1"));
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
}
