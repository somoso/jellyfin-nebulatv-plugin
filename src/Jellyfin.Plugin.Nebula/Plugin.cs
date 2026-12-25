using Jellyfin.Plugin.Nebula.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.Nebula;

/// <summary>The plugin entry point.</summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    /// <summary>The provider id key holding a video's Nebula id.</summary>
    public const string ProviderKey = "Nebula";

    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Nebula";

    public override string Description => "Watch nebula.tv with your own Nebula account.";

    public override Guid Id => Guid.Parse("5b6c4e0e-6a0f-4b53-9c0a-2f7d3a1b8e41");

    internal static PluginConfiguration Settings => Instance?.Configuration ?? new PluginConfiguration();

    public IEnumerable<PluginPageInfo> GetPages()
    {
        yield return new PluginPageInfo
        {
            Name = Name,
            EmbeddedResourcePath = "Jellyfin.Plugin.Nebula.Web.config.html"
        };
    }
}
