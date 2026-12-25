namespace Jellyfin.Plugin.Nebula.Accounts;

/// <summary>
/// Assigns each linked account to one of the channels registered at startup.
/// </summary>
/// <remarks>
/// Every linked user gets a channel of their own because Jellyfin stores one shared item tree per
/// channel. With a single channel, users would overwrite and see each other's libraries.
/// </remarks>
public sealed class ChannelSlots
{
    private readonly AccountStore _store;
    private readonly Guid?[] _slots;
    private readonly Lock _lock = new();

    public ChannelSlots(AccountStore store, int capacity)
    {
        _store = store;
        _slots = new Guid?[capacity];
        foreach (var account in store.GetAll().Take(capacity))
        {
            Assign(account.UserId);
        }
    }

    public int Capacity => _slots.Length;

    /// <summary>Gets the account in a slot, or null while the slot is free.</summary>
    public NebulaAccount? GetAccount(int slot)
    {
        lock (_lock)
        {
            return _slots[slot] is { } userId ? _store.Get(userId) : null;
        }
    }

    /// <summary>Gives the user a slot, keeping the one they have.</summary>
    /// <returns>False when all slots are taken, which a server restart resolves.</returns>
    public bool Assign(Guid userId)
    {
        lock (_lock)
        {
            if (Array.IndexOf(_slots, userId) >= 0)
            {
                return true;
            }

            var free = Array.IndexOf(_slots, null);
            if (free < 0)
            {
                return false;
            }

            _slots[free] = userId;
            return true;
        }
    }

    public void Release(Guid userId)
    {
        lock (_lock)
        {
            var index = Array.IndexOf(_slots, userId);
            if (index >= 0)
            {
                _slots[index] = null;
            }
        }
    }
}
