using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MediaBrowser.Common.Configuration;

namespace Jellyfin.Plugin.Nebula.Accounts;

/// <summary>Persists linked accounts in a file only the server's own user can read.</summary>
public sealed class AccountStore
{
    private readonly string _path;
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, NebulaAccount> _accounts;

    public AccountStore(string path)
    {
        _path = path;
        List<NebulaAccount> saved = File.Exists(path)
            ? JsonSerializer.Deserialize<List<NebulaAccount>>(File.ReadAllText(path)) ?? []
            : [];
        var accounts = Complete(saved);
        _accounts = accounts.ToDictionary(a => a.UserId);
        if (!accounts.SequenceEqual(saved))
        {
            Save(_accounts);
        }
    }

    public static string GetPath(IApplicationPaths paths)
        => Path.Combine(paths.PluginConfigurationsPath, "Jellyfin.Plugin.Nebula.accounts.json");

    public NebulaAccount? Get(Guid userId)
    {
        lock (_lock)
        {
            return _accounts.GetValueOrDefault(userId);
        }
    }

    public IReadOnlyList<NebulaAccount> GetAll()
    {
        lock (_lock)
        {
            return _accounts.Values.OrderBy(a => a.LinkedAt).ToList();
        }
    }

    /// <summary>Links a user, who keeps their channel's name and item ids when linking again.</summary>
    public NebulaAccount Link(Guid userId, string userName, string apiKey)
    {
        lock (_lock)
        {
            var existing = _accounts.GetValueOrDefault(userId);
            var account = new NebulaAccount(
                userId,
                existing?.UserName ?? GetUniqueName(userName, _accounts.Values.Select(a => a.UserName)),
                apiKey,
                DateTime.UtcNow,
                existing?.ItemSecret ?? CreateSecret());
            Save(new Dictionary<Guid, NebulaAccount>(_accounts) { [userId] = account });
            _accounts[userId] = account;
            return account;
        }
    }

    public bool Remove(Guid userId)
    {
        lock (_lock)
        {
            if (!_accounts.ContainsKey(userId))
            {
                return false;
            }

            var remaining = new Dictionary<Guid, NebulaAccount>(_accounts);
            remaining.Remove(userId);
            Save(remaining);
            return _accounts.Remove(userId);
        }
    }

    private static string CreateSecret() => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32));

    /// <summary>Adds what accounts saved by earlier versions can lack: a secret, and a name of their own.</summary>
    private static List<NebulaAccount> Complete(List<NebulaAccount> saved)
    {
        var names = saved.ConvertAll(a => a.UserName);
        var used = new List<string>();
        var accounts = new List<NebulaAccount>();
        foreach (var account in saved.OrderBy(a => a.LinkedAt))
        {
            // Whoever linked first keeps a shared name, and nobody gets a name that is somebody else's.
            var name = used.Exists(n => IsSameName(n, account.UserName))
                ? GetUniqueName(account.UserName, names.Concat(used))
                : account.UserName;
            used.Add(name);
            accounts.Add(account with
            {
                UserName = name,
                ItemSecret = string.IsNullOrEmpty(account.ItemSecret) ? CreateSecret() : account.ItemSecret
            });
        }

        return accounts;
    }

    private static string GetUniqueName(string name, IEnumerable<string> taken)
    {
        var others = taken.ToList();
        var unique = name;
        for (var i = 2; others.Exists(n => IsSameName(n, unique)); i++)
        {
            unique = string.Create(CultureInfo.InvariantCulture, $"{name} {i}");
        }

        return unique;
    }

    /// <summary>
    /// Jellyfin compares channel names by their upper case in one place and by their lower case in
    /// another, which isn't the same for every letter.
    /// </summary>
    private static bool IsSameName(string a, string b)
        => string.Equals(a.ToLowerInvariant(), b.ToLowerInvariant(), StringComparison.OrdinalIgnoreCase);

    private void Save(Dictionary<Guid, NebulaAccount> accounts)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
        var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        // Written aside and moved into place so a crash can't leave a half-written file.
        var temp = _path + ".tmp";
        File.Delete(temp);
        using (var stream = new FileStream(temp, options))
        {
            JsonSerializer.Serialize(stream, accounts.Values.ToList());
        }

        File.Move(temp, _path, true);
    }
}
