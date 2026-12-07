using System.Globalization;
using System.Text;
using Jellyfin.Data.Enums;
using Jellyfin.Plugin.MultipleRemoteSync.Models;

namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Matches items between the local and the remote library and computes their differences.
/// </summary>
public class LibraryComparer
{
    private static readonly HashSet<string> LosslessCodecs = new(StringComparer.OrdinalIgnoreCase)
    {
        "flac", "alac", "wav", "pcm_s16le", "pcm_s24le", "ape", "wavpack", "dsd"
    };

    private readonly LocalLibraryReader _localReader;
    private readonly RemoteJellyfinClient _remoteClient;

    public LibraryComparer(LocalLibraryReader localReader, RemoteJellyfinClient remoteClient)
    {
        _localReader = localReader;
        _remoteClient = remoteClient;
    }

    public async Task<CompareResult> CompareAsync(CompareRequest request, CancellationToken cancellationToken)
    {
        var localIds = request.GetLocalIds();
        var remoteIds = request.GetRemoteIds();
        if (localIds.Count == 0 || remoteIds.Count == 0)
        {
            throw new ArgumentException("Select at least one local and one remote library");
        }

        var libraries = localIds
            .Select(id => _localReader.GetLibrary(id) ?? throw new ArgumentException($"Local library not found: {id}"))
            .ToList();
        var collectionType = libraries[0].CollectionType;
        if (libraries.Any(l => l.CollectionType != collectionType))
        {
            throw new ArgumentException("All libraries of a comparison must be of the same type");
        }

        var (kind, remoteType) = collectionType switch
        {
            "movies" => (BaseItemKind.Movie, "Movie"),
            "music" => (BaseItemKind.Audio, "Audio"),
            "tvshows" => (BaseItemKind.Episode, "Episode"),
            _ => throw new ArgumentException($"Unsupported library type '{collectionType}'. Only movies, music and TV shows are supported.")
        };

        var server = RemoteJellyfinClient.GetServer(request.RemoteServerId);
        var local = localIds.SelectMany(id => _localReader.GetItems(id, kind))
            .DistinctBy(e => e.Id)
            .ToList();
        var remote = new List<MediaEntry>();
        foreach (var id in remoteIds)
        {
            remote.AddRange(await _remoteClient.GetItemsAsync(server, id, remoteType, cancellationToken).ConfigureAwait(false));
        }

        remote = remote.DistinctBy(e => e.Id).ToList();

        var entries = Compare(local, remote, kind == BaseItemKind.Audio);
        var config = Plugin.Instance?.Configuration;
        var alternatePaths = (config?.AlternatePaths ?? [])
            .Append(config?.LastCustomDownloadPath ?? string.Empty)
            .Where(p => !string.IsNullOrWhiteSpace(p))
            .Distinct(StringComparer.Ordinal);
        ApplyAlternateCopies(entries, alternatePaths);

        return new CompareResult
        {
            LocalLibraryIds = localIds,
            RemoteLibraryIds = remoteIds,
            CollectionType = collectionType,
            Entries = entries
        };
    }

    /// <summary>
    /// Marks remote items whose file already exists in one of the alternate download folders
    /// (matched by file name and size, so manually copied files are recognized too).
    /// </summary>
    public static void ApplyAlternateCopies(List<DiffEntry> entries, IEnumerable<string> alternatePaths)
    {
        var index = new Dictionary<string, List<FileInfo>>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in alternatePaths.Where(Directory.Exists))
        {
            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(root, "*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true });
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var file in files)
            {
                var info = new FileInfo(file);
                if (!index.TryGetValue(info.Name, out var list))
                {
                    index[info.Name] = list = [];
                }

                list.Add(info);
            }
        }

        if (index.Count == 0)
        {
            return;
        }

