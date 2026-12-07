using System.Net.Mime;
using Jellyfin.Plugin.MultipleRemoteSync.Models;
using Jellyfin.Plugin.MultipleRemoteSync.Services;
using MediaBrowser.Common.Api;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MultipleRemoteSync.Api;

/// <summary>
/// REST endpoints used by the plugin page. Admin only.
/// </summary>
[ApiController]
[Authorize(Policy = Policies.RequiresElevation)]
[Route("MultipleRemoteSync")]
[Produces(MediaTypeNames.Application.Json)]
public class MultipleRemoteSyncController : ControllerBase
{
    private readonly RemoteJellyfinClient _remoteClient;
    private readonly LocalLibraryReader _localReader;
    private readonly LibraryComparer _comparer;
    private readonly TransferManager _transfers;
    private readonly SyncService _sync;
    private readonly FolderBrowser _folders;
    private readonly ILogger<MultipleRemoteSyncController> _logger;

    public MultipleRemoteSyncController(
        RemoteJellyfinClient remoteClient,
        LocalLibraryReader localReader,
        LibraryComparer comparer,
        TransferManager transfers,
        SyncService sync,
        FolderBrowser folders,
        ILogger<MultipleRemoteSyncController> logger)
    {
        _remoteClient = remoteClient;
        _localReader = localReader;
        _comparer = comparer;
        _transfers = transfers;
        _sync = sync;
        _folders = folders;
        _logger = logger;
    }

    [HttpGet("Status")]
    public ActionResult GetStatus()
    {
        var config = Plugin.Instance!.Configuration;
        return Ok(new
        {
            config.KeepBackupOnReplace,
            config.ScanLibraryAfterTransfers,
            AlternatePaths = config.AlternatePaths
                .Append(config.LastCustomDownloadPath)
                .Where(p => !string.IsNullOrWhiteSpace(p))
                .Distinct(StringComparer.Ordinal)
        });
    }

    [HttpPost("AlternatePaths/Remove")]
    public ActionResult RemoveAlternatePath([FromBody] AlternatePathRequest request)
    {
        var plugin = Plugin.Instance!;
        plugin.Configuration.AlternatePaths.RemoveAll(p => p == request.Path);
        if (plugin.Configuration.LastCustomDownloadPath == request.Path)
        {
            plugin.Configuration.LastCustomDownloadPath = string.Empty;
        }

        plugin.SaveConfiguration();
        return NoContent();
    }

    // ------------------------------------------------------------ folders

    [HttpGet("Folders")]
    public ActionResult ListFolders([FromQuery] string? path) => Try(() => Ok(_folders.List(path)));

    [HttpPost("Folders")]
    public ActionResult CreateFolder([FromBody] CreateFolderRequest request) =>
        Try(() => Ok(new { Path = _folders.Create(request.Parent, request.Name) }));

    [HttpGet("Folders/Writable")]
    public ActionResult IsFolderWritable([FromQuery] string path) =>
        Try(() => Ok(new { Path = path, Writable = _folders.IsWritable(path) }));

