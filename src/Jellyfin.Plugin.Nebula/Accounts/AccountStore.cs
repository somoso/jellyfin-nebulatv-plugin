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
        _accounts = File.Exists(path)
            ? (JsonSerializer.Deserialize<List<NebulaAccount>>(File.ReadAllText(path)) ?? []).ToDictionary(a => a.UserId)
            : [];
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

    public void Set(NebulaAccount account)
    {
        lock (_lock)
        {
            Save(new Dictionary<Guid, NebulaAccount>(_accounts) { [account.UserId] = account });
            _accounts[account.UserId] = account;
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
