using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Jellyfin.Plugin.MultipleRemoteSync.Configuration;
using Jellyfin.Plugin.MultipleRemoteSync.Models;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.MultipleRemoteSync.Services;

/// <summary>
/// Minimal client for the Jellyfin HTTP API of remote servers. Every call uses one stored credential.
/// </summary>
public class RemoteJellyfinClient
{
    private const string ClientName = "Multiple Remote Sync Plugin";
    private const int PageSize = 500;

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<RemoteJellyfinClient> _logger;
    private readonly SemaphoreSlim _authLock = new(1, 1);

    public RemoteJellyfinClient(IHttpClientFactory httpClientFactory, ILogger<RemoteJellyfinClient> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static PluginConfiguration Config =>
        Plugin.Instance?.Configuration ?? throw new InvalidOperationException("Plugin not initialized");

    /// <summary>
    /// Returns the stored credential with the given id.
    /// </summary>
    public static RemoteServer GetServer(string? serverId) =>
        Config.RemoteServers.FirstOrDefault(s => s.Id == serverId)
        ?? throw new ArgumentException("Remote server credential not found");

    /// <summary>
    /// Logs in with the credential's username and password and stores the session in it
    /// (the caller is responsible for saving the configuration).
    /// </summary>
    public async Task LoginAsync(RemoteServer server, CancellationToken cancellationToken)
    {
        server.Url = NormalizeUrl(server.Url);
        using var client = CreateClient(server.Url, token: null);
        using var response = await client.PostAsJsonAsync(
            "Users/AuthenticateByName",
            new { Username = server.Username, Pw = server.Password },
            cancellationToken).ConfigureAwait(false);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Authentication failed on {server.Url}: {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        using var doc = await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
        var root = doc.RootElement;
        server.AccessToken = root.GetProperty("AccessToken").GetString() ?? string.Empty;
        server.UserId = root.GetProperty("User").GetProperty("Id").GetString() ?? string.Empty;

        try
        {
            using var infoClient = CreateClient(server.Url, server.AccessToken);
            using var info = await GetJsonAsync(infoClient, "System/Info/Public", cancellationToken).ConfigureAwait(false);
            server.ServerName = GetString(info.RootElement, "ServerName") ?? string.Empty;
            server.ServerId = GetString(info.RootElement, "Id") ?? string.Empty;
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read remote server info of {Url}", server.Url);
        }
    }

    public async Task<List<LibraryInfo>> GetLibrariesAsync(RemoteServer server, CancellationToken cancellationToken)
    {
        using var doc = await GetJsonWithReauthAsync(server, $"UserViews?userId={server.UserId}", cancellationToken)
            .ConfigureAwait(false);

        var result = new List<LibraryInfo>();
        foreach (var item in doc.RootElement.GetProperty("Items").EnumerateArray())
        {
            result.Add(new LibraryInfo
            {
                Id = GetString(item, "Id") ?? string.Empty,
                Name = GetString(item, "Name") ?? string.Empty,
                CollectionType = GetString(item, "CollectionType") ?? string.Empty
            });
        }

        return result;
    }

    /// <summary>
    /// Returns every movie, episode or audio track inside the given remote library.
    /// </summary>
    public async Task<List<MediaEntry>> GetItemsAsync(RemoteServer server, string libraryId, string itemType, CancellationToken cancellationToken)
    {
        var result = new List<MediaEntry>();
        var startIndex = 0;

        while (true)
        {
            using var doc = await GetJsonWithReauthAsync(
                server,
                () => $"Items?userId={server.UserId}&parentId={libraryId}&recursive=true" +
                      $"&includeItemTypes={itemType}&fields=ProviderIds,MediaSources,Path" +
                      $"&enableImages=false&enableUserData=false&startIndex={startIndex}&limit={PageSize}",
                cancellationToken).ConfigureAwait(false);
            var items = doc.RootElement.GetProperty("Items");
            var count = 0;
            foreach (var item in items.EnumerateArray())
            {
                count++;
                // Missing episodes shown by the remote server are virtual items without a file.
                if (GetString(item, "LocationType") == "Virtual")
                {
                    continue;
                }

                result.Add(ParseItem(item));
            }

            var total = doc.RootElement.TryGetProperty("TotalRecordCount", out var t) ? t.GetInt32() : 0;
            startIndex += count;
            if (count == 0 || startIndex >= total)
            {
                break;
            }
        }

        if (itemType == "Episode")
        {
            var seriesIds = await GetSeriesProviderIdsAsync(server, libraryId, cancellationToken).ConfigureAwait(false);
            foreach (var entry in result)
            {
                if (entry.SeriesId is not null && seriesIds.TryGetValue(entry.SeriesId, out var ids))
                {
                    entry.SeriesProviderIds = ids;
                }
            }
        }

        return result;
    }

    /// <summary>
    /// Provider ids of every series of a remote library, by series id (episodes don't carry them).
    /// </summary>
    private async Task<Dictionary<string, Dictionary<string, string>>> GetSeriesProviderIdsAsync(
        RemoteServer server, string libraryId, CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, Dictionary<string, string>>(StringComparer.OrdinalIgnoreCase);
        var startIndex = 0;
        while (true)
        {
            using var doc = await GetJsonWithReauthAsync(
                server,
                () => $"Items?userId={server.UserId}&parentId={libraryId}&recursive=true&includeItemTypes=Series" +
                      $"&fields=ProviderIds&enableImages=false&enableUserData=false&startIndex={startIndex}&limit={PageSize}",
                cancellationToken).ConfigureAwait(false);
            var items = doc.RootElement.GetProperty("Items");
            var count = 0;
            foreach (var item in items.EnumerateArray())
            {
                count++;
                if (GetString(item, "Id") is { } id)
                {
                    result[id] = ReadProviderIds(item);
                }
            }

            var total = doc.RootElement.TryGetProperty("TotalRecordCount", out var t) ? t.GetInt32() : 0;
            startIndex += count;
            if (count == 0 || startIndex >= total)
            {
                return result;
            }
        }
    }

    private static Dictionary<string, string> ReadProviderIds(JsonElement item)
    {
        var ids = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (item.TryGetProperty("ProviderIds", out var providers) && providers.ValueKind == JsonValueKind.Object)
        {
            foreach (var p in providers.EnumerateObject())
            {
                var value = p.Value.ValueKind == JsonValueKind.String ? p.Value.GetString() : null;
                if (!string.IsNullOrWhiteSpace(value))
                {
                    ids[p.Name] = value;
                }
            }
        }

        return ids;
    }

    public async Task<MediaEntry> GetItemAsync(RemoteServer server, string itemId, CancellationToken cancellationToken)
    {
        using var doc = await GetJsonWithReauthAsync(
            server,
            () => $"Items?userId={server.UserId}&ids={itemId}&fields=ProviderIds,MediaSources,Path&enableImages=false",
            cancellationToken).ConfigureAwait(false);

        var items = doc.RootElement.GetProperty("Items");
        if (items.GetArrayLength() == 0)
        {
            throw new InvalidOperationException($"Remote item {itemId} not found");
        }

        return ParseItem(items[0]);
    }

    /// <summary>
    /// Opens the original file stream of a remote item. Requires download permission on the remote user.
    /// </summary>
    public async Task<RemoteDownload> OpenDownloadAsync(RemoteServer server, string itemId, CancellationToken cancellationToken)
    {
        try
        {
            return await OpenDownloadOnceAsync(server, itemId, cancellationToken).ConfigureAwait(false);
        }
        catch (UnauthorizedAccessException)
        {
            await ReauthenticateAsync(server, cancellationToken).ConfigureAwait(false);
            return await OpenDownloadOnceAsync(server, itemId, cancellationToken).ConfigureAwait(false);
        }
    }

    private async Task<RemoteDownload> OpenDownloadOnceAsync(RemoteServer server, string itemId, CancellationToken cancellationToken)
    {
        var client = await CreateSessionClientAsync(server, cancellationToken).ConfigureAwait(false);
        client.Timeout = Timeout.InfiniteTimeSpan;
        HttpResponseMessage response;
        try
        {
            response = await client.GetAsync(
                $"Items/{itemId}/Download",
                HttpCompletionOption.ResponseHeadersRead,
                cancellationToken).ConfigureAwait(false);
        }
        catch
        {
            client.Dispose();
            throw;
        }

        if (!response.IsSuccessStatusCode)
        {
            var status = $"{(int)response.StatusCode} {response.ReasonPhrase}";
            var unauthorized = response.StatusCode == System.Net.HttpStatusCode.Unauthorized;
            response.Dispose();
            client.Dispose();
            if (unauthorized)
            {
                throw new UnauthorizedAccessException(status);
            }

            throw new InvalidOperationException(
                $"Remote download failed: {status}. Make sure the remote user is allowed to download media.");
        }

        return new RemoteDownload(client, response);
    }

    private static MediaEntry ParseItem(JsonElement item)
    {
        var entry = new MediaEntry
        {
            Id = GetString(item, "Id") ?? string.Empty,
            Type = GetString(item, "Type") ?? string.Empty,
            Name = GetString(item, "Name") ?? string.Empty,
            Year = GetInt(item, "ProductionYear"),
            Album = GetString(item, "Album"),
            AlbumArtist = GetString(item, "AlbumArtist"),
            AlbumId = GetString(item, "AlbumId"),
            TrackNumber = GetInt(item, "IndexNumber"),
            DiscNumber = GetInt(item, "ParentIndexNumber"),
            Path = GetString(item, "Path"),
            Container = GetString(item, "Container"),
            RunTimeTicks = GetLong(item, "RunTimeTicks")
        };

        if (item.TryGetProperty("Artists", out var artists) && artists.ValueKind == JsonValueKind.Array
            && artists.GetArrayLength() > 0)
        {
            entry.Artist = artists[0].GetString();
        }

        if (item.TryGetProperty("AlbumArtists", out var albumArtists) && albumArtists.ValueKind == JsonValueKind.Array
            && albumArtists.GetArrayLength() > 0 && albumArtists[0].ValueKind == JsonValueKind.Object)
        {
            entry.AlbumArtistId = GetString(albumArtists[0], "Id");
        }

        entry.ProviderIds = ReadProviderIds(item);

        if (entry.Type == "Episode")
        {
            entry.SeriesName = GetString(item, "SeriesName");
            entry.SeriesId = GetString(item, "SeriesId");
            entry.SeasonId = GetString(item, "SeasonId");
            entry.SeasonNumber = entry.DiscNumber;
            entry.EpisodeNumber = entry.TrackNumber;
            entry.EpisodeNumberEnd = GetInt(item, "IndexNumberEnd");
        }

        if (item.TryGetProperty("MediaSources", out var sources) && sources.ValueKind == JsonValueKind.Array
            && sources.GetArrayLength() > 0)
        {
            var source = sources[0];
            entry.Size = GetLong(source, "Size");
            entry.Bitrate = GetInt(source, "Bitrate");
            entry.Container ??= GetString(source, "Container");
            entry.Path ??= GetString(source, "Path");

            if (source.TryGetProperty("MediaStreams", out var streams) && streams.ValueKind == JsonValueKind.Array)
            {
                foreach (var stream in streams.EnumerateArray())
                {
                    var type = GetString(stream, "Type");
                    if (type == "Video" && entry.VideoCodec is null)
                    {
                        entry.VideoCodec = GetString(stream, "Codec");
                        entry.Width = GetInt(stream, "Width");
                        entry.Height = GetInt(stream, "Height");
                    }
                    else if (type == "Audio" && entry.AudioCodec is null)
                    {
                        entry.AudioCodec = GetString(stream, "Codec");
                    }
                }
            }
        }

        if (!string.IsNullOrEmpty(entry.Path))
        {
            // Remote path may come from a Windows or Linux host.
            entry.FileName = entry.Path.Replace('\\', '/').Split('/').LastOrDefault();
        }

        return entry;
    }

    /// <summary>
    /// Client with the session token of the credential, logging in first if there is no session yet.
    /// </summary>
    private async Task<HttpClient> CreateSessionClientAsync(RemoteServer server, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(server.AccessToken))
        {
            await ReauthenticateAsync(server, cancellationToken).ConfigureAwait(false);
        }

        return CreateClient(server.Url, server.AccessToken);
    }

    private HttpClient CreateClient(string baseUrl, string? token)
    {
        var client = _httpClientFactory.CreateClient();
        client.BaseAddress = new Uri(baseUrl);
        client.Timeout = TimeSpan.FromMinutes(5);

        var auth = $"MediaBrowser Client=\"{ClientName}\", Device=\"Jellyfin Server\", " +
                   $"DeviceId=\"{Config.DeviceId}\", Version=\"{Plugin.Instance?.Version}\"";
        if (!string.IsNullOrEmpty(token))
        {
            auth += $", Token=\"{token}\"";
        }

        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", auth);
        client.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return client;
    }

    /// <summary>
    /// Logs in again with the stored credentials and saves the new session.
    /// </summary>
    private async Task ReauthenticateAsync(RemoteServer server, CancellationToken cancellationToken)
    {
        await _authLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            _logger.LogInformation("Logging in to {Url} as {User}", server.Url, server.Username);
            await LoginAsync(server, cancellationToken).ConfigureAwait(false);
            Plugin.Instance?.SaveConfiguration();
        }
        finally
        {
            _authLock.Release();
        }
    }

