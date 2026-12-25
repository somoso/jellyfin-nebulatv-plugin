using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.Nebula.Configuration;

/// <summary>
/// Server-wide settings. Account credentials are deliberately not here: the plugin configuration is
/// readable through the admin API. See <see cref="Accounts.AccountStore"/>.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Gets or sets the most entries loaded into a single folder.</summary>
    public int MaxItemsPerFolder { get; set; } = 200;

    /// <summary>Gets or sets how long a folder listing is reused before asking Nebula again.</summary>
    public int RefreshMinutes { get; set; } = 30;

    /// <summary>Gets or sets the tallest video quality to play.</summary>
    public int MaxHeight { get; set; } = 1080;

    /// <summary>Gets or sets a value indicating whether Jellyfin progress is sent to Nebula.</summary>
    public bool PushProgress { get; set; } = true;

    /// <summary>Gets or sets a value indicating whether Nebula progress is imported to Jellyfin.</summary>
    public bool PullProgress { get; set; } = true;
}
