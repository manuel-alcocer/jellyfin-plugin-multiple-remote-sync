namespace Jellyfin.Plugin.MultipleRemoteSync.Models;

public enum DiffStatus
{
    /// <summary>Exists only on the remote server.</summary>
    OnlyRemote,

    /// <summary>Exists only locally.</summary>
    OnlyLocal,

    /// <summary>Exists on both but the files differ (quality, size, codec...).</summary>
    Different,

    /// <summary>Exists on both and looks identical.</summary>
    Same,

    /// <summary>Not in the local library, but already downloaded to an alternate folder.</summary>
    InAlternatePath
}

public class DiffEntry
{
    public DiffStatus Status { get; set; }

    public MediaEntry? Local { get; set; }

    public MediaEntry? Remote { get; set; }

    /// <summary>Human readable list of differences.</summary>
    public List<string> Differences { get; set; } = [];

    /// <summary>True when the remote file looks better than the local one.</summary>
    public bool RemoteIsBetter { get; set; }

    /// <summary>Path of a copy of the remote file found in an alternate download folder.</summary>
    public string? AlternatePath { get; set; }
}

public class CompareResult
{
    public string LocalLibraryId { get; set; } = string.Empty;

    public string RemoteLibraryId { get; set; } = string.Empty;

    public string CollectionType { get; set; } = string.Empty;

    public DateTime GeneratedAt { get; set; } = DateTime.UtcNow;

    public List<DiffEntry> Entries { get; set; } = [];
}

public class LibraryInfo
{
    public string Id { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public string CollectionType { get; set; } = string.Empty;

    public List<string> Locations { get; set; } = [];
}
