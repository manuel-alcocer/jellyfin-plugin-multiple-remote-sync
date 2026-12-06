using Jellyfin.Plugin.MultipleRemoteSync.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MultipleRemoteSync;

/// <summary>
/// Compares a local library with a library on a remote Jellyfin server
/// and lets the admin download or replace media from the remote server.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        if (Configuration.MigrateLegacyServer() | Configuration.MigrateLegacyLibraries())
        {
            SaveConfiguration();
        }
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Multiple Remote Sync";

    public override Guid Id => Guid.Parse("6f1c2a4e-8b7d-4e5f-9a3b-2c1d0e9f8a71");

    public override string Description =>
        "Compare a library with another Jellyfin server and download or replace media from it.";

    public IEnumerable<PluginPageInfo> GetPages()
    {
        return
        [
            new PluginPageInfo
            {
                Name = Name,
                EmbeddedResourcePath = $"{GetType().Namespace}.Configuration.configPage.html",
                EnableInMainMenu = true,
                DisplayName = "Multiple Remote Sync",
                MenuIcon = "compare_arrows"
            }
        ];
    }
}