    private Task<JsonDocument> GetJsonWithReauthAsync(RemoteServer server, string url, CancellationToken cancellationToken) =>
        GetJsonWithReauthAsync(server, () => url, cancellationToken);

    /// <summary>
    /// GET request with automatic re-login on 401. The url is built lazily because it may contain
    /// the remote user id, which can change after logging in.
    /// </summary>
    private async Task<JsonDocument> GetJsonWithReauthAsync(RemoteServer server, Func<string> url, CancellationToken cancellationToken)
    {
        using (var client = await CreateSessionClientAsync(server, cancellationToken).ConfigureAwait(false))
        using (var response = await client.GetAsync(url(), cancellationToken).ConfigureAwait(false))
        {
            if (response.StatusCode != System.Net.HttpStatusCode.Unauthorized)
            {
                EnsureSuccess(response, url());
                return await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
            }
        }

        await ReauthenticateAsync(server, cancellationToken).ConfigureAwait(false);
        using var retryClient = CreateClient(server.Url, server.AccessToken);
        return await GetJsonAsync(retryClient, url(), cancellationToken).ConfigureAwait(false);
    }

    private static void EnsureSuccess(HttpResponseMessage response, string url)
    {
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Remote request '{url.Split('?')[0]}' failed: {(int)response.StatusCode} {response.ReasonPhrase}");
        }
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string url, CancellationToken cancellationToken)
    {
        using var response = await client.GetAsync(url, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException(
                $"Remote request '{url.Split('?')[0]}' failed: {(int)response.StatusCode} {response.ReasonPhrase}");
        }

        return await ReadJsonAsync(response, cancellationToken).ConfigureAwait(false);
    }

    private static async Task<JsonDocument> ReadJsonAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        await using (stream.ConfigureAwait(false))
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    public static string NormalizeUrl(string url)
    {
        url = url.Trim();
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            url = "http://" + url;
        }

        return url.TrimEnd('/') + "/";
    }

    private static string? GetString(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static int? GetInt(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var i) ? i : null;

    private static long? GetLong(JsonElement e, string name) =>
        e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt64(out var i) ? i : null;
}

/// <summary>
/// Keeps the HTTP client alive while the response body is being streamed.
/// </summary>
public sealed class RemoteDownload : IDisposable
{
    private readonly HttpClient _client;

    public RemoteDownload(HttpClient client, HttpResponseMessage response)
    {
        _client = client;
        Response = response;
    }

    public HttpResponseMessage Response { get; }

    public void Dispose()
    {
        Response.Dispose();
        _client.Dispose();
    }
}
