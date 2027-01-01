using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

/// <summary>
/// Writes owned online playlists. Implementations must verify that <paramref name="userId"/> is the
/// signed-in account and refuse playlists the account cannot change. Never rename or delete personal favorites.
/// </summary>
public interface IEditablePlaylistProvider : IPlaylistProvider, IMusicProvider, IAuthenticationProvider
{
    /// <summary>Recording ID schemes accepted by membership writes, in preferred order.</summary>
    IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; }

    /// <summary>Classify a native Track.Id.RemoteId without searching or selecting another recording.</summary>
    ExternalMusicId? GetNativePlaylistId(string remoteId);

    /// <summary>Owned playlists that accept songs, including explicitly identified personal favorites.</summary>
    Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId, CancellationToken cancellationToken = default);

    Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default);

    Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default);

    Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default);

    /// <summary>The host selects exactly one identity per recording. The plugin may complete its IDs by
    /// exact lookup only. Never substitute a different recording.</summary>
    Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default);

    /// <summary>Remove the identities of the actual remote playlist members selected by the host.</summary>
    Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reorder an owned playlist without changing membership. Verify the account and permissions,
    /// compare the source revision or complete entry order with change.Expected, then submit
    /// the requested permutation. Never clear and re-add members or replay an uncertain write.
    /// Return ReadOnly when this account cannot change the order. Throw ProviderException
    /// for unsupported operations and other definite refusals.
    /// </summary>
    Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
        CancellationToken cancellationToken = default);
}
