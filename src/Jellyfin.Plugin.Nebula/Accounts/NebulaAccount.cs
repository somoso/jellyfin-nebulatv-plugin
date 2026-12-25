namespace Jellyfin.Plugin.Nebula.Accounts;

/// <summary>A Jellyfin user's link to a Nebula account.</summary>
/// <param name="UserId">The Jellyfin user.</param>
/// <param name="UserName">The user's name when linking. It names the channel, so it must stay put.</param>
/// <param name="ApiKey">The long-lived Nebula key. The Nebula password is never stored.</param>
/// <param name="LinkedAt">When the account was linked.</param>
public sealed record NebulaAccount(Guid UserId, string UserName, string ApiKey, DateTime LinkedAt)
{
    /// <summary>Keeps the key out of anything that logs the record.</summary>
    public override string ToString() => $"NebulaAccount({UserId:N})";
}
