using System.Diagnostics;
using System.Text.Json;
using System.Text.Json.Serialization;
using Jellyfin.Plugin.MultipleRemoteSync.Models;
using MediaBrowser.Controller.Library;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Persistent transfer queue. Jobs are processed one at a time in the background
/// and survive server restarts (running jobs are restarted from scratch).
/// </summary>
public sealed class TransferManager : IHostedService, IDisposable
{
    private const string PartialSuffix = ".rcpart";
    private const int BufferSize = 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly RemoteJellyfinClient _remoteClient;
    private readonly LocalLibraryReader _localReader;
    private readonly ILibraryManager _libraryManager;
    private readonly ILogger<TransferManager> _logger;
    private readonly object _lock = new();
    private readonly SemaphoreSlim _signal = new(0);
    private readonly List<TransferJob> _jobs = [];

    private CancellationTokenSource? _stopCts;
    private CancellationTokenSource? _currentJobCts;
    private Task? _worker;
    private bool _paused;
    private bool _completedSinceLastScan;

    public TransferManager(
        RemoteJellyfinClient remoteClient,
        LocalLibraryReader localReader,
        ILibraryManager libraryManager,
        ILogger<TransferManager> logger)
    {
        _remoteClient = remoteClient;
        _localReader = localReader;
        _libraryManager = libraryManager;
        _logger = logger;
    }

    private static string StateFile =>
        Path.Combine(Plugin.Instance!.DataFolderPath, "queue.json");

    public bool IsPaused
    {
        get
        {
            lock (_lock)
            {
                return _paused;
            }
        }
    }

    public Task StartAsync(CancellationToken cancellationToken)
    {
        Load();
        _stopCts = new CancellationTokenSource();
        _worker = Task.Run(() => WorkerLoop(_stopCts.Token), CancellationToken.None);
        _signal.Release();
        return Task.CompletedTask;
    }