    private ActionResult Try(Func<ActionResult> func)
    {
        try
        {
            return func();
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
    }

    [HttpPost("Settings")]
    public ActionResult SaveSettings([FromBody] SettingsRequest request)
    {
        var plugin = Plugin.Instance!;
        plugin.Configuration.KeepBackupOnReplace = request.KeepBackupOnReplace;
        plugin.Configuration.ScanLibraryAfterTransfers = request.ScanLibraryAfterTransfers;
        plugin.SaveConfiguration();
        return NoContent();
    }

    // ------------------------------------------------------------ credentials

    /// <summary>
    /// Credentials without passwords or tokens.
    /// </summary>
    [HttpGet("Servers")]
    public ActionResult GetServers()
    {
        var syncs = _sync.GetSyncs();
        return Ok(Plugin.Instance!.Configuration.RemoteServers.Select(s => new
        {
            s.Id,
            s.Name,
            s.Url,
            s.Username,
            s.ServerName,
            s.ServerId,
            HasPassword = !string.IsNullOrEmpty(s.Password),
            LoggedIn = !string.IsNullOrEmpty(s.AccessToken),
            UsedBy = syncs.Count(x => x.RemoteServerId == s.Id)
        }));
    }

    /// <summary>
    /// Creates a credential after checking that the login works.
    /// </summary>
    [HttpPost("Servers")]
    public Task<ActionResult> CreateServer([FromBody] RemoteServerRequest request, CancellationToken cancellationToken) =>
        Wrap(async () =>
        {
            var server = new RemoteServer
            {
                Name = request.Name.Trim(),
                Url = RemoteJellyfinClient.NormalizeUrl(request.Url),
                Username = request.Username.Trim(),
                Password = request.Password
            };
            ValidateServer(server, null);
            await _remoteClient.LoginAsync(server, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(server.Name))
            {
                server.Name = string.IsNullOrEmpty(server.ServerName) ? server.Url : server.ServerName;
            }

            var plugin = Plugin.Instance!;
            plugin.Configuration.RemoteServers.Add(server);
            plugin.SaveConfiguration();
            return new { server.Id, server.Name, server.ServerName };
        });

    /// <summary>
    /// Updates a credential (empty password keeps the stored one) and logs in again.
    /// </summary>
    [HttpPut("Servers/{id}")]
    public Task<ActionResult> UpdateServer(string id, [FromBody] RemoteServerRequest request, CancellationToken cancellationToken) =>
        Wrap(async () =>
        {
            var existing = RemoteJellyfinClient.GetServer(id);
            var candidate = new RemoteServer
            {
                Id = existing.Id,
                Name = request.Name.Trim(),
                Url = RemoteJellyfinClient.NormalizeUrl(request.Url),
                Username = request.Username.Trim(),
                Password = string.IsNullOrEmpty(request.Password) ? existing.Password : request.Password
            };
            ValidateServer(candidate, id);
            await _remoteClient.LoginAsync(candidate, cancellationToken).ConfigureAwait(false);
            if (string.IsNullOrEmpty(candidate.Name))
            {
                candidate.Name = string.IsNullOrEmpty(candidate.ServerName) ? candidate.Url : candidate.ServerName;
            }

            var plugin = Plugin.Instance!;
            var index = plugin.Configuration.RemoteServers.FindIndex(s => s.Id == id);
            plugin.Configuration.RemoteServers[index] = candidate;
            plugin.SaveConfiguration();
            return new { candidate.Id, candidate.Name, candidate.ServerName };
        });

    /// <summary>
    /// Logs in again with the stored credential.
    /// </summary>
    [HttpPost("Servers/{id}/Test")]
    public Task<ActionResult> TestServer(string id, CancellationToken cancellationToken) =>
        Wrap(async () =>
        {
            var server = RemoteJellyfinClient.GetServer(id);
            await _remoteClient.LoginAsync(server, cancellationToken).ConfigureAwait(false);
            Plugin.Instance!.SaveConfiguration();
            return new { server.ServerName };
        });

    [HttpDelete("Servers/{id}")]
    public ActionResult DeleteServer(string id)
    {
        var plugin = Plugin.Instance!;
        var server = plugin.Configuration.RemoteServers.FirstOrDefault(s => s.Id == id);
        if (server is null)
        {
            return NotFound();
        }

        var used = _sync.GetSyncs().Where(s => s.RemoteServerId == id).Select(s => s.Name).ToList();
        if (used.Count > 0)
        {
            return BadRequest(new { Error = $"Credential is used by: {string.Join(", ", used)}" });
        }

        plugin.Configuration.RemoteServers.Remove(server);
        plugin.SaveConfiguration();
        _transfers.RemoveQueuedForServer(id);
        return NoContent();
    }

    private static void ValidateServer(RemoteServer server, string? currentId)
    {
        if (string.IsNullOrWhiteSpace(server.Username))
        {
            throw new ArgumentException("Username is required");
        }

        var duplicate = Plugin.Instance!.Configuration.RemoteServers.FirstOrDefault(s =>
            s.Id != currentId
            && string.Equals(s.Url, server.Url, StringComparison.OrdinalIgnoreCase)
            && string.Equals(s.Username, server.Username, StringComparison.OrdinalIgnoreCase));
        if (duplicate is not null)
        {
            throw new ArgumentException($"A credential for this server and user already exists: '{duplicate.Name}'");
        }
    }

    /// <summary>
    /// Local libraries, plus the remote libraries of a credential when <paramref name="serverId"/> is given.
    /// </summary>
    [HttpGet("Libraries")]
    public Task<ActionResult> GetLibraries([FromQuery] string? serverId, CancellationToken cancellationToken) =>
        Wrap(async () =>
        {
            var supported = new[] { "movies", "music", "tvshows" };
            var local = _localReader.GetLibraries().Where(l => supported.Contains(l.CollectionType)).ToList();
            var remote = string.IsNullOrEmpty(serverId)
                ? []
                : (await _remoteClient.GetLibrariesAsync(RemoteJellyfinClient.GetServer(serverId), cancellationToken).ConfigureAwait(false))
                    .Where(l => supported.Contains(l.CollectionType)).ToList();
            return new { Local = local, Remote = remote };
        });

    [HttpPost("Compare")]
    public Task<ActionResult> Compare([FromBody] CompareRequest request, CancellationToken cancellationToken) =>
        Wrap(() => _comparer.CompareAsync(request, cancellationToken));

    [HttpGet("Syncs")]
    public ActionResult GetSyncs()
    {
        var now = DateTime.Now;
        var jobs = _transfers.GetJobs();
        return Ok(new
        {
            ServerTime = now.ToString("yyyy-MM-ddTHH:mm:ss"),
            Syncs = _sync.GetSyncs().Select(s => new
            {
                Sync = s,
                Status = _sync.GetStatus(s.Id),
                DownloadWindowOpen = SafeSchedule(() => SyncSchedule.IsWindowOpen(s.DownloadDays, s.DownloadStart, s.DownloadEnd, now)),
                NextDownloadWindow = SafeSchedule(() => SyncSchedule.NextWindow(s.DownloadDays, s.DownloadStart, s.DownloadEnd, now)?.ToString("yyyy-MM-ddTHH:mm:ss")),
                NextCompare = s.CompareEnabled
                    ? SafeSchedule(() => SyncSchedule.NextOccurrence(s.CompareDays, s.CompareTime, now)?.ToString("yyyy-MM-ddTHH:mm:ss"))
                    : null,
                Queued = jobs.Count(j => j.SyncId == s.Id && j.State == TransferState.Queued),
                Running = jobs.Any(j => j.SyncId == s.Id && j.State == TransferState.Running)
            })
        });
    }

    private static T? SafeSchedule<T>(Func<T> func)
    {
        try
        {
            return func();
        }
        catch (ArgumentException)
        {
            return default;
        }
    }

    [HttpPost("Syncs")]
    public Task<ActionResult> CreateSync([FromBody] SyncDefinition request, CancellationToken cancellationToken) =>
        Wrap(() => _sync.CreateAsync(request, cancellationToken));

    [HttpPut("Syncs/{id}")]
    public async Task<ActionResult> UpdateSync(string id, [FromBody] SyncDefinition request, CancellationToken cancellationToken)
    {
        try
        {
            return await Wrap(() => _sync.UpdateAsync(id, request, cancellationToken)).ConfigureAwait(false);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpDelete("Syncs/{id}")]
    public ActionResult DeleteSync(string id) => Act(() => _sync.Delete(id));

    [HttpPost("Syncs/{id}/Compare")]
    public ActionResult CompareSync(string id) => Act(() => _sync.StartCompare(id));

    [HttpPost("Syncs/{id}/DownloadNow")]
    public ActionResult DownloadSyncNow(string id) => Act(() => _sync.DownloadNow(id));

    [HttpGet("Syncs/{id}/View")]
    public ActionResult GetSyncView(string id)
    {
        try
        {
            var view = _sync.GetView(id);
            return view is null ? NotFound(new { Error = "Not compared yet" }) : Ok(view);
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpPost("Syncs/{id}/Enqueue")]
    public async Task<ActionResult> EnqueueSync(string id, [FromBody] SyncEnqueueRequest request, CancellationToken cancellationToken)
    {
        try
        {
            var (queued, errors) = await _sync.EnqueueAsync(id, request.Items, cancellationToken).ConfigureAwait(false);
            return Ok(new { Queued = queued, Errors = errors });
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }

    [HttpGet("Queue")]
    public ActionResult GetQueue() => Ok(new
    {
        Paused = _transfers.IsPaused,
        Jobs = _transfers.GetJobs().Select(j => new { Job = j, WaitingForWindow = TransferManager.IsWaitingForWindow(j) })
    });

    [HttpPost("Queue/{id}/RunNow")]
    public ActionResult RunNow(string id) => Act(() => _transfers.RunNow(id));

    [HttpPost("Queue/RunAllNow")]
    public ActionResult RunAllNow() => Act(() => _transfers.RunAllNow());

    /// <summary>
    /// Adds one or more items to the transfer queue. Returns the created jobs and per item errors.
    /// </summary>
    [HttpPost("Queue")]
    public async Task<ActionResult> Enqueue([FromBody] List<EnqueueRequest> requests, CancellationToken cancellationToken)
    {
        var created = new List<TransferJob>();
        var errors = new List<string>();
        foreach (var request in requests)
        {
            try
            {
                created.Add(await _transfers.EnqueueAsync(request, cancellationToken).ConfigureAwait(false));
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
            {
                errors.Add(ex.Message);
            }
        }

        return Ok(new { Created = created, Errors = errors });
    }

    [HttpPost("Queue/{id}/Cancel")]
    public ActionResult Cancel(string id) => Act(() => _transfers.Cancel(id));

    [HttpPost("Queue/{id}/Retry")]
    public ActionResult Retry(string id) => Act(() => _transfers.Retry(id));

    [HttpPost("Queue/{id}/Move")]
    public ActionResult Move(string id, [FromQuery] int delta) => Act(() => _transfers.Move(id, delta));

    [HttpDelete("Queue/{id}")]
    public ActionResult Remove(string id) => Act(() => _transfers.Remove(id));

    [HttpPost("Queue/ClearFinished")]
    public ActionResult ClearFinished() => Act(_transfers.ClearFinished);

    [HttpPost("Queue/Pause")]
    public ActionResult Pause() => Act(() => _transfers.SetPaused(true));

    [HttpPost("Queue/Resume")]
    public ActionResult Resume() => Act(() => _transfers.SetPaused(false));

    private ActionResult Act(Action action)
    {
        try
        {
            action();
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            return BadRequest(new { Error = ex.Message });
        }
    }

    private async Task<ActionResult> Wrap<T>(Func<Task<T>> func)
    {
        try
        {
            return Ok(await func().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException
                                       or TaskCanceledException or UriFormatException)
        {
            _logger.LogWarning(ex, "Remote compare request failed");
            return BadRequest(new { Error = ex.Message });
        }
    }
}

public class AlternatePathRequest
{
    public string Path { get; set; } = string.Empty;
}

public class SettingsRequest
{
    public bool KeepBackupOnReplace { get; set; }

    public bool ScanLibraryAfterTransfers { get; set; }
}
