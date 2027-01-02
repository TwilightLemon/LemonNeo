using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    public IReadOnlyCollection<string> SearchNamespaces { get; } = [MusicIdNamespaces.AppleMusic];
    public int SearchPageSize => 25;

    private AppleMusicClient CatalogClient => _session?.Client ?? new AppleMusicClient(_player, null);

    public async Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        new(Id, await CatalogClient.SearchSongsAsync(request, cancellationToken));

    public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        CatalogClient.SearchAlbumsAsync(request, cancellationToken);

    public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
        CatalogClient.SearchArtistsAsync(request, cancellationToken);

    public Task<IReadOnlyList<RemotePlaylistSummary>> SearchPlaylistsAsync(SearchRequest request,
        CancellationToken cancellationToken = default) => CatalogClient.SearchPlaylistsAsync(request, cancellationToken);

    IReadOnlyList<MusicIdScheme> ITrackLookupProvider.AcceptedIdSchemes { get; } =
    [
        new(MusicIdNamespaces.AppleMusic, "catalog-song-id"),
        new(MusicIdNamespaces.AppleMusic, "library-song-id"),
        new(MusicIdNamespaces.AppleMusic, "track-id")
    ];

    public Task<Track?> GetTrackAsync(ExternalMusicId id, CancellationToken cancellationToken = default)
    {
        var trackId = id.Value;
        if (AppleMusicClient.NativeSongId(trackId) is not { } native ||
            !(new MusicIdScheme(native.Namespace, native.Kind).Accepts(id) ||
              new MusicIdScheme(native.Namespace, "track-id").Accepts(id))) return Task.FromResult<Track?>(null);
        return CatalogClient.GetTrackAsync(trackId, cancellationToken);
    }

    public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
        CatalogClient.GetAlbumAsync(albumId, cancellationToken);

    public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
        CatalogClient.GetArtistAsync(artistId, cancellationToken);

    public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page,
        CancellationToken cancellationToken = default) =>
        GetArtistTracksAsync(artistId, page, ArtistSort.Popular, cancellationToken);

    public Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken = default) =>
        CatalogClient.GetArtistTracksAsync(artistId, page, sort, cancellationToken);

    public Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken = default) =>
        CatalogClient.GetArtistAlbumsAsync(artistId, page, sort, cancellationToken);
}

internal sealed partial class AppleMusicClient
{
    internal const string PublicPrefix = "catalog:";
    private const string SongIncludes = "include[songs]=artists,albums";
    private const string LinkFields = "&fields[artists]=name&fields[albums]=name";
    private const string LibraryTrackIncludes = "&" + SongIncludes + "&include[music-videos]=artists,albums" + LinkFields;
    private sealed record SearchResponse(Dictionary<string, Page>? Results);

    private Uri Catalog
    {
        get
        {
            var country = storefront ?? RegionInfo.CurrentRegion.TwoLetterISORegionName;
            if (country.Length != 2 || !country.All(char.IsAsciiLetter) || country == "IV") country = "us";
            return new Uri(WebPlayer.Catalog, country.ToLowerInvariant() + "/");
        }
    }

    internal Task<IReadOnlyList<Track>> SearchSongsAsync(SearchRequest request, CancellationToken ct) =>
        SearchAsync(request, "songs", ToTrack, ct);

