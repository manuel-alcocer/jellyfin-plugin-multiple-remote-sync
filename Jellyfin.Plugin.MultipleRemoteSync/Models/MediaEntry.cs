namespace Jellyfin.Plugin.MultipleRemoteSync.Models;

/// <summary>
/// Normalized representation of a media file (movie or audio track) on either server.
/// </summary>
public class MediaEntry
{
    public string Id { get; set; } = string.Empty;

    /// <summary>Movie or Audio.</summary>
    public string Type { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public int? Year { get; set; }

    // Music specific
    public string? Album { get; set; }

    public string? AlbumArtist { get; set; }

    public string? Artist { get; set; }

    /// <summary>Id of the album item on its server (to open the album page).</summary>
    public string? AlbumId { get; set; }

    /// <summary>Id of the album artist item on its server (to open the artist page).</summary>
    public string? AlbumArtistId { get; set; }

    public int? TrackNumber { get; set; }

    public int? DiscNumber { get; set; }

    public Dictionary<string, string> ProviderIds { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    public string? Path { get; set; }

    public string? FileName { get; set; }

    public string? Container { get; set; }

    public long? Size { get; set; }

    public int? Bitrate { get; set; }

    public int? Width { get; set; }

    public int? Height { get; set; }

    public string? VideoCodec { get; set; }

    public string? AudioCodec { get; set; }

    public long? RunTimeTicks { get; set; }
}
