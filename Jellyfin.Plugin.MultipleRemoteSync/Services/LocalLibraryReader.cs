using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MultipleRemoteSync.Models;
using MediaBrowser.Controller.Entities;
using MediaBrowser.Controller.Entities.Movies;
using MediaBrowser.Controller.Library;
using MediaBrowser.Model.Entities;
using AudioItem = MediaBrowser.Controller.Entities.Audio.Audio;

namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Reads libraries and items of the local Jellyfin server.
/// </summary>
public class LocalLibraryReader
{
    private readonly ILibraryManager _libraryManager;

    public LocalLibraryReader(ILibraryManager libraryManager)
    {
        _libraryManager = libraryManager;
    }

    public List<LibraryInfo> GetLibraries()
    {
        return _libraryManager.GetVirtualFolders()
            .Select(f => new LibraryInfo
            {
                Id = f.ItemId,
                Name = f.Name,
                CollectionType = f.CollectionType?.ToString().ToLowerInvariant() ?? string.Empty,
                Locations = f.Locations?.ToList() ?? []
            })
            .ToList();
    }

    public LibraryInfo? GetLibrary(string id) =>
        GetLibraries().FirstOrDefault(l => string.Equals(l.Id, id, StringComparison.OrdinalIgnoreCase));

    public List<MediaEntry> GetItems(string libraryId, BaseItemKind kind)
    {
        var query = new InternalItemsQuery
        {
            IncludeItemTypes = [kind],
            AncestorIds = [Guid.Parse(libraryId)],
            Recursive = true,
            IsVirtualItem = false
        };

        return _libraryManager.GetItemList(query)
            .Where(i => !string.IsNullOrEmpty(i.Path))
            .Select(ToEntry)
            .ToList();
    }

    public BaseItem? GetItem(string id) =>
        Guid.TryParse(id, out var guid) ? _libraryManager.GetItemById(guid) : null;

    public static MediaEntry ToEntry(BaseItem item)
    {
        var entry = new MediaEntry
        {
            Id = item.Id.ToString("N"),
            Type = item is AudioItem ? "Audio" : item is Movie ? "Movie" : item.GetType().Name,
            Name = item.Name,
            Year = item.ProductionYear,
            Path = item.Path,
            FileName = Path.GetFileName(item.Path),
            Container = item.Container,
            RunTimeTicks = item.RunTimeTicks,
            TrackNumber = item.IndexNumber,
            DiscNumber = item.ParentIndexNumber,
            ProviderIds = new Dictionary<string, string>(item.ProviderIds ?? new Dictionary<string, string>(), StringComparer.OrdinalIgnoreCase)
        };

        if (item is AudioItem audio)
        {
            entry.Album = audio.Album;
            entry.AlbumArtist = audio.AlbumArtists?.FirstOrDefault();
            entry.Artist = audio.Artists?.FirstOrDefault();
        }

        var source = item.GetMediaSources(false).FirstOrDefault();
        if (source is not null)
        {
            entry.Size = source.Size;
            entry.Bitrate = source.Bitrate;
            entry.Container ??= source.Container;
            foreach (var stream in source.MediaStreams ?? [])
            {
                if (stream.Type == MediaStreamType.Video && entry.VideoCodec is null)
                {
                    entry.VideoCodec = stream.Codec;
                    entry.Width = stream.Width;
                    entry.Height = stream.Height;
                }
                else if (stream.Type == MediaStreamType.Audio && entry.AudioCodec is null)
                {
                    entry.AudioCodec = stream.Codec;
                }
            }
        }

        if (entry.Size is null && !string.IsNullOrEmpty(item.Path) && File.Exists(item.Path))
        {
            entry.Size = new FileInfo(item.Path).Length;
        }

        return entry;
    }
}
