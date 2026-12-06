using Jellyfin.Plugin.MultipleRemoteSync.Services;
using MediaBrowser.Controller;
using MediaBrowser.Controller.Plugins;
using Microsoft.Extensions.DependencyInjection;

namespace Jellyfin.Plugin.MultipleRemoteSync;

public class PluginServiceRegistrator : IPluginServiceRegistrator
{
    public void RegisterServices(IServiceCollection serviceCollection, IServerApplicationHost applicationHost)
    {
        serviceCollection.AddSingleton<RemoteJellyfinClient>();
        serviceCollection.AddSingleton<LocalLibraryReader>();
        serviceCollection.AddSingleton<LibraryComparer>();
        serviceCollection.AddSingleton<FolderBrowser>();
        serviceCollection.AddSingleton<TransferManager>();
        serviceCollection.AddSingleton<SyncService>();
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<SyncService>());
        serviceCollection.AddHostedService(sp => sp.GetRequiredService<TransferManager>());
    }
}