        foreach (var entry in entries)
        {
            if (entry.Remote?.FileName is not { Length: > 0 } fileName
                || entry.Status is not (DiffStatus.OnlyRemote or DiffStatus.Different)
                || !index.TryGetValue(fileName, out var candidates))
            {
                continue;
            }

            // Require the same size when the remote server reports it.
            var match = candidates.FirstOrDefault(f => entry.Remote.Size is not > 0 || f.Length == entry.Remote.Size);
            if (match is null)
            {
                continue;
            }

            entry.AlternatePath = match.FullName;
            if (entry.Status == DiffStatus.OnlyRemote)
            {
                entry.Status = DiffStatus.InAlternatePath;
            }
        }
    }

    public static List<DiffEntry> Compare(List<MediaEntry> local, List<MediaEntry> remote, bool isMusic)
    {
        // Index local items by every key they produce.
        var index = new Dictionary<string, List<MediaEntry>>(StringComparer.Ordinal);
        foreach (var item in local)
        {
            foreach (var key in GetKeys(item, isMusic))
            {
                if (!index.TryGetValue(key, out var list))
                {
                    index[key] = list = [];
                }

                list.Add(item);
            }
        }

        var matchedLocal = new HashSet<MediaEntry>(ReferenceEqualityComparer.Instance);
        var result = new List<DiffEntry>();

        foreach (var r in DistinctRemote(remote, isMusic))
        {
            MediaEntry? match = null;
            foreach (var key in GetKeys(r, isMusic))
            {
                if (index.TryGetValue(key, out var candidates))
                {
                    match = candidates.FirstOrDefault(c => !matchedLocal.Contains(c));
                    if (match is not null)
                    {
                        break;
                    }
                }
            }

            if (match is null)
            {
                result.Add(new DiffEntry { Status = DiffStatus.OnlyRemote, Remote = r });
                continue;
            }

            matchedLocal.Add(match);
            var diff = new DiffEntry { Local = match, Remote = r };
            diff.Differences = GetDifferences(match, r, isMusic, out var remoteIsBetter);
            diff.RemoteIsBetter = remoteIsBetter;
            diff.Status = diff.Differences.Count == 0 ? DiffStatus.Same : DiffStatus.Different;
            result.Add(diff);
        }

        result.AddRange(local
            .Where(l => !matchedLocal.Contains(l))
            .Select(l => new DiffEntry { Status = DiffStatus.OnlyLocal, Local = l }));

        return result
            .OrderBy(d => d.Status)
            .ThenBy(d => SortName(d.Remote ?? d.Local!, isMusic), StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    /// <summary>
    /// The same item can exist in several remote libraries (or twice in one): keep only the best copy,
    /// so it is reported and downloaded once.
    /// </summary>
    private static IEnumerable<MediaEntry> DistinctRemote(List<MediaEntry> remote, bool isMusic)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var ordered = remote
            .OrderByDescending(e => isMusic && LosslessCodecs.Contains(e.AudioCodec ?? string.Empty))
            .ThenByDescending(e => e.Height ?? 0)
            .ThenByDescending(e => e.Bitrate ?? 0)
            .ThenByDescending(e => e.Size ?? 0);
        foreach (var item in ordered)
        {
            var keys = GetKeys(item, isMusic).ToList();
            if (keys.Any(seen.Contains))
            {
                continue;
            }

            seen.UnionWith(keys);
            yield return item;
        }
    }

    private static string SortName(MediaEntry e, bool isMusic) =>
        isMusic
            ? $"{e.AlbumArtist ?? e.Artist}|{e.Album}|{e.DiscNumber:D3}|{e.TrackNumber:D4}|{e.Name}"
            : e.Type == "Episode"
                ? $"{e.SeriesName}|{e.SeasonNumber:D3}|{e.EpisodeNumber:D4}|{e.Name}"
                : e.Name;

    private static IEnumerable<string> GetKeys(MediaEntry e, bool isMusic)
    {
        if (isMusic)
        {
            foreach (var provider in new[] { "MusicBrainzTrack", "MusicBrainzRecording" })
            {
                if (e.ProviderIds.TryGetValue(provider, out var id))
                {
                    yield return $"{provider.ToLowerInvariant()}:{id.ToLowerInvariant()}";
                }
            }

            var artist = Normalize(e.AlbumArtist ?? e.Artist);
            var album = Normalize(e.Album);
            if (e.TrackNumber is not null && album.Length > 0)
            {
                yield return $"track:{artist}|{album}|{e.DiscNumber ?? 1}|{e.TrackNumber}";
            }

            yield return $"title:{artist}|{album}|{Normalize(e.Name)}";
        }
        else if (e.Type == "Episode")
        {
            foreach (var key in GetEpisodeKeys(e))
            {
                yield return key;
            }
        }
        else
        {
            foreach (var provider in new[] { "Tmdb", "Imdb" })
            {
                if (e.ProviderIds.TryGetValue(provider, out var id))
                {
                    yield return $"{provider.ToLowerInvariant()}:{id.ToLowerInvariant()}";
                }
            }

            yield return $"title:{Normalize(e.Name)}|{e.Year}";
        }
    }

    /// <summary>
    /// Episode ids first, then series (by provider id or name) + season + episode number, then series + title.
    /// </summary>
    private static IEnumerable<string> GetEpisodeKeys(MediaEntry e)
    {
        foreach (var provider in new[] { "Tvdb", "Tmdb", "Imdb" })
        {
            if (e.ProviderIds.TryGetValue(provider, out var id))
            {
                yield return $"episode-{provider.ToLowerInvariant()}:{id.ToLowerInvariant()}";
            }
        }

        var series = new List<string>();
        foreach (var provider in new[] { "Tvdb", "Tmdb", "Imdb" })
        {
            if (e.SeriesProviderIds.TryGetValue(provider, out var id))
            {
                series.Add($"{provider.ToLowerInvariant()}:{id.ToLowerInvariant()}");
            }
        }

        var name = Normalize(e.SeriesName);
        if (name.Length > 0)
        {
            series.Add($"name:{name}");
        }

        if (e.SeasonNumber is not null && e.EpisodeNumber is not null)
        {
            foreach (var s in series)
            {
                yield return $"sxe:{s}|{e.SeasonNumber}|{e.EpisodeNumber}";
            }
        }

        if (name.Length > 0)
        {
            yield return $"episode-title:{name}|{e.SeasonNumber}|{Normalize(e.Name)}";
        }
    }

    private static List<string> GetDifferences(MediaEntry local, MediaEntry remote, bool isMusic, out bool remoteIsBetter)
    {
        var diffs = new List<string>();
        remoteIsBetter = false;

        if (!isMusic && local.Height != remote.Height && ((local.Height ?? 0) > 0 || (remote.Height ?? 0) > 0))
        {
            diffs.Add($"Resolution: {Res(local)} → {Res(remote)}");
            remoteIsBetter = (remote.Height ?? 0) > (local.Height ?? 0);
        }

        if (!isMusic && !Eq(local.VideoCodec, remote.VideoCodec))
        {
            diffs.Add($"Video codec: {local.VideoCodec ?? "?"} → {remote.VideoCodec ?? "?"}");
        }

        if (!Eq(local.AudioCodec, remote.AudioCodec))
        {
            diffs.Add($"Audio codec: {local.AudioCodec ?? "?"} → {remote.AudioCodec ?? "?"}");
            if (isMusic && LosslessCodecs.Contains(remote.AudioCodec ?? string.Empty)
                && !LosslessCodecs.Contains(local.AudioCodec ?? string.Empty))
            {
                remoteIsBetter = true;
            }
        }

        if (!Eq(local.Container, remote.Container))
        {
            diffs.Add($"Container: {local.Container ?? "?"} → {remote.Container ?? "?"}");
        }

        if (local.Bitrate is > 0 && remote.Bitrate is > 0
            && Math.Abs(local.Bitrate.Value - remote.Bitrate.Value) > local.Bitrate.Value * 0.05)
        {
            diffs.Add($"Bitrate: {Kbps(local.Bitrate)} → {Kbps(remote.Bitrate)}");
            if (local.Height == remote.Height && remote.Bitrate > local.Bitrate
                && (!isMusic || Eq(local.AudioCodec, remote.AudioCodec)))
            {
                remoteIsBetter = true;
            }
        }

        if (local.Size is > 0 && remote.Size is > 0 && local.Size != remote.Size
            && Math.Abs(local.Size.Value - remote.Size.Value) > local.Size.Value * 0.01)
        {
            diffs.Add($"Size: {Mb(local.Size)} → {Mb(remote.Size)}");
        }

        return diffs;
    }

    private static bool Eq(string? a, string? b) =>
        string.IsNullOrEmpty(a) || string.IsNullOrEmpty(b) || string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static string Res(MediaEntry e) => e.Height is > 0 ? $"{e.Width}x{e.Height}" : "?";

    private static string Kbps(int? b) => b is null ? "?" : $"{b / 1000} kbps";

    private static string Mb(long? s) => s is null ? "?" : $"{s / 1024d / 1024d:F1} MB";

    /// <summary>
    /// Lowercases, removes diacritics and keeps only letters and digits.
    /// </summary>
    public static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return string.Empty;
        }

        var decomposed = value.Normalize(NormalizationForm.FormD);
        var sb = new StringBuilder(decomposed.Length);
        foreach (var c in decomposed)
        {
            if (CharUnicodeInfo.GetUnicodeCategory(c) == UnicodeCategory.NonSpacingMark)
            {
                continue;
            }

            if (char.IsLetterOrDigit(c))
            {
                sb.Append(char.ToLowerInvariant(c));
            }
        }

        return sb.ToString();
    }
}
