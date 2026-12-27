using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

public enum DiscoveryKind { Daily, Radio, PersonalMix, Charts, Playlists, NewSongs, NewAlbums }

/// <summary>Ids are opaque to the host (a chart can identify both a ranking and its edition).</summary>
public sealed record DiscoverySection(DiscoveryKind Kind, string? Id = null, string? Name = null, Uri? ArtworkUri = null);

/// <summary>A section contains either playable tracks or browsable albums, playlists and links.</summary>
public sealed record DiscoveryResult
{
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public IReadOnlyList<Album> Albums { get; init; } = [];
    public IReadOnlyList<RemotePlaylistSummary> Playlists { get; init; } = [];
    public IReadOnlyList<DiscoverySection> Links { get; init; } = [];
}

/// <summary>Signed-in discovery. A provider determines which sections exist and their order.</summary>
public interface IDiscoveryProvider : IMusicProvider, IAuthenticationProvider
{
    /// <summary>Raised after confirmed expiry, once State reports the account as signed out.</summary>
    event Action? SessionExpired;

    Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Each radio or personal mix request returns a new batch in playback order.</summary>
    Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken = default);
}
