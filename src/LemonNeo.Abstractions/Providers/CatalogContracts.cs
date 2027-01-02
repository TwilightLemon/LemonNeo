using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

public sealed record AlbumDetail(Album Album, IReadOnlyList<Track> Tracks, string? Description = null);

public enum SearchKind { Track, Album, Artist, Playlist }

public enum ArtistSort { Popular, Latest }

public sealed record ArtistAlbumPage(IReadOnlyList<Album> Albums, bool HasMore, int? TotalCount = null)
{
    /// <summary>Optional localized explanation of the provider's ordering.</summary>
    public string? SortDescription { get; init; }
}

public sealed record ArtistTrackPage(IReadOnlyList<Track> Tracks, bool HasMore)
{
    /// <summary>Optional provider count before filtering and deduplication. HasMore controls paging.</summary>
    public int? TotalCount { get; init; }
}

/// <summary>
/// Optional companion to ICatalogProvider. Use its opaque artist ID and preserve provider order.
/// Pages start at one, with a stable size chosen by the provider. Throw for unreadable responses.
/// </summary>
public interface IArtistTrackProvider
{
    Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page,
        CancellationToken cancellationToken = default);
}

/// <summary>Artist songs and releases. Each sort order has independent, one-based pages.</summary>
public interface IArtistDiscographyProvider : IArtistTrackProvider
{
    Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken = default);
    Task<ArtistAlbumPage> GetArtistAlbumsAsync(string artistId, int page, ArtistSort sort,
        CancellationToken cancellationToken = default);

    /// <summary>Optional local projection after merging pages. The default preserves server order.</summary>
    ArtistAlbumPage ArrangeAlbums(ArtistAlbumPage loaded, ArtistSort sort, IReadOnlyList<Track> popularTracks) => loaded;
}

/// <summary>Public collections which can be opened without adding them to the user's library.</summary>
public interface IPlaylistSearchProvider : IPlaylistProvider
{
    Task<IReadOnlyList<RemotePlaylistSummary>> SearchPlaylistsAsync(SearchRequest request,
        CancellationToken cancellationToken = default);
}

public interface ICatalogProvider
{
    Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default);
    Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default);
    Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default);
}

/// <summary>Optional platform policy for inferred matches. Direct navigation and manual search bypass it.</summary>
public interface IAutomaticArtistFilter
{
    bool AcceptArtist(Artist candidate);
}
