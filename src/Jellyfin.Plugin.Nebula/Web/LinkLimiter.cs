namespace Jellyfin.Plugin.Nebula.Web;

/// <summary>Keeps a user from checking keys with Nebula at a high rate.</summary>
public sealed class LinkLimiter(TimeProvider? timeProvider = null)
{
    internal const int MaxAttempts = 10;

    internal static readonly TimeSpan Window = TimeSpan.FromMinutes(10);

    private readonly TimeProvider _time = timeProvider ?? TimeProvider.System;
    private readonly Dictionary<Guid, List<DateTimeOffset>> _attempts = [];
    private readonly HashSet<Guid> _running = [];
    private readonly Lock _lock = new();

    /// <summary>Starts an attempt, which lasts until <see cref="End"/>.</summary>
    /// <returns>Null, or what to tell the user if they have to wait.</returns>
    public string? TryBegin(Guid userId)
    {
        lock (_lock)
        {
            var now = _time.GetUtcNow();
            foreach (var (user, times) in _attempts)
            {
                times.RemoveAll(t => now - t >= Window);
                if (times.Count == 0)
                {
                    _attempts.Remove(user);
                }
            }

            if (_running.Contains(userId))
            {
                return "Your last attempt to link an account is still running. Wait a moment and try again.";
            }

            var attempts = _attempts.GetValueOrDefault(userId) ?? [];
            if (attempts.Count >= MaxAttempts)
            {
                return "You have tried to link an account too often. Wait a few minutes and try again.";
            }

            attempts.Add(now);
            _attempts[userId] = attempts;
            _running.Add(userId);
            return null;
        }
    }

    /// <summary>Ends an attempt that <see cref="TryBegin"/> started.</summary>
    public void End(Guid userId)
    {
        lock (_lock)
        {
            _running.Remove(userId);
        }
    }
}