    public async Task StopAsync(CancellationToken cancellationToken)
    {
        if (_stopCts is null || _worker is null)
        {
            return;
        }

        await _stopCts.CancelAsync().ConfigureAwait(false);
        try
        {
            await _worker.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    public List<TransferJob> GetJobs()
    {
        lock (_lock)
        {
            // Return copies so callers never observe partially updated objects.
            return _jobs.Select(Clone).ToList();
        }
    }

    public async Task<TransferJob> EnqueueAsync(EnqueueRequest request, CancellationToken cancellationToken)
    {
        var server = RemoteJellyfinClient.GetServer(request.RemoteServerId);
        var remote = await _remoteClient.GetItemAsync(server, request.RemoteItemId, cancellationToken).ConfigureAwait(false);
        var job = new TransferJob
        {
            Action = request.Action,
            RemoteServerId = server.Id,
            RemoteItemId = remote.Id,
            SyncId = request.SyncId,
            TotalBytes = remote.Size,
            DisplayName = DisplayName(remote)
        };

        var fileName = BuildFileName(remote);

        if (request.Action == TransferAction.Replace)
        {
            var localItem = _localReader.GetItem(request.LocalItemId ?? string.Empty)
                ?? throw new ArgumentException("Local item to replace not found");
            if (string.IsNullOrEmpty(localItem.Path) || !File.Exists(localItem.Path))
            {
                throw new ArgumentException("Local file to replace does not exist on disk");
            }

            job.LocalItemId = localItem.Id.ToString("N");
            job.ReplacedPath = localItem.Path;
            job.TargetPath = Path.Combine(Path.GetDirectoryName(localItem.Path)!, fileName);
        }
        else
        {
            var location = ResolveTargetLocation(request.TargetLocation);

            var folder = remote.Type switch
            {
                "Audio" => Path.Combine(location, Sanitize(remote.AlbumArtist ?? remote.Artist ?? "Unknown Artist"), Sanitize(remote.Album ?? "Unknown Album")),
                "Episode" => Path.Combine([location, .. EpisodeFolders(remote).Select(Sanitize)]),
                _ => Path.Combine(location, Sanitize(RemoteParentFolder(remote) ?? NameWithYear(remote)))
            };

            job.TargetPath = Path.Combine(folder, fileName);
            if (File.Exists(job.TargetPath))
            {
                throw new ArgumentException($"File already exists: {job.TargetPath}");
            }
        }

        lock (_lock)
        {
            if (_jobs.Any(j => j.RemoteItemId == job.RemoteItemId && j.RemoteServerId == job.RemoteServerId
                               && j.State is TransferState.Queued or TransferState.Running))
            {
                throw new ArgumentException($"'{job.DisplayName}' is already in the queue");
            }

            _jobs.Add(job);
            SaveLocked();
        }

        _signal.Release();
        return Clone(job);
    }

    /// <summary>
    /// Accepts a library folder or any absolute path (custom destination). Custom paths are created
    /// if needed and remembered in the configuration.
    /// </summary>
    private string ResolveTargetLocation(string? location)
    {
        if (string.IsNullOrWhiteSpace(location))
        {
            throw new ArgumentException("A destination folder is required");
        }

        location = location.Trim();
        var isLibraryFolder = _localReader.GetLibraries()
            .SelectMany(l => l.Locations)
            .Any(l => string.Equals(l, location, StringComparison.Ordinal));
        if (isLibraryFolder)
        {
            return location;
        }

        if (!Path.IsPathFullyQualified(location))
        {
            throw new ArgumentException($"Custom destination must be an absolute path: {location}");
        }

        location = Path.GetFullPath(location);
        try
        {
            Directory.CreateDirectory(location);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            throw new ArgumentException($"Cannot create or access destination folder '{location}': {ex.Message}");
        }

        var plugin = Plugin.Instance!;
        var config = plugin.Configuration;
        var changed = config.LastCustomDownloadPath != location;
        config.LastCustomDownloadPath = location;
        if (!config.AlternatePaths.Contains(location, StringComparer.Ordinal))
        {
            config.AlternatePaths.Add(location);
            changed = true;
        }

        if (changed)
        {
            plugin.SaveConfiguration();
        }

        return location;
    }

    public void Cancel(string jobId)
    {
        lock (_lock)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == jobId) ?? throw new KeyNotFoundException();
            if (job.State == TransferState.Running)
            {
                _currentJobCts?.Cancel();
            }
            else if (job.State == TransferState.Queued)
            {
                job.State = TransferState.Cancelled;
                job.FinishedAt = DateTime.UtcNow;
                SaveLocked();
            }
        }
    }

