using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

public sealed class TrackLookupService(IProviderRegistry registry)
{
    private const int MaxCatalogTrackLookups = 4;

    public IReadOnlyList<MusicItemId> FindCatalogTracks(Track track) =>
        SelectCatalogTracks(CatalogCandidates(track)).ToArray();

    internal static IEnumerable<MusicItemId> SelectCatalogTracks(IEnumerable<MusicItemId> candidates) =>
        candidates.Distinct().Take(MaxCatalogTrackLookups);

    internal IEnumerable<MusicItemId> CatalogCandidates(Track track)
    {
        var primary = registry.Get(track.Id.ProviderId);
        if (primary is ICatalogProvider and ITrackLookupProvider && !string.IsNullOrWhiteSpace(track.Id.RemoteId))
            yield return new MusicItemId(primary.Id, track.Id.RemoteId);
        foreach (var candidate in FindLookupIds(track.ExternalIds, requireCatalog: true))
            yield return candidate.Id;
    }

    internal IEnumerable<(MusicItemId Id, ExternalMusicId Source)> FindLookupIds(
        IReadOnlyList<ExternalMusicId> ids, bool requireCatalog)
    {
        if (ids.Count == 0) yield break;
        foreach (var provider in registry.Providers)
        {
            if (provider is not ITrackLookupProvider lookup || (requireCatalog && provider is not ICatalogProvider))
                continue;
            MusicIdScheme[] schemes;
            try
            {
                // Materialize plugin-owned collections here so a failed enumerator stays isolated.
                schemes = lookup.AcceptedTrackIdSchemes.ToArray();
            }
            catch (Exception error)
            {
                System.Diagnostics.Trace.TraceWarning("Track lookup schemes for {0} failed: {1}",
                    provider.Id, error.GetType().Name);
                continue;
            }
            foreach (var scheme in schemes)
            foreach (var id in ids)
            {
                if (scheme is null || !scheme.Accepts(id) || string.IsNullOrWhiteSpace(id.Value)) continue;
                string? native;
                try { native = lookup.GetTrackLookupId(id); }
                catch (Exception error)
                {
                    System.Diagnostics.Trace.TraceWarning("Track ID conversion for {0} failed: {1}",
                        provider.Id, error.GetType().Name);
                    continue;
                }
                if (!string.IsNullOrWhiteSpace(native)) yield return (new MusicItemId(provider.Id, native), id);
            }
        }
    }

    public async Task<Track?> GetTrackAsync(
        string providerId,
        string trackId,
        CancellationToken cancellationToken = default)
    {
        var provider = registry.Get(providerId)
                       ?? throw new ProviderException($"Provider '{providerId}' was not found.");
        if (provider is not ITrackLookupProvider lookupProvider)
            throw new ProviderException($"Provider '{providerId}' does not support track lookup by ID.");

        Track? track;
        try
        {
            track = await lookupProvider.GetTrackAsync(trackId, cancellationToken);
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not ProviderException)
        {
            throw new ProviderException(
                $"Could not retrieve track '{trackId}' from provider '{providerId}'.",
                exception);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (track is not null &&
            (!string.Equals(track.Id.ProviderId, provider.Id, StringComparison.OrdinalIgnoreCase) ||
             track.Id.RemoteId != trackId))
            throw new ProviderException(
                $"Provider '{providerId}' returned '{track.Id}' for requested track '{trackId}'.");

        return track;
    }
}
