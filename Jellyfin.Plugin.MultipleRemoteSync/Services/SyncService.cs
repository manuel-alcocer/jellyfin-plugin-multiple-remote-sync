using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MultipleRemoteSync.Models;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Manages synchronizations: runs their comparisons (scheduled or on demand), stores the last
/// result, applies their status/filter selection and queues transfers to their destination.
/// </summary>
public sealed class SyncService : IHostedService, IDisposable
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly HashSet<string> LosslessCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "flac", "alac", "wav", "pcm_s16le", "pcm_s24le", "ape", "wavpack", "dsd"
    };

    private readonly LibraryComparer _comparer;
    private readonly LocalLibraryReader _localReader;
    private readonly RemoteJellyfinClient _remoteClient;
    private readonly TransferManager _transfers;
    private readonly ILogger<SyncService> _logger;

    // Serializes comparisons so the remote server is not hammered with parallel full scans.
    private readonly SemaphoreSlim _checkLock = new(1, 1);
    private readonly ConcurrentDictionary<string, SyncStatus> _status = new();
    private readonly object _fileLock = new();
    private bool _statusLoaded;
    private CancellationTokenSource? _stopCts;
    private Task? _scheduler;

    public SyncService(
        LibraryComparer comparer,
        LocalLibraryReader localReader,
        RemoteJellyfinClient remoteClient,
        TransferManager transfers,
        ILogger<SyncService> logger)
    {
        _comparer = comparer;
        _localReader = localReader;
        _remoteClient = remoteClient;
        _transfers = transfers;
        _logger = logger;
    }

    private static Plugin PluginInstance => Plugin.Instance ?? throw new InvalidOperationException("Plugin not initialized");

    private static string DataFolder => PluginInstance.DataFolderPath;

    private static string StatusFile => Path.Combine(DataFolder, "sync-status.json");

    private static string ResultFile(string syncId) => Path.Combine(DataFolder, "results", syncId + ".json");

    public List<SyncDefinition> GetSyncs() => PluginInstance.Configuration.Syncs.ToList();

    public SyncDefinition GetSync(string id) =>
        PluginInstance.Configuration.Syncs.FirstOrDefault(s => s.Id == id) ?? throw new KeyNotFoundException();

    public SyncStatus GetStatus(string syncId)
    {
        EnsureStatusLoaded();
        return _status.GetOrAdd(syncId, _ => new SyncStatus());
    }

    // ---------------------------------------------------------------- CRUD

    public async Task<SyncDefinition> CreateAsync(SyncDefinition request, CancellationToken cancellationToken)
    {
        var sync = await ValidateAsync(request, new SyncDefinition(), cancellationToken).ConfigureAwait(false);
        var plugin = PluginInstance;
        plugin.Configuration.Syncs.Add(sync);
        plugin.SaveConfiguration();
        ResetSchedule(sync.Id);
        return sync;
    }

    public async Task<SyncDefinition> UpdateAsync(string id, SyncDefinition request, CancellationToken cancellationToken)
    {
        var existing = GetSync(id);
        var updated = await ValidateAsync(request, existing, cancellationToken).ConfigureAwait(false);
        var plugin = PluginInstance;
        var index = plugin.Configuration.Syncs.FindIndex(s => s.Id == id);
        plugin.Configuration.Syncs[index] = updated;
        plugin.SaveConfiguration();
        ResetSchedule(id);

        // Libraries changed: the stored result belongs to other libraries.
        if (!existing.LocalLibraryIds.SequenceEqual(updated.LocalLibraryIds)
            || !existing.RemoteLibraryIds.SequenceEqual(updated.RemoteLibraryIds)
            || existing.RemoteServerId != updated.RemoteServerId)
        {
            DeleteResult(id);
            _status[id] = new SyncStatus();
            SaveStatus();
        }

        return updated;
    }

    /// <summary>
    /// Scheduled comparisons count from now on (avoids running a past occurrence right after saving).
    /// </summary>
    private void ResetSchedule(string syncId)
    {
        GetStatus(syncId).LastScheduledCompare = DateTime.Now;
        SaveStatus();
    }

    public void Delete(string id)
    {
        var plugin = PluginInstance;
        if (plugin.Configuration.Syncs.RemoveAll(s => s.Id == id) == 0)
        {
            throw new KeyNotFoundException();
        }

        plugin.SaveConfiguration();
        _transfers.RemoveQueuedForSync(id);
        _status.TryRemove(id, out _);
        SaveStatus();
        DeleteResult(id);
    }

    /// <summary>
    /// Validates a sync request and returns a normalized copy that keeps the id of <paramref name="target"/>.
    /// </summary>
    private async Task<SyncDefinition> ValidateAsync(SyncDefinition request, SyncDefinition target, CancellationToken cancellationToken)
    {
        var localIds = (request.LocalLibraryIds.Count > 0 ? request.LocalLibraryIds : [request.LocalLibraryId])
            .Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().ToList();
        var remoteIds = (request.RemoteLibraryIds.Count > 0 ? request.RemoteLibraryIds : [request.RemoteLibraryId])
            .Where(i => !string.IsNullOrWhiteSpace(i)).Distinct().ToList();
        if (localIds.Count == 0)
        {
            throw new ArgumentException("Select at least one local library");
        }

        if (remoteIds.Count == 0)
        {
            throw new ArgumentException("Select at least one remote library");
        }

        var locals = localIds
            .Select(id => _localReader.GetLibrary(id) ?? throw new ArgumentException($"Local library not found: {id}"))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var collectionType = locals[0].CollectionType;
        if (collectionType is not ("movies" or "music" or "tvshows"))
        {
            throw new ArgumentException("Only movies, music and TV show libraries are supported");
        }

        if (locals.Any(l => l.CollectionType != collectionType))
        {
            throw new ArgumentException("All local libraries must be of the same type");
        }

        var server = RemoteJellyfinClient.GetServer(request.RemoteServerId);
        var remoteLibraries = await _remoteClient.GetLibrariesAsync(server, cancellationToken).ConfigureAwait(false);
        var remotes = remoteIds
            .Select(id => remoteLibraries.FirstOrDefault(l => l.Id == id) ?? throw new ArgumentException($"Remote library not found: {id}"))
            .OrderBy(l => l.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (remotes.Any(r => !string.Equals(r.CollectionType, collectionType, StringComparison.OrdinalIgnoreCase)))
        {
            throw new ArgumentException("Local and remote libraries must be of the same type");
        }

        var destination = request.DestinationPath?.Trim() ?? string.Empty;
        if (request.DestinationType == DestinationType.Library)
        {
            var folders = locals.SelectMany(l => l.Locations).ToList();
            if (!folders.Contains(destination, StringComparer.Ordinal))
            {
                destination = folders.FirstOrDefault()
                    ?? throw new ArgumentException("The local libraries have no folders");
            }
        }
        else
        {
            if (!Path.IsPathFullyQualified(destination))
            {
                throw new ArgumentException($"Custom destination must be an absolute path: '{destination}'");
            }

            destination = Path.GetFullPath(destination);
        }

        SyncSchedule.ParseTime(request.CompareTime, "comparison time");
        SyncSchedule.ParseTime(request.DownloadStart, "download window start");
        SyncSchedule.ParseTime(request.DownloadEnd, "download window end");

        var statuses = request.Statuses.Distinct().OrderBy(s => s).ToList();
        if (statuses.Count == 0)
        {
            throw new ArgumentException("Select at least one kind of difference");
        }

        var filter = request.Filter ?? new SyncFilter();
        var sync = new SyncDefinition
        {
            Id = target.Id,
            RemoteServerId = server.Id,
            LocalLibraryIds = locals.Select(l => l.Id).ToList(),
            RemoteLibraryIds = remotes.Select(r => r.Id).ToList(),
            LocalName = string.Join(" + ", locals.Select(l => l.Name)),
            RemoteName = string.Join(" + ", remotes.Select(r => r.Name)),
            CollectionType = collectionType,
            DestinationType = request.DestinationType,
            DestinationPath = destination,
            CompareEnabled = request.CompareEnabled,
            CompareDays = SortDays(request.CompareDays),
            CompareTime = request.CompareTime.Trim(),
            DownloadDays = SortDays(request.DownloadDays),
            DownloadStart = request.DownloadStart.Trim(),
            DownloadEnd = request.DownloadEnd.Trim(),
            Statuses = statuses,
            Filter = new SyncFilter
            {
                Text = filter.Text?.Trim() ?? string.Empty,
                OnlyRemoteBetter = filter.OnlyRemoteBetter,
                YearFrom = filter.YearFrom,
                YearTo = filter.YearTo,
                MinHeight = filter.MinHeight is > 0 ? filter.MinHeight : null,
                LosslessOnly = filter.LosslessOnly
            },
            AutoQueue = request.AutoQueue
        };
        sync.Name = string.IsNullOrWhiteSpace(request.Name) ? $"{sync.LocalName} ↔ {sync.RemoteName}" : request.Name.Trim();

        var signature = Signature(sync);
        var duplicate = PluginInstance.Configuration.Syncs
            .FirstOrDefault(s => s.Id != sync.Id && Signature(s) == signature);
        if (duplicate is not null)
        {
            throw new ArgumentException($"An identical synchronization already exists: '{duplicate.Name}'");
        }

        if (sync.DestinationType == DestinationType.Custom)
        {
            RegisterAlternatePath(sync.DestinationPath);
        }

        return sync;
    }

    /// <summary>
    /// Everything that defines what a sync does (the name does not count).
    /// </summary>
    private static string Signature(SyncDefinition s) => JsonSerializer.Serialize(new
    {
        s.RemoteServerId,
        s.LocalLibraryIds,
        s.RemoteLibraryIds,
        s.DestinationType,
        s.DestinationPath,
        s.CompareEnabled,
        s.CompareDays,
        s.CompareTime,
        s.DownloadDays,
        s.DownloadStart,
        s.DownloadEnd,
        s.Statuses,
        s.Filter.Text,
        s.Filter.OnlyRemoteBetter,
        s.Filter.YearFrom,
        s.Filter.YearTo,
        s.Filter.MinHeight,
        s.Filter.LosslessOnly,
        s.AutoQueue
    });

    private static List<DayOfWeek> SortDays(IEnumerable<DayOfWeek>? days) =>
        (days ?? []).Distinct().OrderBy(d => ((int)d + 6) % 7).ToList();

    private static void RegisterAlternatePath(string path)
    {
        var plugin = PluginInstance;
        if (!plugin.Configuration.AlternatePaths.Contains(path, StringComparer.Ordinal))
        {
            plugin.Configuration.AlternatePaths.Add(path);
            plugin.SaveConfiguration();
        }
    }

    // ---------------------------------------------------------------- view / queue

    /// <summary>
    /// Entries of the last comparison that match the sync statuses and filter.
    /// </summary>
    public List<SyncViewEntry>? GetView(string syncId)
    {
        var sync = GetSync(syncId);
        var result = GetLastResult(syncId);
        if (result is null)
        {
            return null;
        }

        var queueStates = _transfers.GetStateByRemoteItem(sync.RemoteServerId);
        return Select(sync, result)
            .Select(e => new SyncViewEntry
            {
                Entry = e,
                Action = GetAction(sync, e.Status),
                QueueState = e.Remote is not null && queueStates.TryGetValue(e.Remote.Id, out var st) ? st : null
            })
            .ToList();
    }

    /// <summary>
    /// Queues the given items using the sync destination; they run in the sync download window.
    /// </summary>
    public async Task<(int Queued, List<string> Errors)> EnqueueAsync(string syncId, IEnumerable<SyncEnqueueItem> items, CancellationToken cancellationToken)
    {
        var sync = GetSync(syncId);
        var queued = 0;
        var errors = new List<string>();
        foreach (var item in items)
        {
            var action = GetAction(sync, item.Status);
            if (action is null)
            {
                errors.Add("Items that only exist locally cannot be downloaded");
                continue;
            }

            try
            {
                await _transfers.EnqueueAsync(
                    new EnqueueRequest
                    {
                        Action = action.Value,
                        RemoteServerId = sync.RemoteServerId,
                        RemoteItemId = item.RemoteItemId,
                        LocalItemId = action == TransferAction.Replace ? item.LocalItemId : null,
                        TargetLocation = action == TransferAction.Download ? sync.DestinationPath : null,
                        SyncId = sync.Id
                    },
                    cancellationToken).ConfigureAwait(false);
                queued++;
            }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or HttpRequestException)
            {
                errors.Add(ex.Message);
            }
        }

        return (queued, errors);
    }

    public void DownloadNow(string syncId)
    {
        GetSync(syncId);
        _transfers.RunAllNow(syncId);
    }

    /// <summary>
    /// What a sync does with an entry of the given status: download, replace, or nothing (view only).
    /// </summary>
    public static TransferAction? GetAction(SyncDefinition sync, DiffStatus status) => status switch
    {
        DiffStatus.OnlyLocal => null,
        DiffStatus.OnlyRemote or DiffStatus.InAlternatePath => TransferAction.Download,
        _ => sync.DestinationType == DestinationType.Library ? TransferAction.Replace : TransferAction.Download
    };

    private static IEnumerable<DiffEntry> Select(SyncDefinition sync, CompareResult result) =>
        result.Entries.Where(e => sync.Statuses.Contains(e.Status) && MatchesFilter(sync.Filter, e));

    public static bool MatchesFilter(SyncFilter filter, DiffEntry e)
    {
        var item = e.Remote ?? e.Local;
        if (item is null)
        {
            return false;
        }

        if (filter.OnlyRemoteBetter && e.Status == DiffStatus.Different && !e.RemoteIsBetter)
        {
            return false;
        }

        if (filter.YearFrom is not null && (item.Year is null || item.Year < filter.YearFrom))
        {
            return false;
        }

        if (filter.YearTo is not null && (item.Year is null || item.Year > filter.YearTo))
        {
            return false;
        }

        if (filter.MinHeight is not null && e.Remote is not null && (e.Remote.Height ?? 0) < filter.MinHeight)
        {
            return false;
        }

        if (filter.LosslessOnly && e.Remote is not null && !LosslessCodecs.Contains(e.Remote.AudioCodec ?? string.Empty))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(filter.Text))
        {
            var text = filter.Text.Trim();
            var fields = new[] { item.Name, item.Album, item.AlbumArtist, item.Artist, item.SeriesName, item.FileName };
            if (!fields.Any(f => f is not null && f.Contains(text, StringComparison.OrdinalIgnoreCase)))
            {
                return false;
            }
        }

        return true;
    }

    // ---------------------------------------------------------------- comparisons

    public CompareResult? GetLastResult(string syncId)
    {
        lock (_fileLock)
        {
            var file = ResultFile(syncId);
            return File.Exists(file)
                ? JsonSerializer.Deserialize<CompareResult>(File.ReadAllText(file), JsonOptions)
                : null;
        }
    }

    /// <summary>
    /// Starts comparing a sync in the background.
    /// </summary>
    public void StartCompare(string syncId)
    {
        var sync = GetSync(syncId);
        GetStatus(syncId).Checking = true;
        _ = Task.Run(() => TryCompareAsync(sync, CancellationToken.None));
    }

    public async Task CompareAsync(SyncDefinition sync, CancellationToken cancellationToken)
    {
        var status = GetStatus(sync.Id);
        status.Checking = true;
        await _checkLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _logger.LogInformation("Comparing sync {Name}", sync.Name);
            var result = await _comparer.CompareAsync(
                new CompareRequest { RemoteServerId = sync.RemoteServerId, LocalLibraryIds = sync.LocalLibraryIds, RemoteLibraryIds = sync.RemoteLibraryIds },
                cancellationToken).ConfigureAwait(false);

            StoreResult(sync.Id, result);
            var matching = Select(sync, result).ToList();
            status.Matching = matching.GroupBy(e => e.Status).ToDictionary(g => g.Key, g => g.Count());
            status.LastCheck = result.GeneratedAt;
            status.LastError = null;
            status.AutoQueued = 0;

            if (sync.AutoQueue)
            {
                var items = matching
                    .Where(e => e.Remote is not null && GetAction(sync, e.Status) is not null)
                    // Never re-download automatically what is already in an alternate folder.
                    .Where(e => e.Status != DiffStatus.InAlternatePath && e.AlternatePath is null)
                    .Select(e => new SyncEnqueueItem { RemoteItemId = e.Remote!.Id, LocalItemId = e.Local?.Id, Status = e.Status });
                var (queued, _) = await EnqueueAsync(sync.Id, items, cancellationToken).ConfigureAwait(false);
                status.AutoQueued = queued;
                if (queued > 0)
                {
                    _logger.LogInformation("Sync {Name}: queued {Count} transfers automatically", sync.Name, queued);
                }
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            status.LastError = ex.Message;
            status.LastCheck = DateTime.UtcNow;
            throw;
        }
        finally
        {
            status.Checking = false;
            SaveStatus();
            _checkLock.Release();
        }
    }

    private async Task TryCompareAsync(SyncDefinition sync, CancellationToken cancellationToken)
    {
        try
        {
            await CompareAsync(sync, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex)
        {
            // The error is stored in the sync status and shown in the page.
            _logger.LogError(ex, "Comparison of sync {Name} failed", sync.Name);
        }
    }

    private void StoreResult(string syncId, CompareResult result)
    {
        lock (_fileLock)
        {
            var file = ResultFile(syncId);
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file + ".tmp", JsonSerializer.Serialize(result, JsonOptions));
            File.Move(file + ".tmp", file, overwrite: true);
        }
    }

    private void DeleteResult(string syncId)
    {
        lock (_fileLock)
        {
            if (File.Exists(ResultFile(syncId)))
            {
                File.Delete(ResultFile(syncId));
            }
        }
    }

    // ---------------------------------------------------------------- scheduler

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _stopCts = new CancellationTokenSource();
        _scheduler = Task.Run(() => SchedulerLoop(_stopCts.Token), CancellationToken.None);
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stopCts is null || _scheduler is null)
        {
            return;
        }

        await _stopCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _scheduler.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Every 30 seconds: runs the scheduled comparison of each sync once per scheduled time.
    /// </summary>
    private async Task SchedulerLoop(CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            try
            {
                var now = DateTime.Now;
                foreach (var sync in GetSyncs().Where(s => s.CompareEnabled))
                {
                    var due = SafeLastOccurrence(sync, now);
                    var status = GetStatus(sync.Id);
                    if (due is null || status.Checking)
                    {
                        continue;
                    }

                    if (status.LastScheduledCompare is null)
                    {
                        // No reference point yet: wait for the next scheduled time.
                        status.LastScheduledCompare = now;
                        SaveStatus();
                        continue;
                    }

                    if (due <= status.LastScheduledCompare)
                    {
                        continue;
                    }

                    status.LastScheduledCompare = due;
                    SaveStatus();
                    await TryCompareAsync(sync, stopToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
                return;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Sync scheduler iteration failed");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(30), stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }
        }
    }

    private DateTime? SafeLastOccurrence(SyncDefinition sync, DateTime now)
    {
        try
        {
            return SyncSchedule.LastOccurrence(sync.CompareDays, sync.CompareTime, now);
        }
        catch (ArgumentException ex)
        {
            _logger.LogWarning("Invalid schedule in sync {Name}: {Error}", sync.Name, ex.Message);
            return null;
        }
    }

    // ---------------------------------------------------------------- status persistence

    private void EnsureStatusLoaded()
    {
        if (_statusLoaded)
        {
            return;
        }

        lock (_fileLock)
        {
            if (_statusLoaded)
            {
                return;
            }

            try
            {
                if (File.Exists(StatusFile))
                {
                    var saved = JsonSerializer.Deserialize<Dictionary<string, SyncStatus>>(File.ReadAllText(StatusFile), JsonOptions);
                    foreach (var (key, value) in saved ?? [])
                    {
                        value.Checking = false;
                        _status[key] = value;
                    }
                }
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not load sync status");
            }

            _statusLoaded = true;
        }
    }

    private void SaveStatus()
    {
        lock (_fileLock)
        {
            try
            {
                Directory.CreateDirectory(DataFolder);
                File.WriteAllText(StatusFile + ".tmp", JsonSerializer.Serialize(_status.ToDictionary(k => k.Key, v => v.Value), JsonOptions));
                File.Move(StatusFile + ".tmp", StatusFile, overwrite: true);
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Could not save sync status");
            }
        }
    }

    public void Dispose()
    {
        _stopCts?.Dispose();
        _checkLock.Dispose();
    }
}
