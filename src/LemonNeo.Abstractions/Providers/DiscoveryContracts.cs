using LemonNeo.Core.Music;

namespace LemonNeo.Abstractions.Providers;

// Value 2 is reserved. Keep the published values of the collection kinds stable.
public enum DiscoveryKind { Daily, Radio, Charts = 3, Playlists, NewSongs, NewAlbums }

/// <summary>Ids are opaque to the host (a chart can identify both a ranking and its edition).</summary>
public sealed record DiscoverySection(DiscoveryKind Kind, string? Id = null, string? Name = null, Uri? ArtworkUri = null)
{
    public int Page { get; init; } = 1;
}

/// <summary>A section contains either playable tracks or browsable albums, playlists and links.</summary>
public sealed record DiscoveryResult
{
    /// <summary>Only set when the provider accepts the next one-based DiscoverySection.Page.</summary>
    public bool HasMore { get; init; }
    /// <summary>For a finite response, optionally reveal this many items per scroll without another network call.</summary>
    public int? LocalPageSize { get; init; }
    public IReadOnlyList<Track> Tracks { get; init; } = [];
    public IReadOnlyList<Album> Albums { get; init; } = [];
    public IReadOnlyList<RemotePlaylistSummary> Playlists { get; init; } = [];
    public IReadOnlyList<DiscoverySection> Links { get; init; } = [];
}

/// <summary>Signed-in discovery. Providers declare available sections. The host groups them by kind.</summary>
public interface IDiscoveryProvider : IMusicProvider, IAuthenticationProvider
{
    /// <summary>Raised after confirmed expiry, once State reports the account as signed out.</summary>
    event Action? SessionExpired;

    Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken = default);

    /// <summary>Daily returns tracks. Each Radio request returns a fresh batch of tracks in playback order.</summary>
    Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken = default);
}
