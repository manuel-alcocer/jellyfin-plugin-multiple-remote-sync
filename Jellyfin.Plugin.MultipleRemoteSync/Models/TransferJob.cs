namespace Jellyfin.Plugin.MultipleRemoteSync.Models;

public enum TransferAction
{
    /// <summary>Copy a remote item into a local library folder.</summary>
    Download,

    /// <summary>Overwrite an existing local file with the remote one.</summary>
    Replace
}

public enum TransferState
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

public class TransferJob
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public TransferAction Action { get; set; }

    public TransferState State { get; set; } = TransferState.Queued;

    /// <summary>Credential used to download the item.</summary>
    public string RemoteServerId { get; set; } = string.Empty;

    public string RemoteItemId { get; set; } = string.Empty;

    /// <summary>Local item that will be replaced (Replace only).</summary>
    public string? LocalItemId { get; set; }

    /// <summary>Final absolute path of the file on disk.</summary>
    public string TargetPath { get; set; } = string.Empty;

    /// <summary>Path of the file being replaced (Replace only).</summary>
    public string? ReplacedPath { get; set; }

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Synchronization that queued this job: it only runs inside that sync's download window.
    /// </summary>
    public string? SyncId { get; set; }

    /// <summary>User asked to run this job now, ignoring the schedule window.</summary>
    public bool RunNow { get; set; }

    public long? TotalBytes { get; set; }

    public long DownloadedBytes { get; set; }

    public double? BytesPerSecond { get; set; }

    public string? Error { get; set; }

    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public DateTime? StartedAt { get; set; }

    public DateTime? FinishedAt { get; set; }

    public TransferJob Clone() => (TransferJob)MemberwiseClone();
}

public class EnqueueRequest
{
    public TransferAction Action { get; set; }

    public string RemoteServerId { get; set; } = string.Empty;

    public string RemoteItemId { get; set; } = string.Empty;

    /// <summary>Required for Replace.</summary>
    public string? LocalItemId { get; set; }

    /// <summary>Required for Download: a local library folder or any absolute path on the server.</summary>
    public string? TargetLocation { get; set; }

    /// <summary>Synchronization that queued this transfer (internal use).</summary>
    public string? SyncId { get; set; }
}

public class CompareRequest
{
    public string RemoteServerId { get; set; } = string.Empty;

    public string LocalLibraryId { get; set; } = string.Empty;

    public string RemoteLibraryId { get; set; } = string.Empty;
}