    public void Retry(string jobId)
    {
        lock (_lock)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == jobId) ?? throw new KeyNotFoundException();
            if (job.State is TransferState.Failed or TransferState.Cancelled)
            {
                ResetLocked(job);
                SaveLocked();
            }
        }

        _signal.Release();
    }

    public void Remove(string jobId)
    {
        lock (_lock)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == jobId) ?? throw new KeyNotFoundException();
            if (job.State == TransferState.Running)
            {
                throw new InvalidOperationException("Cancel the transfer before removing it");
            }

            _jobs.Remove(job);
            SaveLocked();
        }
    }

    /// <summary>
    /// Moves a queued job up or down in the queue.
    /// </summary>
    public void Move(string jobId, int delta)
    {
        lock (_lock)
        {
            var index = _jobs.FindIndex(j => j.Id == jobId);
            if (index < 0)
            {
                throw new KeyNotFoundException();
            }

            var newIndex = Math.Clamp(index + delta, 0, _jobs.Count - 1);
            var job = _jobs[index];
            _jobs.RemoveAt(index);
            _jobs.Insert(newIndex, job);
            SaveLocked();
        }
    }

    /// <summary>
    /// Runs a queued job as soon as the current transfer finishes, ignoring its schedule window
    /// (moves it to the front of the queue and resumes the queue if paused).
    /// </summary>
    public void RunNow(string jobId)
    {
        lock (_lock)
        {
            var job = _jobs.FirstOrDefault(j => j.Id == jobId) ?? throw new KeyNotFoundException();
            if (job.State is TransferState.Failed or TransferState.Cancelled)
            {
                ResetLocked(job);
            }

            if (job.State != TransferState.Queued)
            {
                return;
            }

            job.RunNow = true;
            _jobs.Remove(job);
            var firstQueued = _jobs.FindIndex(j => j.State == TransferState.Queued);
            _jobs.Insert(firstQueued < 0 ? _jobs.Count : firstQueued, job);
            _paused = false;
            SaveLocked();
        }

        _signal.Release();
    }

    /// <summary>
    /// Runs every queued job ignoring schedule windows and resumes the queue if paused.
    /// </summary>
    public void RunAllNow(string? syncId = null)
    {
        lock (_lock)
        {
            foreach (var job in _jobs.Where(j => j.State == TransferState.Queued && (syncId is null || j.SyncId == syncId)))
            {
                job.RunNow = true;
            }

            _paused = false;
            SaveLocked();
        }

        _signal.Release();
    }

    /// <summary>
    /// True when a queued job is waiting for its schedule window.
    /// </summary>
    public static bool IsWaitingForWindow(TransferJob job) =>
        job.State == TransferState.Queued && !IsAllowedNow(job, DateTime.Now);

    /// <summary>
    /// Removes queued (not running) jobs of a synchronization.
    /// </summary>
    public void RemoveQueuedForSync(string syncId)
    {
        lock (_lock)
        {
            _jobs.RemoveAll(j => j.SyncId == syncId && j.State == TransferState.Queued);
            SaveLocked();
        }
    }

    /// <summary>
    /// Latest job per remote item of a server (for showing queue state next to comparison entries).
    /// </summary>
    public Dictionary<string, TransferState> GetStateByRemoteItem(string serverId)
    {
        lock (_lock)
        {
            var result = new Dictionary<string, TransferState>();
            foreach (var job in _jobs.Where(j => j.RemoteServerId == serverId))
            {
                // Later jobs override earlier ones; active states win over finished ones.
                if (!result.TryGetValue(job.RemoteItemId, out var existing)
                    || existing is not (TransferState.Queued or TransferState.Running))
                {
                    result[job.RemoteItemId] = job.State;
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Removes queued (not running) jobs that use a credential.
    /// </summary>
    public void RemoveQueuedForServer(string serverId)
    {
        lock (_lock)
        {
            _jobs.RemoveAll(j => j.RemoteServerId == serverId && j.State == TransferState.Queued);
            SaveLocked();
        }
    }

    public void ClearFinished()
    {
        lock (_lock)
        {
            _jobs.RemoveAll(j => j.State is TransferState.Completed or TransferState.Cancelled or TransferState.Failed);
            SaveLocked();
        }
    }

    public void SetPaused(bool paused)
    {
        lock (_lock)
        {
            _paused = paused;
            SaveLocked();
        }

        _signal.Release();
    }

    private async Task WorkerLoop(CancellationToken stopToken)
    {
        while (!stopToken.IsCancellationRequested)
        {
            try
            {
                await _signal.WaitAsync(TimeSpan.FromSeconds(30), stopToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            while (!stopToken.IsCancellationRequested)
            {
                TransferJob? job;
                lock (_lock)
                {
                    var now = DateTime.Now;
                    job = _paused ? null : _jobs.FirstOrDefault(j => j.State == TransferState.Queued && IsAllowedNow(j, now));
                    if (job is not null)
                    {
                        job.State = TransferState.Running;
                        job.StartedAt = DateTime.UtcNow;
                        job.DownloadedBytes = 0;
                        job.Error = null;
                        _currentJobCts = CancellationTokenSource.CreateLinkedTokenSource(stopToken);
                        SaveLocked();
                    }
                }

                if (job is null)
                {
                    TriggerScanIfNeeded();
                    break;
                }

                await RunJob(job, _currentJobCts!.Token, stopToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Jobs queued by a synchronization only run inside its download window (unless forced).
    /// </summary>
    internal static bool IsAllowedNow(TransferJob job, DateTime now)
    {
        if (job.SyncId is null || job.RunNow)
        {
            return true;
        }

        var sync = Plugin.Instance?.Configuration.Syncs.FirstOrDefault(s => s.Id == job.SyncId);
        if (sync is null)
        {
            return true;
        }

        try
        {
            return SyncSchedule.IsWindowOpen(sync.DownloadDays, sync.DownloadStart, sync.DownloadEnd, now);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private async Task RunJob(TransferJob job, CancellationToken jobToken, CancellationToken stopToken)
    {
        var partialPath = job.TargetPath + PartialSuffix;
        try
        {
            _logger.LogInformation("Starting {Action} of {Name} to {Path}", job.Action, job.DisplayName, job.TargetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(job.TargetPath)!);

            var server = RemoteJellyfinClient.GetServer(job.RemoteServerId);
            using (var download = await _remoteClient.OpenDownloadAsync(server, job.RemoteItemId, jobToken).ConfigureAwait(false))
            {
                var contentLength = download.Response.Content.Headers.ContentLength;
                if (contentLength is > 0)
                {
                    lock (_lock)
                    {
                        job.TotalBytes = contentLength;
                    }
                }

                var source = await download.Response.Content.ReadAsStreamAsync(jobToken).ConfigureAwait(false);
                await using (source.ConfigureAwait(false))
                {
                    var target = new FileStream(partialPath, FileMode.Create, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
                    await using (target.ConfigureAwait(false))
                    {
                        await CopyWithProgress(source, target, job, jobToken).ConfigureAwait(false);
                    }
                }
            }

            FinalizeFile(job, partialPath);

            lock (_lock)
            {
                job.State = TransferState.Completed;
                job.FinishedAt = DateTime.UtcNow;
                job.BytesPerSecond = null;
                _completedSinceLastScan = true;
                SaveLocked();
            }

            _logger.LogInformation("Finished {Action} of {Name}", job.Action, job.DisplayName);
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested)
        {
            // Server is shutting down: put the job back in the queue so it restarts next time.
            TryDelete(partialPath);
            lock (_lock)
            {
                ResetLocked(job);
                SaveLocked();
            }
        }
        catch (OperationCanceledException)
        {
            TryDelete(partialPath);
            lock (_lock)
            {
                job.State = TransferState.Cancelled;
                job.FinishedAt = DateTime.UtcNow;
                job.BytesPerSecond = null;
                SaveLocked();
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Transfer of {Name} failed", job.DisplayName);
            TryDelete(partialPath);
            lock (_lock)
            {
                job.State = TransferState.Failed;
                job.Error = ex.Message;
                job.FinishedAt = DateTime.UtcNow;
                job.BytesPerSecond = null;
                SaveLocked();
            }
        }
        finally
        {
            lock (_lock)
            {
                _currentJobCts?.Dispose();
                _currentJobCts = null;
            }
        }
    }

    private async Task CopyWithProgress(Stream source, Stream target, TransferJob job, CancellationToken token)
    {
        var buffer = new byte[BufferSize];
        var stopwatch = Stopwatch.StartNew();
        long total = 0;
        long lastBytes = 0;
        var lastTime = TimeSpan.Zero;

        int read;
        while ((read = await source.ReadAsync(buffer, token).ConfigureAwait(false)) > 0)
        {
            await target.WriteAsync(buffer.AsMemory(0, read), token).ConfigureAwait(false);
            total += read;

            var elapsed = stopwatch.Elapsed;
            if (elapsed - lastTime >= TimeSpan.FromSeconds(1))
            {
                var speed = (total - lastBytes) / (elapsed - lastTime).TotalSeconds;
                lastBytes = total;
                lastTime = elapsed;
                lock (_lock)
                {
                    job.DownloadedBytes = total;
                    job.BytesPerSecond = speed;
                }
            }
        }

        lock (_lock)
        {
            job.DownloadedBytes = total;
        }
    }

    /// <summary>
    /// Moves the downloaded file into place, backing up or deleting the replaced file.
    /// </summary>
    private void FinalizeFile(TransferJob job, string partialPath)
    {
        if (job.Action == TransferAction.Download)
        {
            File.Move(partialPath, job.TargetPath, overwrite: false);
            return;
        }

        var replaced = job.ReplacedPath!;
        var keepBackup = Plugin.Instance?.Configuration.KeepBackupOnReplace ?? true;
        string? backupPath = null;

        if (File.Exists(replaced))
        {
            if (keepBackup)
            {
                backupPath = replaced + ".bak";
                File.Move(replaced, backupPath, overwrite: true);
            }
            else
            {
                File.Delete(replaced);
            }
        }

        try
        {
            File.Move(partialPath, job.TargetPath, overwrite: true);
        }
        catch
        {
            // Restore the original file if the new one could not be moved into place.
            if (backupPath is not null && !File.Exists(replaced))
            {
                File.Move(backupPath, replaced);
            }

            throw;
        }
    }

    private void TriggerScanIfNeeded()
    {
        if (!_completedSinceLastScan || !(Plugin.Instance?.Configuration.ScanLibraryAfterTransfers ?? true))
        {
            return;
        }

        _completedSinceLastScan = false;
        _logger.LogInformation("Transfer queue empty, queueing library scan");
        _libraryManager.QueueLibraryScan();
    }

    private static void ResetLocked(TransferJob job)
    {
        job.State = TransferState.Queued;
        job.Error = null;
        job.DownloadedBytes = 0;
        job.BytesPerSecond = null;
        job.StartedAt = null;
        job.FinishedAt = null;
    }

    private void Load()
    {
        try
        {
            if (!File.Exists(StateFile))
            {
                return;
            }

            var state = JsonSerializer.Deserialize<QueueState>(File.ReadAllText(StateFile), JsonOptions);
            if (state is null)
            {
                return;
            }

            lock (_lock)
            {
                _paused = state.Paused;
                _jobs.Clear();
                _jobs.AddRange(state.Jobs);
                // Jobs created before credentials existed belong to the first (migrated) server.
                var defaultServer = Plugin.Instance?.Configuration.RemoteServers.FirstOrDefault()?.Id ?? string.Empty;
                foreach (var job in _jobs.Where(j => string.IsNullOrEmpty(j.RemoteServerId)))
                {
                    job.RemoteServerId = defaultServer;
                }

                foreach (var job in _jobs.Where(j => j.State == TransferState.Running))
                {
                    TryDelete(job.TargetPath + PartialSuffix);
                    ResetLocked(job);
                }
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not load transfer queue from {File}", StateFile);
        }
    }

    private void SaveLocked()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(StateFile)!);
            var tmp = StateFile + ".tmp";
            File.WriteAllText(tmp, JsonSerializer.Serialize(new QueueState { Paused = _paused, Jobs = _jobs }, JsonOptions));
            File.Move(tmp, StateFile, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Could not save transfer queue");
        }
    }

    private void TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not delete {Path}", path);
        }
    }

    private static string DisplayName(MediaEntry e) => e.Type switch
    {
        "Audio" => $"{e.AlbumArtist ?? e.Artist} - {e.Album} - {e.Name}",
        "Episode" => $"{e.SeriesName} - {EpisodeCode(e)} - {e.Name}",
        _ => NameWithYear(e)
    };

    /// <summary>"S01E02" (or "S01E02-E03" for multi-episode files).</summary>
    private static string EpisodeCode(MediaEntry e) =>
        $"S{e.SeasonNumber ?? 0:D2}E{e.EpisodeNumber ?? 0:D2}" +
        (e.EpisodeNumberEnd is { } end && end != e.EpisodeNumber ? $"-E{end:D2}" : string.Empty);

    /// <summary>
    /// Folders of an episode below the destination: the remote ones from the series folder down
    /// (e.g. "Show (2010)/Season 01"), or "Series/Season NN" when the remote path doesn't show them.
    /// </summary>
    private static List<string> EpisodeFolders(MediaEntry e)
    {
        var series = LibraryComparer.Normalize(e.SeriesName);
        if (!string.IsNullOrEmpty(e.Path) && series.Length > 0)
        {
            var parts = e.Path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            // Look for the series folder among the (at most three) folders above the file.
            for (var i = parts.Length - 2; i >= Math.Max(0, parts.Length - 4); i--)
            {
                if (LibraryComparer.Normalize(parts[i]).Contains(series, StringComparison.Ordinal))
                {
                    return parts[i..^1].ToList();
                }
            }
        }

        var season = e.SeasonNumber is 0 ? "Specials" : $"Season {e.SeasonNumber ?? 1:D2}";
        return [e.SeriesName ?? "Unknown Series", season];
    }

    /// <summary>
    /// "Name (Year)", without duplicating the year when the name already ends with it.
    /// </summary>
    private static string NameWithYear(MediaEntry e) =>
        e.Year is null || e.Name.EndsWith($"({e.Year})", StringComparison.Ordinal)
            ? e.Name
            : $"{e.Name} ({e.Year})";

    /// <summary>
    /// Name of the folder that contains the file on the remote server (e.g. "Movie (2001)"),
    /// so downloaded movies keep the same folder naming as the remote library.
    /// </summary>
    private static string? RemoteParentFolder(MediaEntry e)
    {
        if (string.IsNullOrEmpty(e.Path))
        {
            return null;
        }

        var parts = e.Path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
        {
            return null;
        }

        // Only trust the folder if it is clearly the movie folder and not the library root.
        var folder = parts[^2];
        var title = LibraryComparer.Normalize(e.Name);
        return title.Length > 0 && LibraryComparer.Normalize(folder).Contains(title, StringComparison.Ordinal)
            ? folder
            : null;
    }

    private static string BuildFileName(MediaEntry e)
    {
        if (!string.IsNullOrWhiteSpace(e.FileName))
        {
            return Sanitize(e.FileName);
        }

        var ext = string.IsNullOrEmpty(e.Container) ? "bin" : e.Container.Split(',')[0];
        var name = e.Type switch
        {
            "Audio" => e.TrackNumber is null ? e.Name : $"{e.TrackNumber:D2} - {e.Name}",
            "Episode" => $"{e.SeriesName} - {EpisodeCode(e)} - {e.Name}",
            _ => NameWithYear(e)
        };
        return Sanitize($"{name}.{ext}");
    }

    /// <summary>
    /// Makes a string safe to use as a single path segment.
    /// </summary>
    private static string Sanitize(string value)
    {
        var invalid = Path.GetInvalidFileNameChars().Concat(['/', '\\', ':', '*', '?', '"', '<', '>', '|']).ToHashSet();
        var clean = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        if (clean.Length == 0 || clean == "." || clean == "..")
        {
            clean = "_";
        }

        return clean.Length > 200 ? clean[..200] : clean;
    }

    private static TransferJob Clone(TransferJob j) => j.Clone();

    public void Dispose()
    {
        _stopCts?.Dispose();
        _currentJobCts?.Dispose();
        _signal.Dispose();
    }

    private sealed class QueueState
    {
        public bool Paused { get; set; }

        public List<TransferJob> Jobs { get; set; } = [];
    }
}
