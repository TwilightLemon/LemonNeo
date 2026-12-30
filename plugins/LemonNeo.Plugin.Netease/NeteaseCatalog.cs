using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    public IReadOnlyCollection<string> SearchNamespaces { get; } = [MusicIdNamespaces.NeteaseMusic];

    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        // The legacy song search generally returns album.picId without a usable URL.
        // Cloud search includes al.picUrl and avoids an extra detail request in the common case.
        IReadOnlyList<Track> tracks;
        try
        {
            tracks = await SearchCatalogAsync(request, 1, "songs", TryMapTrack, cancellationToken, "cloudsearch/pc");
        }
        catch (Exception e) when (e is ProviderException or HttpRequestException)
        {
            _logger?.LogDebug(e, "Cloud search unavailable, using song search.");
            tracks = await SearchCatalogAsync(request, 1, "songs", TryMapTrack, cancellationToken);
        }

        var missing = tracks.Where(t => t.ArtworkUri is null).Select(t => t.Id.RemoteId).Distinct().ToArray();
        if (missing.Length == 0) return new(ProviderId, tracks);
        try
        {
            var ids = "[" + string.Join(",", missing.Select(id => $"{{\"id\":{id}}}")) + "]";
            using var details = await RequestJsonAsync($"api/v3/song/detail?c={Uri.EscapeDataString(ids)}",
                "", cancellationToken);
            EnsureApiSuccess(details.RootElement);
            var covers = GetItems(details.RootElement, "songs").Select(TryMapTrack).OfType<Track>()
                .Where(t => t.ArtworkUri is not null).DistinctBy(t => t.Id).ToDictionary(t => t.Id, t => t.ArtworkUri);
            tracks = tracks.Select(t => t.ArtworkUri is null && covers.TryGetValue(t.Id, out var cover)
                ? t with { ArtworkUri = cover } : t).ToArray();
        }
        catch (Exception e) when (!cancellationToken.IsCancellationRequested &&
                                  e is ProviderException or HttpRequestException or OperationCanceledException)
        {
            _logger?.LogDebug(e, "Could not complete missing song artwork.");
        }
        return new(ProviderId, tracks);
    }

    public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        SearchCatalogAsync(request, 10, "albums", TryMapAlbum, cancellationToken);

    public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        SearchCatalogAsync(request, 100, "artists", TryMapArtist, cancellationToken);

    public async Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default)
    {
        if (albumId.Length == 0 || !albumId.All(char.IsAsciiDigit)) return null;
        using var document = await RequestJsonAsync($"api/v1/album/{albumId}", "", cancellationToken);
        var root = document.RootElement;
        if (ReadInt32(root, "code") == 404) return null;
        EnsureApiSuccess(root);
        if (!root.TryGetProperty("album", out var value) || TryMapAlbum(value) is not { } album) return null;
        var songs = GetItems(root, "songs").Concat(GetItems(value, "songs"));
        var tracks = songs.Select(TryMapTrack).OfType<Track>().DistinctBy(track => track.Id).Select(track => track with
        {
            Album = new AlbumRef { Id = album.Id, Title = album.Title },
            ArtworkUri = track.ArtworkUri ?? album.ArtworkUri
        }).ToArray();
        return new AlbumDetail(album, tracks, ReadString(value, "description"));
    }

    public async Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default)
    {
        if (artistId.Length == 0 || !artistId.All(char.IsAsciiDigit)) return null;
        using var document = await RequestJsonAsync($"api/artist/{artistId}", "", cancellationToken);
        var root = document.RootElement;
        if (ReadInt32(root, "code") == 404) return null;
        EnsureApiSuccess(root);
        if (!root.TryGetProperty("artist", out var value) || TryMapArtist(value) is not { } artist ||
            artist.Id.RemoteId != artistId) return null;
        var bio = ReadString(value, "briefDesc");
        if (string.IsNullOrWhiteSpace(bio))
        {
            try
            {
                using var details = await RequestJsonAsync($"api/artist/introduction?id={artistId}", "", cancellationToken);
                if (details.RootElement.ValueKind == JsonValueKind.Object) bio = ReadString(details.RootElement, "briefDesc");
            }
            catch (Exception e) when (!cancellationToken.IsCancellationRequested &&
                e is ProviderException or HttpRequestException or OperationCanceledException or JsonException)
            {
                _logger?.LogDebug(e, "Artist introduction unavailable.");
            }
        }
        return artist with { Biography = bio };
    }

    public async Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (artistId.Length == 0 || !artistId.All(char.IsAsciiDigit)) return new([], false);
        const int size = 100;
        var offset = (page - 1L) * size;
        using var document = await RequestJsonAsync($"api/artist/albums/{artistId}?offset={offset}&limit={size}",
            "", cancellationToken);
        var root = document.RootElement;
        EnsureApiSuccess(root);
        if (!root.TryGetProperty("hotAlbums", out var rows) || rows.ValueKind != JsonValueKind.Array)
            throw new ProviderException("Missing Netease artist albums.");
        var albums = rows.EnumerateArray().Select(TryMapAlbum).OfType<Album>().ToArray();
        var total = root.TryGetProperty("artist", out var artist) && artist.ValueKind == JsonValueKind.Object
            ? ReadInt32(artist, "albumSize") : null;
        var more = root.TryGetProperty("more", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? flag.GetBoolean() : total is { } n ? offset + size < n : rows.GetArrayLength() == size;
        if (albums.Length == 0 && (rows.GetArrayLength() > 0 || more))
            throw new ProviderException("No readable Netease artist albums.");
        return new(albums, more, total);
    }

    public ArtistAlbumPage ArrangeAlbums(ArtistAlbumPage loaded, ArtistSort sort, IReadOnlyList<Track> popularTracks)
    {
        // hotAlbums is chronological even when "order=hot" is requested. Keep release order for ties.
        if (sort == ArtistSort.Latest) return loaded;
        var scores = popularTracks.Select(t => t.Album?.Id).OfType<MusicItemId>().CountBy(id => id).ToDictionary();
        var ranked = loaded.Albums.Any(album => scores.ContainsKey(album.Id));
        var chinese = System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "zh";
        return loaded with
        {
            Albums = loaded.Albums.OrderByDescending(album => scores.GetValueOrDefault(album.Id)).ToArray(),
            SortDescription = ranked
                ? chinese ? "已加载的专辑按入选热门歌曲的数量排序" : "Loaded albums ranked by the number of top tracks"
                : chinese ? "暂无热门歌曲与这些专辑匹配，按发行时间展示" : "No top tracks matched these albums. Showing newest first."
        };
    }

    public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, CancellationToken cancellationToken = default)
        => GetArtistTracksAsync(artistId, page, ArtistSort.Popular, cancellationToken);

    public async Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (artistId.Length == 0 || !artistId.All(char.IsAsciiDigit)) return new([], false);
        const int size = 50;
        var offset = (page - 1L) * size;
        var order = sort == ArtistSort.Latest ? "time" : "hot";
        using var document = await RequestJsonAsync(
            $"api/v1/artist/songs?id={artistId}&offset={offset}&limit={size}&order={order}&work_type=1&private_cloud=true",
            "", cancellationToken);
        var root = document.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new ProviderException("Invalid Netease artist response.");
        EnsureApiSuccess(root);
        var total = ReadInt32(root, "total");
        var more = root.TryGetProperty("more", out var flag) && flag.ValueKind is JsonValueKind.True or JsonValueKind.False
            ? flag.GetBoolean() : (bool?)null;
        if (!root.TryGetProperty("songs", out var rows) || rows.ValueKind != JsonValueKind.Array)
        {
            if (total == 0 && more != true) return new([], false) { TotalCount = 0 };
            throw new ProviderException("Missing Netease artist tracks.");
        }
        var tracks = rows.EnumerateArray().Where(row => row.ValueKind == JsonValueKind.Object)
            .Select(TryMapTrack).OfType<Track>().ToArray();
        var count = rows.GetArrayLength();
        if (tracks.Length == 0 && (count > 0 || more == true || total > offset))
            throw new ProviderException("No readable Netease artist tracks.");
        return new(tracks, more ?? (total is { } n ? offset + size < n : count == size)) { TotalCount = total };
    }

    private async Task<IReadOnlyList<T>> SearchCatalogAsync<T>(SearchRequest request, int type, string resultKey,
        Func<JsonElement, T?> map, CancellationToken cancellationToken, string endpoint = "search/get") where T : class
    {
        if (request.SourceNamespace is { } source &&
            !source.Equals(MusicIdNamespaces.NeteaseMusic, StringComparison.OrdinalIgnoreCase)) return [];
        var keyword = Uri.EscapeDataString(request.Keyword);
        var limit = Math.Clamp(request.Limit, 1, 100);
        var offset = (request.Page - 1L) * limit;
        using var document = await RequestJsonAsync($"api/{endpoint}?s={keyword}&type={type}&limit={limit}&offset={offset}", "", cancellationToken);
        EnsureApiSuccess(document.RootElement);
        return document.RootElement.TryGetProperty("result", out var result)
            ? GetItems(result, resultKey).Select(map).OfType<T>().ToArray() : [];
    }

    private static IEnumerable<JsonElement> GetItems(JsonElement value, string property) =>
        value.ValueKind == JsonValueKind.Object && value.TryGetProperty(property, out var array) &&
        array.ValueKind == JsonValueKind.Array ? array.EnumerateArray() : [];

    private static MusicItemId? ReadMusicId(JsonElement value) =>
        TryReadId(value, "id", out var id) && id != "0" ? new MusicItemId(ProviderId, id) : null;

    private static IReadOnlyList<ArtistRef> MapArtists(JsonElement value) =>
        GetItems(value, "ar").Concat(GetItems(value, "artists"))
            .Where(artist => artist.ValueKind == JsonValueKind.Object && ReadString(artist, "name") is { Length: > 0 })
            .Select(artist => new ArtistRef { Name = ReadString(artist, "name")!, Id = ReadMusicId(artist) })
            .ToArray();

    private static Album? TryMapAlbum(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && ReadMusicId(value) is { } id &&
        ReadString(value, "name") is { Length: > 0 } title
            ? new Album { Id = id, Title = title, Artists = MapArtists(value), ArtworkUri = TryCreateAvatarUri(ReadString(value, "picUrl")),
                ReleaseDate = ReadInt64(value, "publishTime") is > 0 and < 253402272000000 and var time
                    ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime.AddHours(8)) : null }
            : null;

    private static Artist? TryMapArtist(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && ReadMusicId(value) is { } id &&
        ReadString(value, "name") is { Length: > 0 } name
            ? new Artist { Id = id, Name = name, ArtworkUri = TryCreateAvatarUri(ReadString(value, "picUrl") ?? ReadString(value, "img1v1Url")) }
            : null;
}
