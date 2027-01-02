using LemonNeo.Core.Library;
using LemonNeo.Core.Lyrics;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Abstractions.Providers;

public sealed record SearchRequest(
    string Keyword,
    int Limit = 50,
    string? SourceNamespace = null)
{
    /// <summary>One-based, with Limit as the stable page size. Single-result lookups keep the default.</summary>
    public int Page { get; init; } = 1;
}

public sealed record SearchResult(string ProviderId, IReadOnlyList<Track> Tracks);

public sealed record RemotePlaylistSummary(string Id, string Name, int? TrackCount = null)
{
    public Uri? ArtworkUri { get; init; }
    /// <summary>True only for playlists the signed-in user owns and may change in place.</summary>
    public bool IsEditable { get; init; }
    /// <summary>Personal likes allow track edits but never playlist rename or deletion.</summary>
    public bool IsFavorites { get; init; }
}

public sealed record RemotePlaylistCollection(
    string Id,
    string Name,
    IReadOnlyList<RemotePlaylistSummary> Playlists);

public sealed record RemotePlaylist
{
    public required string Id { get; init; }
    public required string ProviderId { get; init; }
    public required string Name { get; init; }
    public string? Description { get; init; }
    public Uri? ArtworkUri { get; init; }
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    /// <summary>Opaque, stable playlist entry keys in Tracks order. Omit to use Track.Id.RemoteId.
    /// Supply these when a recording ID alone cannot identify a playlist entry.</summary>
    public IReadOnlyList<string>? EntryKeys { get; init; }
    /// <summary>Native playlist revision from this read, if provided by the service.</summary>
    public string? OrderRevision { get; init; }
    /// <summary>True only when membership, order and track details were fully retrieved. Required for synchronization.</summary>
    public bool IsComplete { get; init; }
    /// <summary>True when the signed-in owner can change this playlist through IEditablePlaylistProvider.</summary>
    public bool IsEditable { get; init; }
    /// <summary>Personal likes allow track edits but never playlist rename or deletion.</summary>
    public bool IsFavorites { get; init; }
}

public enum AuthMethod
{
    Cookie,
    Browser,
    DeviceCode,
    Password,
    QrCode
}

public sealed record AuthenticationState(
    bool IsAuthenticated,
    string? AccountName = null,
    string? UserId = null,
    Uri? AvatarUri = null);

public sealed record AuthenticationRequest(
    AuthMethod Method,
    IReadOnlyDictionary<string, string> Parameters);

/// <summary>Supports SearchRequest.Page for all implemented search kinds. A short page ends that source.</summary>
public interface IPagedSearchProvider : ISearchProvider
{
    int SearchPageSize => 30;
    bool HasMoreSearchResults(SearchKind kind, SearchRequest request, int returnedCount) => returnedCount >= request.Limit;
}

public interface ISearchProvider
{
    /// <summary>Catalog namespaces that can be selected through SearchRequest.SourceNamespace.</summary>
    IReadOnlyCollection<string> SearchNamespaces { get; }

    Task<SearchResult> SearchAsync(
        SearchRequest request,
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Retrieves a track by the provider's native identifier without approximating
///     the operation through text search.
/// </summary>
public interface ITrackLookupProvider
{
    /// <summary>External identifiers in preference order. An empty list supports native IDs only.</summary>
    IReadOnlyList<MusicIdScheme> AcceptedTrackIdSchemes => [];

    /// <summary>
    ///     Converts one declared external identifier to a native lookup key without I/O.
    ///     Return null for invalid values. The host never combines fields from different recordings.
    /// </summary>
    string? GetTrackLookupId(ExternalMusicId id) =>
        AcceptedTrackIdSchemes.Any(scheme => scheme.Accepts(id)) ? id.Value : null;

    Task<Track?> GetTrackAsync(
        string trackId,
        CancellationToken cancellationToken = default);
}

public interface IPlaylistProvider
{
    Task<RemotePlaylist?> GetPlaylistAsync(
        string playlistId,
        CancellationToken cancellationToken = default);

    IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(
        CancellationToken cancellationToken = default);
}

/// <summary>
///     Provides named groups of user playlists when a service distinguishes between
///     owned, followed, purchased, or other playlist-like collections.
/// </summary>
public interface IPlaylistCollectionProvider
{
    IAsyncEnumerable<RemotePlaylistCollection> GetUserPlaylistCollectionsAsync(
        CancellationToken cancellationToken = default);
}

public interface IPlaylistExportProvider
{
    Task ExportPlaylistAsync(
        Playlist playlist,
        string? remotePlaylistId = null,
        CancellationToken cancellationToken = default);
}

public interface IPlaybackProvider
{
    /// <summary>The ID used for source selection and audio caching.</summary>
    MusicIdScheme PrimaryIdScheme { get; }

    /// <summary>Other IDs understood within the same recording. Never trigger playback on their own.</summary>
    IReadOnlyCollection<MusicIdScheme> AdditionalIdSchemes => [];

    IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes => [PrimaryIdScheme, .. AdditionalIdSchemes];

    /// <summary>Request only the specified quality for this recording. Return null if unavailable.
    /// If the service substitutes a different quality, report the actual quality (null if unknown).
    /// Only the host selects sources, retries at other qualities and caches audio.</summary>
    Task<PlaybackSource?> ResolvePlaybackAsync(
        ExternalMusicIdentity identity,
        AudioQuality quality,
        CancellationToken cancellationToken = default);
}

public interface ILyricsProvider
{
    /// <summary>External ID schemes accepted by this lyrics source.</summary>
    IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes { get; }

    /// <summary>Fetches one known platform ID without searching for other recordings or sources.</summary>
    Task<Lyrics?> GetLyricsAsync(
        ExternalMusicId musicId,
        CancellationToken cancellationToken = default);
}

public sealed record PlaybackSourceProviderRegistration(
    string ProviderId,
    IMusicProvider MusicProvider,
    IPlaybackProvider PlaybackProvider,
    IReadOnlyList<MusicIdScheme> AcceptedIdSchemes);

/// <summary>
///     Tracks the playback-source providers currently registered by loaded plugins.
/// </summary>
public interface IPlaybackSourceProviderRegistry
{
    IReadOnlyCollection<PlaybackSourceProviderRegistration> Sources { get; }

    PlaybackSourceProviderRegistration? Get(string providerId);
}

public interface IAuthenticationProvider
{
    AuthenticationState State { get; }

    Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(
        CancellationToken cancellationToken = default);

    Task<AuthenticationState> AuthenticateAsync(
        AuthenticationRequest request,
        CancellationToken cancellationToken = default);

    Task SignOutAsync(CancellationToken cancellationToken = default);
}
