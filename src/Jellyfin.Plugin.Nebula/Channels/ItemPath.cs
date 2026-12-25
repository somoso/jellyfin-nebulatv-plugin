using System.Security.Cryptography;
using System.Text;
using Jellyfin.Plugin.Nebula.Accounts;

namespace Jellyfin.Plugin.Nebula.Channels;

/// <summary>
/// Builds and reads the ids given to Jellyfin: the user, a tag, then every folder on the way to the item.
/// </summary>
/// <remarks>
/// Jellyfin derives an item's identity from this id and an item can only be in one folder, so a video
/// listed in two folders needs two ids. Whoever knows the id can work out the identity, so the tag makes
/// it unpredictable. It is a keyed hash rather than the account's secret itself because Jellyfin shows
/// an item's id to anyone who can open that item, and one id must not give away the others.
/// </remarks>
internal readonly record struct ItemPath(NebulaAccount Account, string[] Segments)
{
    private const string VideoPrefix = "v=";

    public Guid UserId => Account.UserId;

    public string Last => Segments.Length == 0 ? string.Empty : Segments[^1];

    /// <summary>Gets the Nebula video id, or null for a folder.</summary>
    public string? VideoId => Last.StartsWith(VideoPrefix, StringComparison.Ordinal) ? Last[VideoPrefix.Length..] : null;

    public static ItemPath Root(NebulaAccount account) => new(account, []);

    /// <summary>Reads an id, or returns null unless it was made for an account that is still linked.</summary>
    public static ItemPath? TryParse(string? id, AccountStore accounts)
    {
        var parts = id?.Split('/');
        if (parts is not { Length: > 2 } || GetUserId(id) is not { } userId || accounts.Get(userId) is not { } account)
        {
            return null;
        }

        var path = new ItemPath(account, parts[2..]);
        return string.Equals(path.ToString(), id, StringComparison.Ordinal) ? path : null;
    }

    /// <summary>Gets the user an id was made for, in this or an earlier version, without checking it.</summary>
    public static Guid? GetUserId(string? id)
        => Guid.TryParseExact(id?.Split('/')[0], "N", out var userId) ? userId : null;

    public ItemPath Append(string segment) => new(Account, [.. Segments, segment]);

    public ItemPath AppendVideo(string videoId) => Append(VideoPrefix + videoId);

    public override string ToString()
    {
        var path = string.Join('/', Segments);
        var hash = HMACSHA256.HashData(Encoding.UTF8.GetBytes(Account.ItemSecret), Encoding.UTF8.GetBytes(path));
        return $"{Account.UserId:N}/{Convert.ToHexStringLower(hash.AsSpan(0, 16))}/{path}";
    }
}
