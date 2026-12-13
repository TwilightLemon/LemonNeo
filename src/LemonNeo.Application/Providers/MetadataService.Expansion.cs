using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

// Discovery is speculative. Only the caller that actually uses an ID may commit its siblings.
internal sealed record IdentityExpansion(IReadOnlyList<ExternalMusicId> Ids, IReadOnlyDictionary<string, string> Errors)
{
    public Track ForSource(Track original, ExternalMusicId source)
    {
        if (!Ids.Any(id => MusicCacheIdentity.Normalize(id) == MusicCacheIdentity.Normalize(source))) return original;
        return original with
        {
            ExternalIds = [.. original.ExternalIds, .. Ids.Where(id =>
                id.Namespace.Equals(source.Namespace, StringComparison.OrdinalIgnoreCase))]
        };
    }
}

public sealed partial class MetadataService
{
    internal async Task<IdentityExpansion> ExpandAsync(Track track, IEnumerable<MusicIdScheme> requested,
        CancellationToken token)
    {
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var added = new List<ExternalMusicId>();
        var schemes = requested.Distinct().ToArray();
        var targets = schemes.Select(s => s.Namespace).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var known = track.ExternalIds;
        var search = new List<string>();
        // Keep curated lists closed to new platforms. A precise lookup can still fill the
        // missing half of an existing recording (e.g. QQ song-mid -> song-id).
        var curated = known.Select(i => i.Namespace).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
        foreach (var ns in targets)
        {
            token.ThrowIfCancellationRequested();
            var existing = known.Where(id => id.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (existing.Any(id => schemes.Any(s => s.Accepts(id)))) continue;
            var song = existing.FirstOrDefault(id => id.Kind?.ToLowerInvariant() is "song-mid" or "song-id");
            if (song is not null)
            {
                if (registry.Get(ns) is not ITrackLookupProvider) continue;
                try
                {
                    var detail = await trackLookup.GetTrackAsync(ns, song.Value, token);
                    if (detail is not null && detail.ExternalIds.Any(id =>
                            MusicCacheIdentity.Normalize(song) == MusicCacheIdentity.Normalize(id)))
                        Include(ns, detail);
                }
                catch (ProviderException e) { errors[ns] = e.Message; }
            }
            else if (!curated) search.Add(ns);
        }

        if (added.Count == 0 && search.Count > 0 && track.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name)))
        {
            var lookup = await LookupAsync(track, search, limitPerSource: 1, minimumConfidence: 0.90,
                cancellationToken: token);
            foreach (var error in lookup.SourceErrors) errors[error.Key] = error.Value;
            foreach (var match in lookup.Matches) Include(match.SourceNamespace, match.Track);
        }
        return new IdentityExpansion(added, errors);

        void Include(string ns, Track candidate)
        {
            var ids = candidate.ExternalIds.Where(id => id.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase)
                && !string.IsNullOrWhiteSpace(id.Value)).DistinctBy(MusicCacheIdentity.Normalize).ToArray();
            if (!ids.Any(id => schemes.Any(s => s.Accepts(id))) ||
                ids.Any(id => ids.Concat(known).Any(other => SameScheme(id, other) && id.Value != other.Value))) return;
            added.AddRange(ids.Where(id => !known.Any(other => SameScheme(id, other))));
        }
    }
}