    internal Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken ct) =>
        SearchAsync(request, "artists", ToArtist, ct);

    internal Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken ct) =>
        SearchAsync(request, "albums", ToAlbum, ct);

    internal Task<IReadOnlyList<RemotePlaylistSummary>> SearchPlaylistsAsync(SearchRequest request, CancellationToken ct) =>
        SearchAsync(request, "playlists", item => new RemotePlaylistSummary(PublicPrefix + item.Id,
            Name(item), item.Attributes?.TrackCount) { ArtworkUri = Cover(item.Attributes?.Artwork) }, ct);

    private async Task<IReadOnlyList<T>> SearchAsync<T>(SearchRequest request, string type, Func<Resource, T> convert,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(request.Keyword) || request.Limit <= 0 ||
            request.SourceNamespace is { Length: > 0 } ns && !ns.Equals(Apple, StringComparison.OrdinalIgnoreCase))
            return [];
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(request.Page);
        var offset = (long)(request.Page - 1) * request.Limit;
        var term = Uri.EscapeDataString(request.Keyword.Trim());
        var include = type switch { "songs" => "&" + SongIncludes, "albums" => "&include[albums]=artists", _ => "" };
        var results = new List<T>();
        while (results.Count < request.Limit)
        {
            var limit = Math.Min(25, request.Limit - results.Count);
            var uri = new Uri(Catalog, $"search?term={term}&types={type}&limit={limit}&offset={offset}{include}");
            using var response = await player.SendAsync(HttpMethod.Get, uri, null, null, ct);
            var search = await ReadAsync<SearchResponse>(response, ct);
            if (search.Results is null) throw InvalidResponse();
            if (!search.Results.TryGetValue(type, out var page)) break;
            if (page?.Data is null) throw InvalidResponse();
            foreach (var item in page.Data.Take(limit))
            {
                if (item?.Type != type || !ValidId(item.Id)) throw InvalidResponse();
                results.Add(convert(item));
            }
            if (page.Data.Length == 0 || string.IsNullOrEmpty(page.Next)) break;
            offset += page.Data.Length;
        }
        return results;
    }

    private Uri ItemUri(string type, string id) => ValidId(id) ? new Uri(Catalog, $"{type}/{id}")
        : throw new ProviderException("Invalid Apple Music catalog ID.");

    private async Task<Resource?> SingleAsync(Uri uri, string type, string id, CancellationToken ct)
    {
        var page = await GetAsync(uri, ct, allowMissing: true);
        if (page is null || page.Data is []) return null;
        return page.Data is [{ } item] && item.Type == type && item.Id == id ? item : throw InvalidResponse();
    }

    internal async Task<Track?> GetTrackAsync(string id, CancellationToken ct)
    {
        if (!ValidId(id)) return null;
        var library = id.StartsWith("i.", StringComparison.Ordinal);
        var uri = library ? new Uri(WebPlayer.Api, $"library/songs/{id}?include=catalog{LibraryTrackIncludes}")
                          : new Uri($"{ItemUri("songs", id)}?include=artists,albums");
        var item = await SingleAsync(uri, library ? "library-songs" : "songs", id, ct);
        if (item is null) return null;
        if (!library) return ToTrack(item);
        Track[] tracks = [ToTrack(item)];
        await CompleteCatalogLinksAsync(tracks, ct);
        return tracks[0];
    }

    // Library resources can contain just a catalog ID. Resolve missing relationships by ID,
    // keeping library identity, duplicate entries, custom titles and playlist order intact.
    private async Task CompleteCatalogLinksAsync(IList<Track> tracks, CancellationToken ct)
    {
        static bool HasArtists(Track track) => track.Artists.Count > 0 && track.Artists.All(a => a.Id is not null);
        var missing = from index in Enumerable.Range(0, tracks.Count)
                      let track = tracks[index]
                      where track.Album?.Id is null || !HasArtists(track)
                      from id in track.ExternalIds
                      where id.Kind is "catalog-song-id" or "catalog-music-video-id"
                      group (index, id.Value) by id.Kind == "catalog-song-id" ? "songs" : "music-videos";
        foreach (var group in missing)
        {
            var rows = group.ToLookup(row => row.Value, row => row.index);
            foreach (var batch in rows.Select(row => row.Key).Chunk(100))
            {
                ct.ThrowIfCancellationRequested();
                var uri = new Uri(Catalog, $"{group.Key}?ids={string.Join(',', batch)}&include=artists,albums{LinkFields}");
                Page? page;
                try { page = await GetAsync(uri, ct, allowMissing: true); }
                catch (Exception error) when (!ct.IsCancellationRequested &&
                    error is ProviderException or HttpRequestException or TaskCanceledException)
                {
                    // Optional links must not prevent importing a complete personal playlist.
                    return;
                }
                foreach (var item in page?.Data ?? [])
                {
                    if (item?.Type != group.Key || !IsCatalogId(item.Id)) continue;
                    var artists = Credits(item, item.Attributes?.ArtistName);
                    foreach (var index in rows[item.Id])
                    {
                        var track = tracks[index];
                        var album = AlbumLink(item, track.Album?.Title ?? item.Attributes?.AlbumName);
                        tracks[index] = track with
                        {
                            Artists = !HasArtists(track) && artists.Count > 0 && artists.All(a => a.Id is not null)
                                ? artists : track.Artists,
                            Album = track.Album?.Id is null && album?.Id is not null ? album : track.Album
                        };
                    }
                }
            }
        }
    }

    internal async Task<Artist?> GetArtistAsync(string id, CancellationToken ct)
    {
        var uri = new Uri($"{ItemUri("artists", id)}?extend=artistBio");
        var item = await SingleAsync(uri, "artists", id, ct);
        return item is null ? null : ToArtist(item);
    }

    internal async Task<ArtistTrackPage> GetArtistTracksAsync(string id, int page, ArtistSort sort, CancellationToken ct)
    {
        var result = await ArtistPageAsync(id, page, sort, "songs", ct);
        return new ArtistTrackPage(result.Data.Select(ToTrack).ToArray(), !string.IsNullOrEmpty(result.Next))
            { TotalCount = result.Meta?.Total };
    }

    internal async Task<ArtistAlbumPage> GetArtistAlbumsAsync(string id, int page, ArtistSort sort, CancellationToken ct)
    {
        var result = await ArtistPageAsync(id, page, sort, "albums", ct);
        return new ArtistAlbumPage(result.Data.Select(ToAlbum).ToArray(), !string.IsNullOrEmpty(result.Next),
            result.Meta?.Total);
    }

    private async Task<Page> ArtistPageAsync(string id, int page, ArtistSort sort, string type, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(page);
        const int size = 20;
        // top-songs ignores release-date sorting. Use the songs relationship for chronological paging.
        var path = type == "songs" && sort == ArtistSort.Popular ? "view/top-songs" : type;
        var order = sort == ArtistSort.Latest ? "&sort=-releaseDate" : "";
        var include = type == "songs" ? SongIncludes : "include[albums]=artists";
        var url = new Uri($"{ItemUri("artists", id)}/{path}?limit={size}&offset={(page - 1L) * size}{order}&{include}");
        var result = await GetAsync(url, ct) ?? throw InvalidResponse();
        if (result.Data.Any(item => item?.Type != type || !IsCatalogId(item.Id)) ||
            result.Data.Length == 0 && !string.IsNullOrEmpty(result.Next)) throw InvalidResponse();
        return result;
    }

    internal async Task<AlbumDetail?> GetAlbumAsync(string id, CancellationToken ct)
    {
        var uri = ItemUri("albums", id);
        var item = await SingleAsync(new Uri($"{uri}?include=tracks,artists&{SongIncludes}"), "albums", id, ct);
        if (item is null) return null;
        var album = ToAlbum(item);
        var tracks = await CatalogTracksAsync(uri, item, ct);
        return new AlbumDetail(album, tracks.Select(t => t with
        {
            Album = new AlbumRef { Id = album.Id, Title = album.Title },
            ArtworkUri = t.ArtworkUri ?? album.ArtworkUri
        }).ToArray(), Description(item.Attributes!.EditorialNotes));
    }

    internal async Task<RemotePlaylist?> GetPublicPlaylistAsync(string id, CancellationToken ct)
    {
        var raw = id[PublicPrefix.Length..];
        var uri = ItemUri("playlists", raw);
        var item = await SingleAsync(new Uri($"{uri}?include=tracks&{SongIncludes}"), "playlists", raw, ct);
        if (item is null) return null;
        return new RemotePlaylist
        {
            ProviderId = Apple, Id = id, Name = Name(item), ArtworkUri = Cover(item.Attributes!.Artwork),
            Description = Description(item.Attributes.Description), Tracks = await CatalogTracksAsync(uri, item, ct),
            IsComplete = true
        };
    }

    private async Task<IReadOnlyList<Track>> CatalogTracksAsync(Uri uri, Resource item, CancellationToken ct)
    {
        var tracks = new List<Track>();
        await foreach (var track in ReadAllAsync(new Uri($"{uri}/tracks?{SongIncludes}"), ct,
                           item.Relationships?.Tracks, SongIncludes))
            tracks.Add(ToTrack(track));
        if (item.Attributes?.TrackCount is { } count && count != tracks.Count) throw InvalidResponse();
        return tracks;
    }

    private static string Name(Resource item) =>
        !string.IsNullOrWhiteSpace(item.Attributes?.Name) ? item.Attributes.Name : throw InvalidResponse();

    private static Artist ToArtist(Resource item) => new()
    {
        Id = new MusicItemId(Apple, item.Id), Name = Name(item), ArtworkUri = Cover(item.Attributes!.Artwork),
        Biography = Biography(item.Attributes)
    };

    [GeneratedRegex(@"<(/?[a-zA-Z][a-zA-Z0-9]*)\b[^>]*>", RegexOptions.NonBacktracking)]
    private static partial Regex BiographyTag();

    private static string? Biography(Attributes attributes)
    {
        var text = Description(attributes.ArtistBio);
        if (string.IsNullOrWhiteSpace(text)) text = Description(attributes.EditorialNotes);
        if (string.IsNullOrWhiteSpace(text)) return null;
        var plain = BiographyTag().Replace(text, tag => tag.Groups[1].Value.ToLowerInvariant() switch
        {
            "br" or "/p" => "\n",
            _ => ""
        });
        return WebUtility.HtmlDecode(plain).Trim();
    }

    private static Album ToAlbum(Resource item) => new()
    {
        Id = new MusicItemId(Apple, item.Id), Title = Name(item), ArtworkUri = Cover(item.Attributes!.Artwork),
        Artists = Credits(item, item.Attributes.ArtistName),
        ReleaseDate = DateOnly.TryParseExact(item.Attributes.ReleaseDate, "yyyy-MM-dd", CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var date) ? date : null
    };

    private static bool IsCatalogId(string? id) => ValidId(id) && id!.All(char.IsAsciiDigit);

    private static AlbumRef? AlbumLink(Resource item, string? title, Resource? catalog = null)
    {
        static Resource? Release(Resource? source) => source?.Relationships?.Albums?.Data?
            .FirstOrDefault(album => album?.Type == "albums" && IsCatalogId(album.Id));
        var release = Release(catalog) ?? Release(item);
        if (string.IsNullOrWhiteSpace(title)) title = release?.Attributes?.Name;
        return string.IsNullOrWhiteSpace(title) ? null : new AlbumRef
        {
            Title = title, Id = release is null ? null : new MusicItemId(Apple, release.Id)
        };
    }

    private static IReadOnlyList<ArtistRef> Credits(Resource item, string? fallback)
    {
        var artists = item.Relationships?.Artists?.Data ?? [];
        var credits = artists.Where(a => a?.Type == "artists" && IsCatalogId(a.Id) && !string.IsNullOrWhiteSpace(a.Attributes?.Name))
            .Select(a => new ArtistRef { Name = a.Attributes!.Name!, Id = new MusicItemId(Apple, a.Id) }).ToArray();
        if (credits.Length > 0 && credits.Length == artists.Length) return credits;
        if (string.IsNullOrWhiteSpace(fallback)) return [];
        return [new ArtistRef
        {
            Name = fallback,
            Id = artists is [{ Type: "artists" } only] && IsCatalogId(only.Id) ? new MusicItemId(Apple, only.Id) : null
        }];
    }

    private static string? Description(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.String => value.GetString(),
        JsonValueKind.Object when value.TryGetProperty("standard", out var text)
            && text.ValueKind == JsonValueKind.String => text.GetString(),
        _ => null
    };
}
