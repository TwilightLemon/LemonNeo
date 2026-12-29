using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

/// <summary>
/// Writes owned online playlists. Implementations must verify that <paramref name="userId"/> is the
/// signed-in account and refuse playlists the account cannot change. Personal favorites allow membership edits only.
/// </summary>
public interface IEditablePlaylistProvider : IPlaylistProvider, IMusicProvider, IAuthenticationProvider
{
    /// <summary>Owned playlists that accept songs, including explicitly identified personal favorites.</summary>
    Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId, CancellationToken cancellationToken = default);

    Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default);

    Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default);

    Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default);

    /// <summary>Appends tracks the provider can identify natively. Ordering on the service is preserved when supported.</summary>
    Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default);

    Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default);
}
