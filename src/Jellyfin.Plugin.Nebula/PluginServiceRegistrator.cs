using Jellyfin.Plugin.Nebula.Accounts;
using Jellyfin.Plugin.Nebula.Api;
using Jellyfin.Plugin.Nebula.Channels;
using Jellyfin.Plugin.Nebula.Playback;
using Jellyfin.Plugin.Nebula.Sync;
using Jellyfin.Plugin.Nebula.Web;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Channels;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.Nebula;

/// <summary>Registers the plugin's services.</summary>
public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    /// <summary>How many people can link an account before the server needs a restart to make room.</summary>
    private const int SpareSlots = 3;

    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        // Jellyfin reads the list of channels once, when it starts, so the number of channels has to be
        // settled here, before any service can be resolved. The server registers its paths as an instance.
        var paths = (IApplicationPaths)serviceCollection
            .Last(d => d.ServiceType == typeof(IApplicationPaths)).ImplementationInstance!;
        var store = new AccountStore(AccountStore.GetPath(paths));
        var slots = new ChannelSlots(store, store.GetAll().Count + SpareSlots);

        serviceCollection.AddSingleton(store);
        serviceCollection.AddSingleton(slots);
        serviceCollection.AddSingleton<NebulaClient>();
        serviceCollection.AddSingleton<StreamService>();
        serviceCollection.AddSingleton<LinkLimiter>();
        serviceCollection.AddSingleton<CatalogService>();
        serviceCollection.AddSingleton<ProgressSyncService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<ProgressSyncService>());

        for (var i = 0; i < slots.Capacity; i++)
        {
            var index = i;
            serviceCollection.AddSingleton<IChannel>(sp =>
                ActivatorUtilities.CreateInstance<NebulaChannel>(sp, index));
        }
    }
}
