using System.Collections.Concurrent;
using System.Security.Cryptography;

namespace Jellyfin.Plugin.Nebula.Playback;

/// <summary>Unguessable keys that each give access to one user's stream of one video for a while.</summary>
internal sealed class StreamTickets(TimeProvider time)
{
    /// <summary>How long a ticket works without being used, enough for a video that is paused over a weekend.</summary>
    internal static readonly TimeSpan IdleLifetime = TimeSpan.FromDays(3);

    /// <summary>How long a ticket works at most, however often it is used.</summary>
    internal static readonly TimeSpan MaxLifetime = TimeSpan.FromDays(7);

    /// <summary>
    /// What a ticket has to have left to be given out again. A playback keeps the ticket it started with,
    /// so this is how long after starting it can at least be continued.
    /// </summary>
    internal static readonly TimeSpan MinRemaining = IdleLifetime;

    private readonly ConcurrentDictionary<string, Ticket> _tickets = new(StringComparer.Ordinal);
    private readonly Lock _lock = new();

    /// <summary>Gets a ticket for a video, the same one as before unless that ends soon.</summary>
    public string Issue(Guid userId, string videoId)
    {
        lock (_lock)
        {
            var now = time.GetUtcNow();
            foreach (var (key, ticket) in _tickets)
            {
                if (!ticket.IsValid(now))
                {
                    _tickets.TryRemove(key, out _);
                }
                else if (ticket.UserId == userId && ticket.VideoId == videoId && ticket.IssuedAt + MaxLifetime - now >= MinRemaining)
                {
                    _tickets[key] = ticket with { LastUsed = now };
                    return key;
                }
            }

            var created = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));
            _tickets[created] = new Ticket(userId, videoId, now, now);
            return created;
        }
    }

    /// <summary>Gets what a ticket is for, or null if it isn't valid.</summary>
    public (Guid UserId, string VideoId)? Redeem(string key)
    {
        var now = time.GetUtcNow();
        if (!_tickets.TryGetValue(key, out var ticket) || !ticket.IsValid(now))
        {
            return null;
        }

        _tickets.TryUpdate(key, ticket with { LastUsed = now }, ticket);
        return (ticket.UserId, ticket.VideoId);
    }

    /// <summary>Invalidates a user's tickets.</summary>
    public void Revoke(Guid userId)
    {
        lock (_lock)
        {
            foreach (var (key, ticket) in _tickets)
            {
                if (ticket.UserId == userId)
                {
                    _tickets.TryRemove(key, out _);
                }
            }
        }
    }

    private sealed record Ticket(Guid UserId, string VideoId, DateTimeOffset IssuedAt, DateTimeOffset LastUsed)
    {
        public bool IsValid(DateTimeOffset now) => now - LastUsed <= IdleLifetime && now - IssuedAt <= MaxLifetime;
    }
}
