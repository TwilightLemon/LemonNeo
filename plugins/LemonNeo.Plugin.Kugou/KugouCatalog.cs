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

    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        new(ProviderId, await SearchCatalogAsync(request, "song", KugouTrackMapper.Track, cancellationToken));

    public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        SearchCatalogAsync(request, "album", KugouTrackMapper.Album, cancellationToken);

    public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        SearchCatalogAsync(request, "author", KugouTrackMapper.Artist, cancellationToken);

    private async Task<IReadOnlyList<T>> SearchCatalogAsync<T>(SearchRequest request, string kind,
        Func<JsonElement, T?> map, CancellationToken cancellationToken) where T : class
    {
        if (request.SourceNamespace is { } source && !source.Equals(ProviderId, StringComparison.OrdinalIgnoreCase) ||
            request.Limit <= 0 || string.IsNullOrWhiteSpace(request.Keyword)) return [];
        var limit = Math.Min(request.Limit, 100);
        var query = new Dictionary<string, string>
        {
            ["keyword"] = request.Keyword.Trim(), ["page"] = "1", ["pagesize"] = limit.ToString(CultureInfo.InvariantCulture),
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
        var path = kind == "song" ? "v2/search/song" : $"v1/search/{kind}";
        var root = _session is null
            ? await Api.RequestAsync(path, cancellationToken, "complexsearch.kugou.com", query)
            : await WithSessionAsync((session, ct) =>
                Api.RequestAsync(path, ct, "complexsearch.kugou.com", query, session: session), cancellationToken);
        return root.Field("data").Field("lists").Items().Select(map).OfType<T>().Take(limit).ToArray();
    }

    public async Task<Track?> GetTrackAsync(string trackId, CancellationToken cancellationToken = default)
    {
        if (!KugouTrackMapper.ValidId(trackId) && !KugouTrackMapper.ValidHash(trackId)) return null;
        var tracks = await GetDetailsAsync([trackId], cancellationToken);
        return tracks.GetValueOrDefault(trackId);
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
        return artist?.Id.RemoteId == artistId ? artist : null;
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
        var tracks = new List<Track>();
        var offset = 0;
        for (var page = 1; ; page++)
        {
            var root = await Api.RequestAsync("v1/album_audio/lite", cancellationToken, CatalogRouter,
                body: new { album_id = albumId, is_buy = "", page, pagesize = pageSize }, tid: "255");
            var data = root.Field("data");
            var songs = data.Field("songs");
            if (songs.ValueKind != JsonValueKind.Array) throw new ProviderException("Invalid Kugou album track list.");
            foreach (var track in songs.Items().Select(KugouTrackMapper.Track).OfType<Track>())
                tracks.Add(track with
                {
                    Album = new AlbumRef { Id = album.Id, Title = album.Title },
                    ArtworkUri = track.ArtworkUri ?? album.ArtworkUri
                });
            offset += songs.GetArrayLength();
            if (songs.GetArrayLength() == 0 || offset >= (data.Number("total") ?? root.Number("total") ?? offset)) break;
        }
        return new AlbumDetail(album, tracks, item.Text("intro"));
    }
}
