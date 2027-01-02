using System.Runtime.CompilerServices;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Providers;

/// <summary>Routes exact IDs to providers in declaration order, preferring the platform owner.</summary>
public sealed class TrackLookupService(IProviderRegistry registry, ILogger<TrackLookupService> logger)
{
    private const int MaxCatalogTracks = 4;

    public IReadOnlyList<ExternalMusicId> FindCatalogTracks(Track track) =>
        CatalogCandidates(track).Take(MaxCatalogTracks).ToArray();

    internal IEnumerable<ExternalMusicId> CatalogCandidates(Track track)
    {
        var native = MusicCacheIdentity.FromTrackId(track.Id);
        return Candidates([.. track.ExternalIds, native], true)
            .Select(c => c.Id).DistinctBy(MusicCacheIdentity.Normalize);
    }

    private IEnumerable<(IMusicProvider Provider, ITrackLookupProvider Lookup, ExternalMusicId Id)> Candidates(
        IReadOnlyList<ExternalMusicId> ids, bool catalog)
    {
        if (ids.Count == 0) yield break;
        foreach (var provider in registry.Providers
                     .OrderByDescending(p => ids.Any(id => p.Id.Equals(id.Namespace, StringComparison.OrdinalIgnoreCase)))
                     .ThenBy(p => p.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (provider is not ITrackLookupProvider lookup || catalog && provider is not ICatalogProvider) continue;
            MusicIdScheme[] schemes;
            try { schemes = lookup.AcceptedIdSchemes.ToArray(); }
            catch (Exception error)
            {
                logger.LogWarning(error, "Could not read lookup schemes from {Provider}", provider.Id);
                continue;
            }

            foreach (var scheme in schemes.Distinct())
            foreach (var id in ids)
            {
                if (scheme is null || !scheme.Accepts(id) || string.IsNullOrWhiteSpace(id.Value)) continue;
                yield return (provider, lookup, id);
            }
        }
    }

    private static bool Matches(Track track, ExternalMusicId id)
    {
        var expected = MusicCacheIdentity.Normalize(id);
        return MusicCacheIdentity.Normalize(MusicCacheIdentity.FromTrackId(track.Id)) == expected ||
               track.ExternalIds.Any(other => MusicCacheIdentity.Normalize(other) == expected);
    }

    internal async IAsyncEnumerable<(Track Track, ExternalMusicId Id)> LookupAsync(
        IReadOnlyList<ExternalMusicId> ids, bool catalog,
        [EnumeratorCancellation] CancellationToken token, Action<string>? failed = null)
    {
        token.ThrowIfCancellationRequested();
        // Skip redundant native lookups only for the provider that already supplied the recording.
        var resolved = new HashSet<(string Provider, ExternalMusicId Id)>();
        foreach (var (provider, lookup, id) in Candidates(ids, catalog))
        {
            token.ThrowIfCancellationRequested();
            if (catalog && resolved.Contains((provider.Id, MusicCacheIdentity.Normalize(id)))) continue;
            Track? track;
            try
            {
                track = await lookup.GetTrackAsync(id, token).WaitAsync(token);
                token.ThrowIfCancellationRequested();
                if (track is null) continue;
                if (!provider.Id.Equals(track.Id.ProviderId, StringComparison.OrdinalIgnoreCase) ||
                    !Matches(track, id))
                    throw new InvalidDataException("The returned track does not contain the requested identifier.");
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                token.ThrowIfCancellationRequested();
                logger.LogWarning(error, "Track lookup failed for {Provider} using {Namespace}/{Kind}",
                    provider.Id, id.Namespace, id.Kind);
                failed?.Invoke(error.Message);
                continue;
            }
            if (catalog)
                resolved.Add((provider.Id, MusicCacheIdentity.Normalize(MusicCacheIdentity.FromTrackId(track.Id))));
            yield return (track, id);
        }
    }

    internal async IAsyncEnumerable<Track> CatalogTracksAsync(IEnumerable<ExternalMusicId> ids,
        [EnumeratorCancellation] CancellationToken token)
    {
        var sample = ids.DistinctBy(MusicCacheIdentity.Normalize).Take(MaxCatalogTracks).ToArray();
        await foreach (var (track, _) in LookupAsync(sample, true, token))
            yield return track;
    }

    public async Task<MusicItemId?> ResolveAlbumAsync(string title, IEnumerable<ExternalMusicId> ids,
        CancellationToken token)
    {
        await foreach (var track in CatalogTracksAsync(ids, token))
            if (track.Album is { Id: { } id } album && registry.Get(id.ProviderId) is ICatalogProvider &&
                title.Trim().Equals(album.Title.Trim(), StringComparison.OrdinalIgnoreCase)) return id;
        return null;
    }
}
