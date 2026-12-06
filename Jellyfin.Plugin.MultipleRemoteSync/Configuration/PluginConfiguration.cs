using Jellyfin.Plugin.MultipleRemoteSync.Models;
using MediaBrowser.Model.Plugins;

namespace Jellyfin.Plugin.MultipleRemoteSync.Configuration;

/// <summary>
/// Plugin settings. Remote servers are accessed with normal user logins (username + password);
/// passwords are kept so the plugin can log in again if a session expires or is revoked.
/// </summary>
public class PluginConfiguration : BasePluginConfiguration
{
    /// <summary>Credentials of the remote servers.</summary>
    public List<RemoteServer> RemoteServers { get; set; } = [];

    // Legacy single-server settings (version 1.0 betas). Migrated into RemoteServers on startup.
    public string RemoteUrl { get; set; } = string.Empty;

    public string RemoteUsername { get; set; } = string.Empty;

    public string RemotePassword { get; set; } = string.Empty;

    public string RemoteUserId { get; set; } = string.Empty;

    public string RemoteAccessToken { get; set; } = string.Empty;

    public string RemoteServerName { get; set; } = string.Empty;

    /// <summary>
    /// Stable device id used when talking to the remote server.
    /// </summary>
    public string DeviceId { get; set; } = Guid.NewGuid().ToString("N");

    /// <summary>
    /// When replacing a file, keep the old one renamed with a ".bak" suffix instead of deleting it.
    /// </summary>
    public bool KeepBackupOnReplace { get; set; } = true;

    /// <summary>
    /// Trigger a library scan when the transfer queue becomes empty.
    /// </summary>
    public bool ScanLibraryAfterTransfers { get; set; } = true;

    /// <summary>
    /// Last custom (non library) folder used as download destination.
    /// </summary>
    public string LastCustomDownloadPath { get; set; } = string.Empty;

    /// <summary>
    /// Synchronizations with the remote server.
    /// </summary>
    public List<SyncDefinition> Syncs { get; set; } = [];

    public string RemoteServerId { get; set; } = string.Empty;

    /// <summary>
    /// Removes duplicated list items. Versions up to 1.1.x initialized some lists with default values,
    /// and XmlSerializer appended the stored items to them on every load.
    /// Returns true when something changed.
    /// </summary>
    public bool RemoveDuplicatedListItems()
    {
        var changed = false;
        foreach (var sync in Syncs)
        {
            changed |= Dedupe(sync.CompareDays, l => sync.CompareDays = l);
            changed |= Dedupe(sync.DownloadDays, l => sync.DownloadDays = l);
            changed |= Dedupe(sync.Statuses, l => sync.Statuses = l);
            changed |= Dedupe(sync.LocalLibraryIds, l => sync.LocalLibraryIds = l);
            changed |= Dedupe(sync.RemoteLibraryIds, l => sync.RemoteLibraryIds = l);
        }

        return changed;
    }

    private static bool Dedupe<T>(List<T> list, Action<List<T>> set)
    {
        var distinct = list.Distinct().ToList();
        if (distinct.Count == list.Count)
        {
            return false;
        }

        set(distinct);
        return true;
    }

    /// <summary>
    /// Moves the single library ids of syncs created before 1.0.3 into the library id lists.
    /// </summary>
    public bool MigrateLegacyLibraries()
    {
        var changed = false;
        foreach (var sync in Syncs)
        {
            if (sync.LocalLibraryIds.Count == 0 && !string.IsNullOrEmpty(sync.LocalLibraryId))
            {
                sync.LocalLibraryIds.Add(sync.LocalLibraryId);
                changed = true;
            }

            if (sync.RemoteLibraryIds.Count == 0 && !string.IsNullOrEmpty(sync.RemoteLibraryId))
            {
                sync.RemoteLibraryIds.Add(sync.RemoteLibraryId);
                changed = true;
            }

            if (sync.LocalLibraryId.Length > 0 || sync.RemoteLibraryId.Length > 0)
            {
                sync.LocalLibraryId = sync.RemoteLibraryId = string.Empty;
                changed = true;
            }
        }

        return changed;
    }

    /// <summary>
    /// Moves the legacy single-server settings into <see cref="RemoteServers"/>.
    /// Returns true when something changed.
    /// </summary>
    public bool MigrateLegacyServer()
    {
        if (string.IsNullOrWhiteSpace(RemoteUrl))
        {
            return false;
        }

        var server = new RemoteServer
        {
            Name = string.IsNullOrEmpty(RemoteServerName) ? RemoteUrl : RemoteServerName,
            Url = RemoteUrl,
            Username = RemoteUsername,
            Password = RemotePassword,
            UserId = RemoteUserId,
            AccessToken = RemoteAccessToken,
            ServerName = RemoteServerName,
            ServerId = RemoteServerId
        };
        RemoteServers.Add(server);
        foreach (var sync in Syncs.Where(s => string.IsNullOrEmpty(s.RemoteServerId)))
        {
            sync.RemoteServerId = server.Id;
        }

        RemoteUrl = RemoteUsername = RemotePassword = RemoteUserId = RemoteAccessToken = RemoteServerName = RemoteServerId = string.Empty;
        return true;
    }

    /// <summary>
    /// Non library folders used as download destination. Their content counts as "already downloaded"
    /// when comparing, so items are not reported (or auto downloaded) again.
    /// </summary>
    public List<string> AlternatePaths { get; set; } = [];
}
