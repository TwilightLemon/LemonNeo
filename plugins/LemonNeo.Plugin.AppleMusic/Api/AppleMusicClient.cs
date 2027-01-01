using System.Net;
using System.Net.Http.Json;
using System.Runtime.CompilerServices;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.AppleMusic;

internal sealed partial class AppleMusicClient(WebPlayer player, string? userToken, string? storefront = null)
{
    private const string Apple = MusicIdNamespaces.AppleMusic;
    private static readonly Uri Playlists = new(WebPlayer.Api, "library/playlists");
    private const string PlaylistFields = "extend=trackCount,hasCollaboration,isCollaborativeHost&extend[library-playlists]=tags";

    internal async Task<string> GetStorefrontAsync(CancellationToken ct)
    {
        var page = await GetAsync(new Uri(WebPlayer.Api, "storefront"), ct);
        if (page?.Data is not [{ Id: { Length: 2 } country }] || !country.All(char.IsAsciiLetter))
            throw InvalidResponse();
        return country;
    }

    internal async Task<Profile?> GetProfileAsync(CancellationToken ct)
    {
        try
        {
            var page = await GetAsync(new Uri(WebPlayer.Api, "social/profile"), ct);
            if (page?.Data is [{ } user] && ValidId(user.Id) && user.Id != "me")
                return new Profile(user.Id, user.Attributes?.Name, Cover(user.Attributes?.Artwork));
        }
        catch (Exception error) when (!ct.IsCancellationRequested &&
                                      error is ProviderException or HttpRequestException or TaskCanceledException)
        {
            // Apple Music accounts need not have a public social profile.
        }
        return null;
    }

