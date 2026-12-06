using Jellyfin.Plugin.MultipleRemoteSync.Configuration;
using MediaBrowser.Common.Configuration;
using MediaBrowser.Common.Plugins;
using MediaBrowser.Model.Plugins;
using MediaBrowser.Model.Serialization;

namespace Jellyfin.Plugin.MultipleRemoteSync;

/// <summary>
/// Keeps your own Jellyfin servers in sync: compares local libraries with libraries on another
/// Jellyfin server and lets the admin download or replace media from it.
/// </summary>
public class Plugin : BasePlugin<PluginConfiguration>, IHasWebPages
{
    public Plugin(IApplicationPaths applicationPaths, IXmlSerializer xmlSerializer)
        : base(applicationPaths, xmlSerializer)
    {
        Instance = this;
        if (Configuration.MigrateLegacyServer() | Configuration.MigrateLegacyLibraries() | Configuration.RemoveDuplicatedListItems())
        {
            SaveConfiguration();
        }
    }

    public static Plugin? Instance { get; private set; }

    public override string Name => "Multiple Remote Sync";

    public override Guid Id => Guid.Parse("6f1c2a4e-8b7d-4e5f-9a3b-2c1d0e9f8a71");

    public override string Description =>
        "Keep your own Jellyfin servers in sync: compare libraries with another server and download or replace media from it.";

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
