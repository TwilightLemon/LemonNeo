using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Providers;

/// <summary>Resolve credits before attempting a name search. Never merge identities across catalogues.</summary>
public sealed class ArtistResolver(IProviderRegistry registry, TrackLookupService lookup, ILogger<ArtistResolver> logger)
{
    public Task<Artist?> ResolveLinkedArtistAsync(string name, IReadOnlyList<ExternalMusicId> ids,
        CancellationToken token = default) => ResolveAsync(name, [], ids, token);

    public Task<Artist?> ResolveArtistAsync(string name, IReadOnlyList<Track> tracks,
        CancellationToken token = default) =>
        ResolveAsync(name, tracks, tracks.Where(t => !Credits(t, name).Any(id =>
            registry.Get(id.ProviderId) is ICatalogProvider)).SelectMany(lookup.CatalogCandidates), token);

    private static bool Matches(string left, string right) =>
        string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<MusicItemId> Credits(Track track, string name) =>
        track.Artists.Where(a => Matches(a.Name, name)).Select(a => a.Id).OfType<MusicItemId>();

    private async Task<Artist?> ResolveAsync(string name, IReadOnlyList<Track> tracks,
        IEnumerable<ExternalMusicId> songs, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (string.IsNullOrWhiteSpace(name)) return null;
        var ids = tracks.SelectMany(t => Credits(t, name)).ToHashSet();
        await foreach (var song in lookup.CatalogTracksAsync(songs, token))
            foreach (var id in Credits(song, name))
                if (Matches(id.ProviderId, song.Id.ProviderId)) ids.Add(id);

        var groups = ids.GroupBy(id => id.ProviderId, StringComparer.OrdinalIgnoreCase).ToArray();
        if (groups.Any(g => g.Select(id => id.RemoteId).Distinct().Skip(1).Any())) return null;
        foreach (var group in groups)
        {
            var provider = registry.Get(group.Key);
            if (provider is not ICatalogProvider catalog) continue;
            var id = group.First();
            try
            {
                var artist = await catalog.GetArtistAsync(id.RemoteId, token);
                token.ThrowIfCancellationRequested();
                if (artist?.Id == new MusicItemId(provider.Id, id.RemoteId) && Matches(artist.Name, name) &&
                    Accept(provider, artist)) return artist;
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(error, "Artist lookup failed for {Provider}", provider.Id);
            }
        }

        // An explicit credit must never be replaced by an unrelated name search.
        if (ids.Count != 0) return null;
        foreach (var provider in registry.Providers)
        {
            if (provider is not ICatalogProvider catalog) continue;
            try
            {
                var results = await catalog.SearchArtistsAsync(new SearchRequest(name, Limit: 5), token);
                token.ThrowIfCancellationRequested();
                var candidates = results.Where(artist => artist.Id.ProviderId == provider.Id &&
                    Matches(artist.Name, name) && Accept(provider, artist)).DistinctBy(a => a.Id).ToArray();
                if (candidates.Length == 1)
                {
                    var detail = await catalog.GetArtistAsync(candidates[0].Id.RemoteId, token);
                    token.ThrowIfCancellationRequested();
                    if (detail?.Id == candidates[0].Id && Matches(detail.Name, name) && Accept(provider, detail))
                        return detail;
                }
            }
            catch (Exception error) when (!token.IsCancellationRequested)
            {
                logger.LogWarning(error, "Artist search failed for {Provider}", provider.Id);
            }
        }
        token.ThrowIfCancellationRequested();
        return null;
    }

    private static bool Accept(IMusicProvider provider, Artist artist) =>
        provider is not IAutomaticArtistFilter policy || policy.AcceptArtist(artist);
}