    internal async IAsyncEnumerable<RemotePlaylistSummary> GetPlaylistsAsync(
        [EnumeratorCancellation] CancellationToken ct)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        await foreach (var playlist in ReadAllAsync(new Uri($"{Playlists}?{PlaylistFields}&limit=100"), ct,
                           continuationFields: PlaylistFields))
        {
            var name = PlaylistName(playlist);
            if (seen.Add(playlist.Id))
                yield return new RemotePlaylistSummary(playlist.Id, name, playlist.Attributes?.TrackCount)
                {
                    ArtworkUri = Cover(playlist.Attributes?.Artwork),
                    IsEditable = CanEdit(playlist), IsFavorites = IsFavorites(playlist)
                };
        }
    }

    private static bool IsFavorites(Resource item) => item.Attributes?.Tags?.Contains("favorited") == true;

    private static bool CanEdit(Resource item) => !IsFavorites(item) && CanReorder(item);

    private static bool CanReorder(Resource item) => item.Attributes is { CanEdit: true } a
        && (!a.HasCollaboration || a.IsCollaborativeHost);

    private static Uri LibraryPlaylist(string id) => ValidId(id) ? new Uri($"{Playlists}/{id}")
        : throw new ProviderException("Invalid Apple Music playlist ID.");

    private async Task<Resource?> GetLibraryPlaylistAsync(string id, CancellationToken ct, string include = "")
    {
        var page = await GetAsync(new Uri($"{LibraryPlaylist(id)}?{PlaylistFields}{include}"),
            ct, allowMissing: true);
        if (page is null || page.Data is []) return null;
        if (page.Data is not [{ } playlist] || playlist.Id != id) throw InvalidResponse();
        PlaylistName(playlist);
        return playlist;
    }

    private static string EntryKey(Resource item) => $"{item.Type}:{item.Id}";

    internal async Task<RemotePlaylist?> GetPlaylistAsync(string id, CancellationToken ct, bool includeLinks = true)
    {
        var links = includeLinks ? LibraryTrackIncludes : "";
        var playlist = await GetLibraryPlaylistAsync(id, ct,
            "&include=tracks&include[library-songs]=catalog&include[library-music-videos]=catalog" + links);
        if (playlist is null) return null;
        var attributes = playlist.Attributes!;
        var tracks = new List<Track>();
        var keys = new List<string>();
        // A newly created empty playlist may have no tracks relationship at all.
        if (attributes.TrackCount != 0 || playlist.Relationships?.Tracks is not null)
        {
            var fields = "include=catalog" + links;
            await foreach (var item in ReadAllAsync(new Uri($"{LibraryPlaylist(id)}/tracks?{fields}"), ct,
                               playlist.Relationships?.Tracks, fields))
            {
                tracks.Add(ToTrack(item));
                keys.Add(EntryKey(item));
            }
        }

        if (attributes.TrackCount is { } count && count != tracks.Count) throw InvalidResponse();
        if (includeLinks) await CompleteCatalogLinksAsync(tracks, ct);
        return new RemotePlaylist
        {
            Id = id, ProviderId = Apple, Name = attributes.Name!,
            IsEditable = CanEdit(playlist), IsFavorites = IsFavorites(playlist),
            ArtworkUri = Cover(attributes.Artwork),
            Description = Description(attributes.Description),
            Tracks = tracks,
            EntryKeys = keys,
            IsComplete = true
        };
    }

    private async IAsyncEnumerable<Resource> ReadAllAsync(Uri first, [EnumeratorCancellation] CancellationToken ct,
        Page? included = null, string? continuationFields = null)
    {
        var visited = new HashSet<Uri>();
        var url = first;
        int? total = null;
        var count = 0;
        while (true)
        {
            // Never forward either authorization header to a continuation on a different endpoint.
            if (url.Scheme != first.Scheme || url.Authority != first.Authority || url.UserInfo.Length != 0 ||
                url.AbsolutePath != first.AbsolutePath || url.Fragment.Length != 0 || !visited.Add(url))
                throw InvalidResponse();
            var page = included ?? await GetAsync(url, ct) ?? throw InvalidResponse();
            included = null;
            if (page.Data is null) throw InvalidResponse();
            if (total is { } expected && page.Meta?.Total is { } reported && expected != reported)
                throw InvalidResponse();
            total ??= page.Meta?.Total;
            foreach (var item in page.Data)
            {
                ct.ThrowIfCancellationRequested();
                if (item is null) throw InvalidResponse();
                count++;
                yield return item;
            }
            if (string.IsNullOrEmpty(page.Next)) break;
            if (page.Data.Length == 0 || !Uri.TryCreate(url, page.Next, out var next)) throw InvalidResponse();
            // Apple can omit the requested relationships from the next link.
            url = next;
            if (continuationFields is null) continue;
            var query = next.Query.TrimStart('?').Split('&', StringSplitOptions.RemoveEmptyEntries).ToList();
            foreach (var field in continuationFields.Split('&'))
            {
                var key = field.Split('=')[0];
                query.RemoveAll(pair => Uri.UnescapeDataString(pair.Split('=')[0]) == key);
                query.Add(field);
            }
            url = new UriBuilder(next) { Query = string.Join('&', query) }.Uri;
        }
        if (total.HasValue && total != count) throw InvalidResponse();
    }

    private async Task<Page?> GetAsync(Uri uri, CancellationToken ct, bool allowMissing = false)
    {
        using var response = await player.SendAsync(HttpMethod.Get, uri, userToken, storefront, ct);
        if (allowMissing && response.StatusCode == HttpStatusCode.NotFound) return null;
        var result = await ReadAsync<Page>(response, ct);
        return result.Data is not null ? result : throw InvalidResponse();
    }

    private static void EnsureSuccess(HttpResponseMessage response)
    {
        if (response.IsSuccessStatusCode) return;
        switch (response.StatusCode)
        {
            case HttpStatusCode.Unauthorized:
            case HttpStatusCode.Forbidden:
                throw new ProviderException("Check your Apple Music subscription and sign in again in Accounts.");
            case HttpStatusCode.TooManyRequests:
                throw new ProviderException("Apple Music rate limit reached. Try again later.");
            default: throw new ProviderException($"Apple Music request failed (HTTP {(int)response.StatusCode}).");
        }
    }

    private static async Task<T> ReadAsync<T>(HttpResponseMessage response, CancellationToken ct) where T : class
    {
        EnsureSuccess(response);
        try
        {
            return await response.Content.ReadFromJsonAsync<T>(ct) ?? throw InvalidResponse();
        }
        catch (JsonException) { throw InvalidResponse(); }
    }

    private static bool ValidId(string? id) => id is { Length: > 0 and <= 256 } && id is not "." and not ".."
        && id.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_');

    private static string PlaylistName(Resource item) =>
        item.Type == "library-playlists" && ValidId(item.Id) && !string.IsNullOrWhiteSpace(item.Attributes?.Name)
            ? item.Attributes.Name : throw InvalidResponse();

    private static Track ToTrack(Resource item)
    {
        if (!ValidId(item.Id) || item.Type is not ("library-songs" or "songs" or "library-music-videos" or "music-videos"))
            throw InvalidResponse();
        var video = item.Type.EndsWith("music-videos", StringComparison.Ordinal);
        var library = item.Type.StartsWith("library-", StringComparison.Ordinal);
        var catalog = item.Relationships?.Catalog?.Data?.FirstOrDefault(resource =>
            resource?.Type == (video ? "music-videos" : "songs") && IsCatalogId(resource.Id));
        var a = item.Attributes ?? catalog?.Attributes ?? throw InvalidResponse();
        var title = a.Name ?? catalog?.Attributes?.Name;
        if (string.IsNullOrWhiteSpace(title)) throw InvalidResponse();

        var ids = new List<ExternalMusicId>();
        var catalogId = library ? catalog?.Id ?? a.PlayParams?.CatalogId : item.Id;
        if (IsCatalogId(catalogId))
            ids.Add(new ExternalMusicId(Apple, catalogId!, video ? "catalog-music-video-id" : "catalog-song-id"));
        if (library)
            ids.Add(new ExternalMusicId(Apple, item.Id, video ? "library-music-video-id" : "library-song-id"));
        var artistName = a.ArtistName ?? catalog?.Attributes?.ArtistName;
        var albumName = a.AlbumName ?? catalog?.Attributes?.AlbumName;
        var duration = a.DurationInMillis ?? catalog?.Attributes?.DurationInMillis;
        return new Track
        {
            Id = new MusicItemId(Apple, item.Id), Title = title,
            Artists = Credits(catalog?.Relationships?.Artists?.Data is { Length: > 0 } ? catalog : item, artistName),
            Album = AlbumLink(item, albumName, catalog),
            ArtworkUri = Cover(a.Artwork ?? catalog?.Attributes?.Artwork),
            Duration = duration is >= 0 and <= 86400000 ? TimeSpan.FromMilliseconds(duration.Value) : null,
            ExternalIdentities = [new ExternalMusicIdentity(ids)]
        };
    }

    private static Uri? Cover(Artwork? artwork)
    {
        var path = artwork?.Url?.Replace("{w}", "600").Replace("{h}", "600").Replace("{f}", "jpg").Replace("{c}", "cc");
        return Uri.TryCreate(path, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps ? uri : null;
    }

    private static ProviderException InvalidResponse() =>
        new("Apple Music returned incomplete or invalid library data. Try again.");

    private sealed record Page(Resource[] Data, string? Next, Meta? Meta);
    private sealed record Meta(int? Total);
    private sealed record Resource(string Id, string Type, Attributes? Attributes, Relationships? Relationships);
    private sealed record Relationships(Page? Catalog, Page? Tracks, Page? Artists, Page? Albums);
    private sealed record Attributes(string? Name, string? ArtistName, string? AlbumName, long? DurationInMillis,
        Artwork? Artwork, PlayParams? PlayParams, int? TrackCount, JsonElement Description,
        bool CanEdit, bool? CanDelete, bool HasCollaboration, bool IsCollaborativeHost, string[]? Tags,
        string? ReleaseDate, JsonElement EditorialNotes, JsonElement ArtistBio);
    private sealed record Artwork(string? Url);
    private sealed record PlayParams(string? CatalogId);
}
