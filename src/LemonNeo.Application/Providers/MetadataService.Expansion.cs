using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

// Discovery is speculative. Only the caller that actually uses an ID may commit its siblings.
internal sealed record DiscoveredIdentity(ExternalMusicIdentity Group, Track Track, double Confidence);

internal sealed record IdentityExpansion(IReadOnlyList<DiscoveredIdentity> Candidates,
    IReadOnlyDictionary<string, string> Errors)
{
    public IEnumerable<ExternalMusicIdentity> Groups => Candidates.Select(c => c.Group);

    public Track ForSource(Track original, ExternalMusicId source, ExternalMusicIdentity? selected = null)
    {
        var matches = Groups.Where(group => group.Ids.Any(id =>
            MusicCacheIdentity.Normalize(id) == MusicCacheIdentity.Normalize(source))).ToArray();
        // A lyric result can identify a shared hash without knowing which recording supplied it.
        if (selected is null && matches.Length != 1) return original;
        var match = matches.FirstOrDefault(g => selected is null || g.IsSubsetOf(selected));
        return match is null ? original : Apply(original, match);
    }

    public static Track Apply(Track original, ExternalMusicIdentity group) => original with
    {
        ExternalIdentities = ExternalMusicIdentity.Enrich(original.ExternalIdentities, group.Ids)
    };
}

public sealed partial class MetadataService
{
    internal async Task<IdentityExpansion> ExpandAsync(Track track, IEnumerable<MusicIdScheme> requested,
        CancellationToken token, int limitPerSource = 1)
    {
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var added = new List<DiscoveredIdentity>();
        var schemes = requested.Distinct().ToArray();
        var targets = schemes.Select(s => s.Namespace).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var known = track.ExternalIds;
        var search = new List<string>();
        // Keep curated lists closed to new platforms. A precise lookup can still fill the
        // missing half of an existing recording (e.g. QQ song-mid -> song-id).
        var curated = IsCurated(track);
        foreach (var ns in targets)
        {
            token.ThrowIfCancellationRequested();
            var existing = known.Where(id => id.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase)).ToArray();
            if (existing.Any(id => schemes.Any(s => s.Accepts(id)))) continue;
            if (track.ExternalIdentities.Count(g => g.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase)) > 1)
                continue;
            var song = existing.FirstOrDefault(id => id.Kind?.ToLowerInvariant() is "song-mid" or "song-id");
            if (song is not null)
            {
                if (registry.Get(ns) is not ITrackLookupProvider) continue;
                try
                {
                    var detail = await trackLookup.GetTrackAsync(ns, song.Value, token);
                    if (detail is not null) Include(ns, detail, song);
                }
                catch (ProviderException e) { errors[ns] = e.Message; }
            }
            else if (!curated) search.Add(ns);
        }

        if (added.Count == 0 && search.Count > 0 && track.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name)))
        {
            var lookup = await LookupAsync(track, search, limitPerSource, minimumConfidence: AutomaticThreshold,
                cancellationToken: token);
            foreach (var error in lookup.SourceErrors) errors[error.Key] = error.Value;
            foreach (var match in lookup.Matches) Include(match.SourceNamespace, match.Track, confidence: match.Confidence);
        }
        return new IdentityExpansion(added, errors);

        void Include(string ns, Track candidate, ExternalMusicId? required = null, double confidence = 1)
        {
            foreach (var group in candidate.ExternalIdentities.Where(g =>
                         g.Namespace.Equals(ns, StringComparison.OrdinalIgnoreCase)))
            {
                if (required is not null && group.GetValue(required.Kind) != required.Value) continue;
                if (!group.Ids.Any(id => schemes.Any(s => s.Accepts(id))) ||
                    group.Ids.Any(id => string.IsNullOrWhiteSpace(id.Value) ||
                        known.Any(other => SameScheme(id, other) && id.Value != other.Value))) continue;
                var fresh = group.Ids.Where(id => !known.Any(other => SameScheme(id, other))).ToArray();
                if (fresh.Length != 0) added.Add(new(new ExternalMusicIdentity(fresh), candidate, confidence));
            }
        }
    }

    internal const double AutomaticThreshold = 0.90;

    internal static bool IsCurated(Track track) =>
        track.ExternalIds.Select(i => i.Namespace).Distinct(StringComparer.OrdinalIgnoreCase).Skip(1).Any();
}
