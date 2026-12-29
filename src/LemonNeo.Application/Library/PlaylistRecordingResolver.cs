using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

/// <summary>Chooses one recording. Fields from different groups are never combined.</summary>
public sealed class PlaylistRecordingResolver(MetadataService? metadata = null)
{
    private static bool Accepts(IEditablePlaylistProvider provider, ExternalMusicId id) =>
        !string.IsNullOrWhiteSpace(id.Value) && provider.AcceptedPlaylistIdSchemes.Any(s => s.Accepts(id));

    private static ExternalMusicIdentity? Native(IEditablePlaylistProvider provider, Track track)
    {
        if (!track.Id.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase) ||
            provider.GetNativePlaylistId(track.Id.RemoteId) is not { } native) return null;

        // Prefer the complete group for this native ID. A shared hash alone must not choose an edition.
        var matches = track.ExternalIdentities.Where(group =>
            group.Ids.Any(id => MusicCacheIdentity.Normalize(id) == MusicCacheIdentity.Normalize(native))).ToArray();
        return matches.Length == 1 ? matches[0] : new ExternalMusicIdentity([native]);
    }

    public static IReadOnlyList<ExternalMusicIdentity> GetCandidates(IEditablePlaylistProvider provider, Track track)
    {
        var candidates = new List<ExternalMusicIdentity>();
        if (Native(provider, track) is { } native) candidates.Add(native);
        foreach (var group in track.ExternalIdentities)
        {
            if (!group.Namespace.Equals(provider.Id, StringComparison.OrdinalIgnoreCase)) continue;
            if (group.Ids.Any(id => Accepts(provider, id)))
            {
                if (!candidates.Contains(group)) candidates.Add(group);
            }
            else if ((group.GetValue("track-id") ?? group.GetValue(null)) is { } raw &&
                     provider.GetNativePlaylistId(raw) is { } id &&
                     !candidates.Any(candidate => candidate.Ids.Contains(id)))
                candidates.Add(new ExternalMusicIdentity([id]));
        }
        return candidates;
    }

    // Removal always addresses the native member returned by the playlist, never an alternative on the playing track.
    internal static ExternalMusicIdentity ForMember(IEditablePlaylistProvider provider, Track member) =>
        Native(provider, member) ?? throw new ProviderException("The playlist member has no valid native recording ID.");

    internal async Task<ExternalMusicIdentity> ResolveAsync(IEditablePlaylistProvider provider, Playlist playlist,
        Track track, ExternalMusicIdentity? preferred, CancellationToken cancellationToken)
    {
        var candidates = GetCandidates(provider, track);
        if (candidates.Count == 0)
            return ForMember(provider, await SearchAsync(provider, playlist, track, cancellationToken));
        if (preferred is not null && candidates.Count > 1)
        {
            if (preferred.Namespace.Equals(provider.Id, StringComparison.OrdinalIgnoreCase) &&
                preferred.GetValue("track-id") is { } raw && provider.GetNativePlaylistId(raw) is { } native)
                preferred = new ExternalMusicIdentity([native]);
            var exact = candidates.FirstOrDefault(preferred.Equals);
            if (exact is not null) return exact;
            var compatible = candidates.Where(group => preferred.IsSubsetOf(group) || group.IsSubsetOf(preferred))
                .Take(2).ToArray();
            if (compatible.Length == 1) return compatible[0];
        }
        return candidates[0];
    }

    private async Task<Track> SearchAsync(IEditablePlaylistProvider provider, Playlist playlist, Track track,
        CancellationToken cancellationToken)
    {
        var expanded = TrackMatchScorer.ExpandFeaturedCredits(track);
        if (expanded is not null)
        {
            var existing = playlist.Items.Select(item => item.Track)
                .Where(item => item.Id.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase));
            if (TrackMatchScorer.MatchFeaturedRecording(expanded, existing) is { } linked) return linked;
            if (metadata is not null)
            {
                var result = await metadata.LookupAsync(expanded, [provider.Id], 20, 0, expanded.Title,
                    cancellationToken, keepAll: true);
                var candidates = result.Matches.Select(match => match.Track)
                    .Where(item => item.Id.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase));
                if (TrackMatchScorer.MatchFeaturedRecording(expanded, candidates) is { } match) return match;
            }
        }
        if (metadata is null)
            throw new ProviderException($"Could not match '{track.Title}' to {provider.Descriptor.Name}.");
        var lookup = await metadata.LookupAsync(track, [provider.Id], 20, 0,
            cancellationToken: cancellationToken, keepAll: true);
        var matches = lookup.Matches
            .Where(match => match.SourceNamespace.Equals(provider.Id, StringComparison.OrdinalIgnoreCase) &&
                            match.Confidence >= MetadataService.BatchThreshold)
            .OrderByDescending(match => match.Confidence)
            .Select(match => match.Track);
        // A fuzzy match on a long title can otherwise silently lose a short guest credit.
        var best = expanded is null ? matches.FirstOrDefault() : TrackMatchScorer.MatchFeaturedRecording(track, matches);
        return best ?? throw new ProviderException($"Could not find '{track.Title}' on {provider.Descriptor.Name}.");
    }
}
