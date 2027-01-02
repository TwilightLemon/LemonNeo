using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;
using static LemonNeo.Plugin.QqMusic.QqMusicTrackMapper;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    public IReadOnlyCollection<string> SearchNamespaces { get; } = [MusicIdNamespaces.QQMusic];

    public IReadOnlyList<MusicIdScheme> AcceptedTrackIdSchemes { get; } =
        [new(ProviderId, "song-mid"), new(ProviderId, "song-id")];

    public string? GetTrackLookupId(ExternalMusicId id) =>
        TrackIdScheme(id.Value)?.Accepts(id) == true ? id.Value : null;

    public async Task<Track?> GetTrackAsync(string trackId, CancellationToken cancellationToken = default) =>
        await Required(_api).GetTrackAsync(await EnsureSessionAsync(cancellationToken), trackId, cancellationToken);

    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        new(ProviderId, await Required(_api).SearchTracksAsync(request, cancellationToken,
            await EnsureSessionAsync(cancellationToken)));

    public async Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        await Required(_api).SearchAlbumsAsync(request, await EnsureSessionAsync(cancellationToken), cancellationToken);

    public async Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        await Required(_api).SearchArtistsAsync(request, await EnsureSessionAsync(cancellationToken), cancellationToken);

    public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
        Required(_api).GetAlbumDetailAsync(albumId, cancellationToken);

    public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
        Required(_api).GetArtistAsync(artistId, cancellationToken);

    public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page,
        CancellationToken cancellationToken = default) =>
        GetArtistTracksAsync(artistId, page, ArtistSort.Popular, cancellationToken);

    public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, ArtistSort sort, CancellationToken cancellationToken) =>
        Required(_api).GetArtistTracksAsync(artistId, page, cancellationToken, sort);

    public Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort, CancellationToken cancellationToken = default) =>
        Required(_api).GetArtistAlbumsAsync(artistId, page, sort, cancellationToken);
}

internal sealed partial class QqMusicApiClient
{
    public async Task<IReadOnlyList<Track>> SearchTracksAsync(SearchRequest request, CancellationToken ct,
        QqMusicCredentials? session = null)
    {
        if (!MatchesNamespace(request)) return [];
        if (session is not null)
        {
            var songs = (await SearchCatalogAsync(request, 0, "song", session, ct))
                .Select(TryMapTrack).OfType<Track>().ToArray();
            if (songs.Length > 0 || request.Page > 1) return songs;
        }
        var result = await CallAsync("music.adaptor.SearchAdaptor", "do_search_v2", new
        {
            query = request.Keyword,
            search_type = 0,
            num_per_page = Math.Clamp(request.Limit, 1, 60),
            page_num = request.Page,
            grp = false,
            highlight = false
        }, ct);
        return SearchItems(result, "item_song", "items").Select(TryMapTrack).OfType<Track>().ToArray();
    }

