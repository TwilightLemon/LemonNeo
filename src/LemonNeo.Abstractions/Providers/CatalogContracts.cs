using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

public sealed record AlbumDetail(Album Album, IReadOnlyList<Track> Tracks, string? Description = null);

public enum SearchKind { Track, Album, Artist, Playlist }

public sealed record ArtistTrackPage(IReadOnlyList<Track> Tracks, bool HasMore);

/// <summary>Recordings for a specific artist, in provider order. Page numbers start at one.</summary>
public interface IArtistTrackProvider
{
    Task<ArtistTrackPage> GetArtistTracksAsync(string artistId, int page,
        CancellationToken cancellationToken = default);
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
