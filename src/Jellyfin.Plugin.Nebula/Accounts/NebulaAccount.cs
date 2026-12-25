namespace Jellyfin.Plugin.Nebula.Accounts;

/// <summary>A Jellyfin user's link to a Nebula account.</summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="UserName">The user's name when linking, made unique. It names the channel, so it must stay put.</param>
/// <param name="ApiKey">The long-lived Nebula key from the user's browser session.</param>
/// <param name="LinkedAt">When the account was linked.</param>
/// <param name="ItemSecret">Random, and makes the ids of the user's items unpredictable. See <see cref="Channels.ItemPath"/>.</param>
public sealed record NebulaAccount(Guid UserId, string UserName, string ApiKey, DateTime LinkedAt, string ItemSecret)
{
    /// <summary>Keeps the key and the secret out of anything that logs the record.</summary>
    public override string ToString() => $"NebulaAccount({UserId:N})";
}
