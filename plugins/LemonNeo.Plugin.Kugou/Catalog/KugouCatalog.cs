using System.Globalization;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin
{
    private const string CatalogRouter = "openapi.kugou.com";
    public IReadOnlyCollection<string> SearchNamespaces { get; } = [ProviderId];

    public bool HasMoreSearchResults(SearchKind kind, SearchRequest request, int returnedCount)
    {
        if (kind == SearchKind.Playlist)
        {
            var key = request.Keyword.Trim();
            if (IsPublicId(key.StartsWith("public:", StringComparison.Ordinal) ? key["public:".Length..] : key))
                return false;
        }
        return returnedCount >= request.Limit;
    }

    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
    {
        var rows = await SearchRowsAsync(request, "song", cancellationToken);
        var tracks = await MapTracksAsync(rows, cancellationToken, enrichArtwork: true);
        return new SearchResult(ProviderId, ValidateResults(rows, tracks));
    }

    public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        SearchCatalogAsync(request, "album", KugouTrackMapper.Album, cancellationToken);

    public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        SearchCatalogAsync(request, "author", KugouTrackMapper.Artist, cancellationToken);

    public async Task<IReadOnlyList<RemotePlaylistSummary>> SearchPlaylistsAsync(SearchRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!CanSearch(request)) return [];
        var key = request.Keyword.Trim();
        if (key.StartsWith("public:", StringComparison.Ordinal)) key = key["public:".Length..];
        if (IsPublicId(key))
        {
            var root = await ReadPublicPageAsync(key, 0, 1, cancellationToken);
            var info = root.Field("data").Field("list_info");
            return PublicSummary(info) is { } summary && summary.Id == $"public:{key}" ? [summary] : [];
        }
        return await SearchCatalogAsync(request, "special", PublicSummary, cancellationToken);
    }

    private static bool CanSearch(SearchRequest request) =>
        (request.SourceNamespace is null || request.SourceNamespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase))
        && request.Limit > 0 && !string.IsNullOrWhiteSpace(request.Keyword);

    private static IReadOnlyList<T> ValidateResults<T>(IReadOnlyList<JsonElement> rows, IReadOnlyList<T> results)
    {
        if (rows.Count > 0 && results.Count == 0)
            throw new ProviderException("No readable items in the Kugou search response.");
        return results;
    }

    private async Task<IReadOnlyList<T>> SearchCatalogAsync<T>(SearchRequest request, string kind,
        Func<JsonElement, T?> map, CancellationToken cancellationToken) where T : class
    {
        var rows = await SearchRowsAsync(request, kind, cancellationToken);
        return ValidateResults(rows, rows.Select(map).OfType<T>().ToArray());
    }

    private async Task<JsonElement[]> SearchRowsAsync(SearchRequest request, string kind, CancellationToken cancellationToken)
    {
        if (!CanSearch(request)) return [];
        var limit = Math.Min(request.Limit, 100);
        var query = new Dictionary<string, string>
        {
            ["keyword"] = request.Keyword.Trim(), ["page"] = request.Page.ToString(CultureInfo.InvariantCulture),
            ["pagesize"] = limit.ToString(CultureInfo.InvariantCulture),
            ["platform"] = "AndroidFilter", ["iscorrection"] = "1"
        };
        if (kind == "song")
        {
            query["clientver"] = "201";
            query["privilegefilter"] = "0";
            query["area_code"] = "1";
            query["dopicfull"] = "1";
        }
        else if (kind == "album")
        {
            query["category"] = "1";
            query["sorttype"] = "0";
            query["searchsong"] = "0";
        }
        else
        {
            query["albumhide"] = "0";
            query["nocollect"] = "0";
        }
        var path = kind == "song" ? "v2/search/song" : $"v1/search/{kind}";
        // Public catalogue lookups must not depend on an expiring account session.
        var root = await Api.RequestAsync(path, cancellationToken, "complexsearch.kugou.com", query, retryPublicSearch: true);
        var data = root.Field("data");
        var items = data.Field("lists", "info");
        if (items.ValueKind != JsonValueKind.Array)
        {
            if (data.Number("total") == 0) return [];
            throw new ProviderException("Missing Kugou search results.");
        }
        return items.Items().Take(limit).ToArray();
    }

    private static readonly MusicIdScheme SongIdScheme = new(ProviderId, "song-id");
    private static readonly MusicIdScheme AudioHashScheme = new(ProviderId, "audio-hash");
    public IReadOnlyList<MusicIdScheme> AcceptedTrackIdSchemes { get; } = [SongIdScheme, AudioHashScheme];

    public string? GetTrackLookupId(ExternalMusicId id)
    {
        if (SongIdScheme.Accepts(id) && KugouTrackMapper.ValidId(id.Value)) return id.Value;
        return AudioHashScheme.Accepts(id) && KugouTrackMapper.ValidHash(id.Value) ? id.Value.ToLowerInvariant() : null;
    }

    public async Task<Track?> GetTrackAsync(string trackId, CancellationToken cancellationToken = default)
    {
        if (!KugouTrackMapper.ValidId(trackId) && !KugouTrackMapper.ValidHash(trackId)) return null;
        var tracks = await GetDetailsAsync([trackId], cancellationToken);
        // Hash keys are case-insensitive on this platform. Echo the verified native key to the host.
        if (!tracks.TryGetValue(trackId, out var track)) return null;
        return track.Id.RemoteId == trackId ? track : track with { Id = new(ProviderId, trackId) };
    }

    private async Task<Dictionary<string, Track>> GetDetailsAsync(IEnumerable<string> identifiers, CancellationToken token)
    {
        var result = new Dictionary<string, Track>(StringComparer.OrdinalIgnoreCase);
        foreach (var group in identifiers.Distinct(StringComparer.OrdinalIgnoreCase).GroupBy(KugouTrackMapper.ValidHash))
        foreach (var batch in group.Chunk(50))
        {
            JsonElement root;
            if (group.Key)
            {
                var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
                root = await Api.RequestAsync("v1/audio/audio", token, "kmr.service.kugou.com", body: new
                {
                    appid = KugouRequestSigner.AppId, clienttime = time, clientver = KugouRequestSigner.ClientVersion,
                    data = batch.Select(hash => new { hash, audio_id = 0 }), dfid = "-",
                    key = KugouRequestSigner.MetadataKey(time), mid = Api.Mid
                });
            }
            else
            {
                root = await Api.RequestAsync("kmr/v2/audio", token, CatalogRouter, body: new
                {
                    data = batch.Select(id => new { entity_id = long.Parse(id, CultureInfo.InvariantCulture) }),
                    fields = "album_info,base,authors.base,audio_info"
                }, tid: "238");
            }

            foreach (var item in root.Field("data").Items())
            {
                if (KugouTrackMapper.Track(item) is not { } track) continue;
                var key = group.Key ? KugouTrackMapper.Hash(item) : KugouTrackMapper.SongId(item);
                if (key is null || !batch.Contains(key, StringComparer.OrdinalIgnoreCase)) continue;
                result[key] = track with { Id = new MusicItemId(ProviderId, key) };
            }
        }
        return result;
    }

    public async Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default)
    {
        if (!KugouTrackMapper.ValidId(artistId)) return null;
        var response = await Api.RequestAsync("kmr/v3/author", cancellationToken, CatalogRouter,
            body: new { author_id = artistId }, tid: "36");
        var artist = KugouTrackMapper.Artist(response.Field("data"));
        return artist?.Id.RemoteId == artistId
            ? artist with { Biography = response.Field("data").Text("intro", "long_intro") } : null;
    }

    public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, CancellationToken cancellationToken = default)
        => GetArtistTracksAsync(artistId, page, ArtistSort.Popular, cancellationToken);

    public async Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!KugouTrackMapper.ValidId(artistId)) return new([], false);
        const int pageSize = 50;
        var root = await Api.RequestAsync("openapi/kmr/v2/audio_group/author", cancellationToken, query: new()
        {
            ["author_id"] = artistId, ["area_code"] = "all", ["sort"] = sort == ArtistSort.Latest ? "2" : "1",
            ["page"] = page.ToString(CultureInfo.InvariantCulture),
            ["pagesize"] = pageSize.ToString(CultureInfo.InvariantCulture),
            ["replace_api_version"] = "1", ["mvdata_need"] = "1", ["show_audio_honor"] = "1",
            ["show_audio_tag"] = "1", ["replace_need"] = "1"
        }, tid: "36");
        var data = root.Field("data");
        var total = data.Number("total");
        var songs = data.Field("songs");
        if (songs.ValueKind != JsonValueKind.Array)
        {
            if (total == 0) return new([], false) { TotalCount = 0 };
            throw new ProviderException("Missing Kugou artist tracks.");
        }
        var rows = songs.Items().ToArray();
        if (rows.Length == 0 && page == 1 && total > 0)
            throw new ProviderException("Empty Kugou artist page with a nonzero track count.");
        var tracks = await MapTracksAsync(rows, cancellationToken, enrichArtwork: true);
        var more = rows.Length > 0 && (total is { } count ? (long)page * pageSize < count : rows.Length == pageSize);
        return new ArtistTrackPage(ValidateResults(rows, tracks), more) { TotalCount = total };
    }

    public async Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!KugouTrackMapper.ValidId(artistId)) return new([], false);
        const int size = 30;
        var root = await Api.RequestAsync("kmr/v1/author/albums", cancellationToken, CatalogRouter, body: new
        {
            author_id = artistId, page, pagesize = size, sort = sort == ArtistSort.Latest ? 1 : 3,
            category = 1, area_code = "all"
        }, tid: "36");
        var total = root.Number("total");
        var data = root.Field("data");
        if (data.ValueKind != JsonValueKind.Array && total != 0)
            throw new ProviderException("Missing Kugou artist albums.");
        var rows = data.Items().ToArray();
        var albums = rows.Select(KugouTrackMapper.Album).OfType<Album>().ToArray();
        return new(ValidateResults(rows, albums), rows.Length > 0 &&
            (total is { } n ? (long)page * size < n : rows.Length == size), total);
    }

    public async Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default)
    {
        if (!KugouTrackMapper.ValidId(albumId)) return null;
        var response = await Api.RequestAsync("kmr/v2/albums", cancellationToken, CatalogRouter, body: new
        {
            data = new[] { new { album_id = albumId } }, is_buy = 0,
            fields = "album_id,album_name,sizable_cover,intro,authors,author_name"
        }, tid: "255");
        var item = response.Field("data").Items().FirstOrDefault(value => value.Text("album_id") == albumId);
        if (KugouTrackMapper.Album(item) is not { } album) return null;

        const int pageSize = 30;
        var rows = new List<JsonElement>();
        JsonElement previous = default;
        int? total = null;
        for (var page = 1; ; page++)
        {
            var root = await Api.RequestAsync("v1/album_audio/lite", cancellationToken, CatalogRouter,
                body: new { album_id = albumId, is_buy = "", page, pagesize = pageSize }, tid: "255");
            var data = root.Field("data");
            var songs = data.Field("songs");
            if (songs.ValueKind != JsonValueKind.Array) throw new ProviderException("Invalid Kugou album track list.");
            var reported = data.Number("total") ?? root.Number("total");
            if (reported is not null && total is not null && reported != total ||
                page > 1 && JsonElement.DeepEquals(previous, songs))
                throw new ProviderException("Kugou album changed or repeated a page.");
            total ??= reported;
            previous = songs;
            rows.AddRange(songs.Items());
            if (songs.GetArrayLength() == 0 || rows.Count >= total ||
                total is null && songs.GetArrayLength() < pageSize) break;
        }
        var mapped = await MapTracksAsync(rows, cancellationToken);
        if (mapped.Count != rows.Count || total is not null && total != rows.Count)
            throw new ProviderException("Incomplete Kugou album track list.");
        var tracks = mapped.Select(track => track with
        {
            Album = new AlbumRef { Id = album.Id, Title = album.Title },
            ArtworkUri = track.ArtworkUri ?? album.ArtworkUri
        }).ToArray();
        return new AlbumDetail(album, tracks, item.Text("intro"));
    }
}
