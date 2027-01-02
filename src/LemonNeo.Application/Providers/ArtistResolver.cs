using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

/// <summary>Resolves one catalogue artist from track credits without merging identities across providers.</summary>
public sealed class ArtistResolver(IProviderRegistry registry, TrackLookupService trackLookup)
{
    public async Task<MusicItemId?> ResolveArtistIdAsync(string name, IReadOnlyList<MusicItemId> trackIds,
        CancellationToken cancellationToken = default)
    {
        var ids = await FindLinkedArtistIdsAsync(name, trackIds, new(StringComparer.OrdinalIgnoreCase),
            cancellationToken);
        return ids is [var first, ..] ? first : null;
    }

    private static IEnumerable<MusicItemId> ArtistIds(Track track, string name) =>
        track.Artists.Where(a => string.Equals(a.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase))
            .Select(a => a.Id).OfType<MusicItemId>();

    public async Task<Artist?> ResolveArtistAsync(string name, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        // The chart groups by name, but each catalogue must agree on one artist ID.
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var direct = new List<MusicItemId>();
        foreach (var id in tracks.SelectMany(t => ArtistIds(t, name)))
            if (!TryCollect(id, known, direct)) return null;

        var artist = await FindArtistAsync(name, direct, cancellationToken);
        if (artist?.ArtworkUri is not null) return artist;

        var songs = tracks.SelectMany(trackLookup.CatalogCandidates);
        var fallback = await FindLinkedArtistIdsAsync(name, songs, known, cancellationToken);
        if (fallback is null) return null;
        var alternative = await FindArtistAsync(name, fallback, cancellationToken);
        return alternative?.ArtworkUri is not null ? alternative : artist ?? alternative;
    }

    // A second track or a duet may expose a namesake. Check the full sample before
    // choosing an ID for either catalogue navigation or a portrait.
    private async Task<List<MusicItemId>?> FindLinkedArtistIdsAsync(string name, IEnumerable<MusicItemId> songs,
        Dictionary<string, string> known, CancellationToken cancellationToken)
    {
        var ids = new List<MusicItemId>();
        foreach (var song in TrackLookupService.SelectCatalogTracks(songs))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (registry.Get(song.ProviderId) is not ICatalogProvider) continue;
            Track? match;
            try { match = await trackLookup.GetTrackAsync(song.ProviderId, song.RemoteId, cancellationToken); }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { continue; }
            catch (ProviderException error)
            {
                System.Diagnostics.Trace.WriteLine($"Artist credits {song.ProviderId}: {error.GetType().Name}");
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (match is null) continue;
            foreach (var id in ArtistIds(match, name))
            {
                if (!string.Equals(id.ProviderId, song.ProviderId, StringComparison.OrdinalIgnoreCase)) continue;
                if (!TryCollect(new MusicItemId(song.ProviderId, id.RemoteId), known, ids)) return null;
            }
        }
        cancellationToken.ThrowIfCancellationRequested();
        return ids;
    }

    private static bool TryCollect(MusicItemId id, Dictionary<string, string> known, List<MusicItemId> candidates)
    {
        if (known.TryGetValue(id.ProviderId, out var previous)) return previous == id.RemoteId;
        known.Add(id.ProviderId, id.RemoteId);
        candidates.Add(id);
        return true;
    }

    private async Task<Artist?> FindArtistAsync(string name, IReadOnlyList<MusicItemId> candidates,
        CancellationToken cancellationToken)
    {
        Artist? withoutArtwork = null;
        foreach (var id in candidates)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var provider = registry.Get(id.ProviderId);
            if (provider is not ICatalogProvider catalog) continue;
            Artist? artist;
            try { artist = await catalog.GetArtistAsync(id.RemoteId, cancellationToken); }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                System.Diagnostics.Trace.WriteLine($"Artist lookup {id.ProviderId}: {error.GetType().Name}");
                continue;
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (artist?.Id != new MusicItemId(provider.Id, id.RemoteId) ||
                !string.Equals(artist.Name.Trim(), name.Trim(), StringComparison.OrdinalIgnoreCase)) continue;
            if (artist.ArtworkUri is not null) return artist;
            withoutArtwork ??= artist;
        }
        return withoutArtwork;
    }
}
