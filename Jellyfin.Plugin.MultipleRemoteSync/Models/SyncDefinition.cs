namespace Jellyfin.Plugin.MultipleRemoteSync.Models;

public enum DestinationType
{
    /// <summary>Download into the local library (and replace local files when they differ).</summary>
    Library,

    /// <summary>Download into a custom folder, never touching the library.</summary>
    Custom
}

/// <summary>
/// A synchronization: which libraries to compare, where to download, when to compare and download,
/// which kind of differences and which filter. Stored in the plugin configuration.
/// </summary>
public class SyncDefinition
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");

    public string Name { get; set; } = string.Empty;

    // 1. Credential and libraries
    public string RemoteServerId { get; set; } = string.Empty;

    /// <summary>Local libraries compared as a whole (all of the same type).</summary>
    public List<string> LocalLibraryIds { get; set; } = [];

    /// <summary>Remote libraries compared as a whole (same type as the local ones).</summary>
    public List<string> RemoteLibraryIds { get; set; } = [];

    /// <summary>Legacy single local library (before 1.0.3); migrated into <see cref="LocalLibraryIds"/>.</summary>
    public string LocalLibraryId { get; set; } = string.Empty;

    /// <summary>Legacy single remote library (before 1.0.3); migrated into <see cref="RemoteLibraryIds"/>.</summary>
    public string RemoteLibraryId { get; set; } = string.Empty;

    public string LocalName { get; set; } = string.Empty;

    public string RemoteName { get; set; } = string.Empty;

    public string CollectionType { get; set; } = string.Empty;

    // 2. Destination
    public DestinationType DestinationType { get; set; } = DestinationType.Library;

    /// <summary>Library folder (Library) or absolute folder (Custom).</summary>
    public string DestinationPath { get; set; } = string.Empty;

    // 3. Schedules (server local time)
    public bool CompareEnabled { get; set; } = true;

    public List<DayOfWeek> CompareDays { get; set; } = AllDays();

    /// <summary>"HH:mm": time at which the automatic comparison runs.</summary>
    public string CompareTime { get; set; } = "03:00";

    public List<DayOfWeek> DownloadDays { get; set; } = AllDays();

    /// <summary>"HH:mm": start of the download window.</summary>
    public string DownloadStart { get; set; } = "03:00";

    /// <summary>"HH:mm": end of the download window. If not after the start, it ends the next day.</summary>
    public string DownloadEnd { get; set; } = "06:00";

    // 4. Kind of differences
    public List<DiffStatus> Statuses { get; set; } = [DiffStatus.OnlyRemote];

    // 5. Filter
    public SyncFilter Filter { get; set; } = new();

    /// <summary>Queue every matching item automatically after each comparison.</summary>
    public bool AutoQueue { get; set; }

    public static List<DayOfWeek> AllDays() =>
    [
        DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday,
        DayOfWeek.Friday, DayOfWeek.Saturday, DayOfWeek.Sunday
    ];
}

public class SyncFilter
{
    /// <summary>Text contained in title, artist, album or file name.</summary>
    public string Text { get; set; } = string.Empty;

    /// <summary>Only items where the remote file is better (applies to "Different").</summary>
    public bool OnlyRemoteBetter { get; set; }

    public int? YearFrom { get; set; }

    public int? YearTo { get; set; }

    /// <summary>Minimum vertical resolution of the remote file (movies).</summary>
    public int? MinHeight { get; set; }

    /// <summary>Only lossless remote files (music).</summary>
    public bool LosslessOnly { get; set; }
}

/// <summary>
/// Runtime state of a synchronization. Persisted in the plugin data folder.
/// </summary>
public class SyncStatus
{
    public bool Checking { get; set; }

    public DateTime? LastCheck { get; set; }

    public string? LastError { get; set; }

    /// <summary>Items matching the sync statuses and filter, per status.</summary>
    public Dictionary<DiffStatus, int> Matching { get; set; } = [];

    /// <summary>Number of transfers queued automatically in the last comparison.</summary>
    public int AutoQueued { get; set; }

    /// <summary>Last scheduled comparison time already handled.</summary>
    public DateTime? LastScheduledCompare { get; set; }
}

/// <summary>An entry of a sync view: comparison entry plus queue state.</summary>
public class SyncViewEntry
{
    public DiffEntry Entry { get; set; } = new();

    /// <summary>Download, Replace, or null when the entry can only be viewed.</summary>
    public TransferAction? Action { get; set; }

    /// <summary>State of the transfer for this item if it is in the queue.</summary>
    public TransferState? QueueState { get; set; }
}

public class SyncEnqueueRequest
{
    public List<SyncEnqueueItem> Items { get; set; } = [];
}

public class SyncEnqueueItem
{
    public string RemoteItemId { get; set; } = string.Empty;

    public string? LocalItemId { get; set; }

    public DiffStatus Status { get; set; }
}