    public async Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, QqMusicCredentials? session, CancellationToken ct)
    {
        if (!MatchesNamespace(request)) return [];
        var albums = (await SearchCatalogAsync(request, 2, "album", session, ct))
            .Select(TryMapAlbum).OfType<Album>().ToArray();
        if (albums.Length > 0 || request.Page > 1) return albums;
        return (await SearchTracksAsync(request, ct))
            .Where(track => track.Album is { Id: not null } album &&
                            album.Title.Contains(request.Keyword, StringComparison.OrdinalIgnoreCase))
            .Select(track => new Album { Id = track.Album!.Id!.Value, Title = track.Album.Title,
                ArtworkUri = track.ArtworkUri, Artists = track.Artists })
            .DistinctBy(album => album.Id).ToArray();
    }

    public async Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, QqMusicCredentials? session, CancellationToken ct)
    {
        if (!MatchesNamespace(request)) return [];
        var artists = (await SearchCatalogAsync(request, 1, "singer", session, ct))
            .Select(TryMapArtist).OfType<Artist>().ToArray();
        if (artists.Length > 0 || request.Page > 1) return artists;
        return (await SearchTracksAsync(request, ct)).SelectMany(track => track.Artists)
            .Where(artist => artist.Id is not null && artist.Name.Contains(request.Keyword, StringComparison.OrdinalIgnoreCase))
            .Select(artist => new Artist { Id = artist.Id!.Value, Name = artist.Name,
                ArtworkUri = SingerArtwork(artist.Id.Value.RemoteId) })
            .DistinctBy(artist => artist.Id).ToArray();
    }

    private async Task<IEnumerable<JsonElement>> SearchCatalogAsync(SearchRequest request, int type, string resultKey,
        QqMusicCredentials? session, CancellationToken ct)
    {
        const string module = "music.search.SearchCgiService";
        var result = await CallAsync(module, "DoSearchForQQMusicDesktop", new
        {
            query = request.Keyword,
            search_type = type,
            num_per_page = Math.Clamp(request.Limit, 1, 60),
            page_num = request.Page,
            remoteplace = "txt.yqq.center"
        }, ct, session?.Cookie, session?.UserId ?? "0", responseKey: module);
        return SearchItems(result, resultKey, "list");
    }

    private static IEnumerable<JsonElement> SearchItems(JsonElement result, string groupKey, string listKey) =>
        result.ValueKind == JsonValueKind.Object && TryGetObject(result, out var body, "body") &&
        TryGetObject(body, out var group, groupKey) && TryGetArray(group, out var list, listKey)
            ? list.EnumerateArray() : [];

    private static bool MatchesNamespace(SearchRequest request) => request.SourceNamespace is null ||
        request.SourceNamespace.Equals(MusicIdNamespaces.QQMusic, StringComparison.OrdinalIgnoreCase);

    public async Task<AlbumDetail?> GetAlbumDetailAsync(string albumMid, CancellationToken ct)
    {
        if (!IsValidMid(albumMid)) return null;
        var detail = await CallAsync("music.musichallAlbum.AlbumInfoServer", "GetAlbumDetail", new { albumMid }, ct);
        if (detail.ValueKind != JsonValueKind.Object || !TryGetObject(detail, out var info, "basicInfo") ||
            TryMapAlbum(info) is not { } album) return null;
        album = album with { Artists = ReadArtists(detail) };
        var tracks = new List<Track>();
        var seen = new HashSet<MusicItemId>();
        var offset = 0;
        const int pageSize = 100;
        while (true)
        {
            var page = await CallAsync("music.musichallAlbum.AlbumSongList", "GetAlbumSongList",
                new { albumMid, begin = offset, num = pageSize, order = 2 }, ct);
            if (page.ValueKind != JsonValueKind.Object || !TryGetArray(page, out var items, "songList"))
                throw new ProviderException("QQ Music returned no album tracks.");
            var previousCount = tracks.Count;
            foreach (var item in items.EnumerateArray())
                if (TryGetObject(item, out var song, "songInfo") && TryMapTrack(song) is { } track && seen.Add(track.Id))
                    tracks.Add(track);
            var count = items.GetArrayLength();
            offset += count;
            if (ReadInt32(page, "totalNum") is { } total ? offset >= total : count < pageSize) break;
            if (count == 0 || tracks.Count == previousCount)
                throw new ProviderException("QQ Music album pagination made no progress.");
        }
        return new AlbumDetail(album, tracks, ReadString(info, "desc"));
    }

    public async Task<Artist?> GetArtistAsync(string artistId, CancellationToken ct)
    {
        if (!IsValidMid(artistId)) return null;
        var data = await CallAsync("music.musichallSinger.SingerInfoInter", "GetSingerDetail",
            new { singer_mids = new[] { artistId }, pic = 1, group_singer = 0, wiki_singer = 0, ex_singer = 1 }, ct);
        if (data.ValueKind != JsonValueKind.Object || !TryGetArray(data, out var singers, "singer_list")) return null;
        foreach (var singer in singers.EnumerateArray())
            if (TryGetObject(singer, out var info, "basic_info") && TryMapArtist(info) is { } artist &&
                artist.Id.RemoteId == artistId)
                return artist with
                {
                    Biography = TryGetObject(singer, out var extra, "ex_info") ? ReadString(extra, "desc") : null,
                    ArtworkUri = TryGetObject(singer, out var pictures, "pic")
                        ? ParseHttpsUri(ReadString(pictures, "pic")) ?? artist.ArtworkUri : artist.ArtworkUri
                };
        return null;
    }

    public async Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!IsValidMid(artistId)) return new([], false);
        const int size = 30;
        var begin = (page - 1L) * size;
        var data = await CallAsync("music.musichallAlbum.AlbumListServer", "GetAlbumList",
            new { singerMid = artistId, begin, num = size, order = sort == ArtistSort.Latest ? 0 : 1 }, ct);
        if (data.ValueKind != JsonValueKind.Object ||
            ReadString(data, "singerMid") is { Length: > 0 } mid && mid != artistId)
            throw new ProviderException("Invalid QQ Music artist albums.");
        var total = ReadInt32(data, "total");
        if (!TryGetArray(data, out var rows, "albumList"))
        {
            if (total == 0) return new([], false, 0);
            throw new ProviderException("Missing QQ Music artist albums.");
        }
        var albums = rows.EnumerateArray().Select(TryMapAlbum).OfType<Album>().ToArray();
        if (albums.Length == 0 && (rows.GetArrayLength() > 0 || total > begin))
            throw new ProviderException("No readable QQ Music artist albums.");
        return new(albums, total is { } n ? begin + size < n : rows.GetArrayLength() == size, total);
    }

    public async Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, CancellationToken ct,
        ArtistSort sort = ArtistSort.Popular)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        if (!IsValidMid(artistId)) return new([], false);
        const int size = 50;
        var begin = (page - 1L) * size;
        var data = await CallAsync("music.musichallSong.SongListInter", "GetSingerSongList",
            new { singerMid = artistId, begin, num = size, order = sort == ArtistSort.Latest ? 0 : 1 }, ct);
        if (data.ValueKind != JsonValueKind.Object ||
            ReadString(data, "singerMid") is { Length: > 0 } mid && mid != artistId)
            throw new ProviderException("Invalid QQ Music artist response.");
        var total = ReadInt32(data, "totalNum");
        if (!TryGetArray(data, out var rows, "songList"))
        {
            if (total == 0) return new([], false) { TotalCount = 0 };
            throw new ProviderException("Missing QQ Music artist tracks.");
        }
        var tracks = new List<Track>();
        foreach (var row in rows.EnumerateArray())
            if (row.ValueKind == JsonValueKind.Object && TryGetObject(row, out var song, "songInfo") &&
                TryMapTrack(song) is { } track) tracks.Add(track);
        var count = rows.GetArrayLength();
        if (tracks.Count == 0 && (count > 0 || total > begin))
            throw new ProviderException("No readable QQ Music artist tracks.");
        var more = total is { } n ? begin + size < n : count == size;
        return new(tracks, more) { TotalCount = total };
    }
}
