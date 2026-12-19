using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Lyrics;

public sealed partial class LyricsService
{
    // Only schedule keyword searches. Known IDs, explicit searches and document ranking are independent.
    private static bool IsDeferredSource(string ns) =>
        ns.Equals(MusicIdNamespaces.NeteaseMusic, StringComparison.OrdinalIgnoreCase);

    private async Task<Candidate?> DiscoverAsync(Track track, MusicIdScheme[] schemes,
        HashSet<ExternalMusicId> attempted, Dictionary<string, string> errors, CancellationToken token)
    {
        var completion = await metadata.CompleteKnownIdsAsync(track, schemes, token);
        foreach (var error in completion.Errors) errors[$"metadata/{error.Key}"] = error.Value;
        var exact = completion.Groups.SelectMany(g => g.Ids)
            .Where(id => schemes.Any(s => s.Accepts(id)) && attempted.Add(MusicCacheIdentity.Normalize(id)))
            .Select(id => new LyricsMatch(track, id, 1)).ToArray();
        if (await ResolveAsync(exact, errors, token, track.Duration) is { } completed) return completed;

        if (!track.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name))) return null;
        var sources = registry.Providers.SelectMany(MetadataService.GetSourceNamespaces)
            .Intersect(schemes.Select(s => s.Namespace), StringComparer.OrdinalIgnoreCase)
            .Except(track.ExternalIds.Where(id => schemes.Any(s => s.Accepts(id)))
                .Select(id => id.Namespace), StringComparer.OrdinalIgnoreCase)
            .GroupBy(IsDeferredSource).OrderBy(g => g.Key);

        foreach (var batch in sources)
        {
            var platforms = batch.ToArray();
            var matches = await SearchBatchAsync(platforms, null);
            if (matches.Count == 0 && !string.IsNullOrWhiteSpace(track.Title))
            {
                var retry = ReversedFileMetadata(track) is { } reversed
                    ? MetadataService.GetTrackSearchKeyword(reversed) : TrackMatchScorer.SearchText(track.Title);
                if (retry != MetadataService.GetTrackSearchKeyword(track))
                    matches = await SearchBatchAsync(platforms, retry);
            }

            for (var attempt = 0; attempt < AutomaticAttempts && matches.Count > 0; attempt++)
            {
                var round = matches.Where(m => m.Confidence == matches[0].Confidence)
                    .DistinctBy(m => m.Id.Namespace, StringComparer.OrdinalIgnoreCase).ToArray();
                foreach (var match in round)
                {
                    matches.Remove(match);
                    attempted.Add(MusicCacheIdentity.Normalize(match.Id));
                }
                if (await ResolveAsync(round, errors, token, track.Duration) is { } chosen) return chosen;
            }
        }
        return null;

        async Task<List<LyricsMatch>> SearchBatchAsync(string[] platforms, string? keyword)
        {
            var results = await Task.WhenAll(platforms.Select(ns => metadata.LookupAsync(track, [ns],
                limitPerSource: keyword is null ? AutomaticAttempts : 15,
                minimumConfidence: keyword is null ? MetadataService.AutomaticThreshold : 0,
                searchKeyword: keyword, cancellationToken: token)));
            foreach (var error in results.SelectMany(r => r.SourceErrors))
                errors[$"metadata/{error.Key}"] = error.Value;
            var matches = results.SelectMany(r => r.Matches)
                .SelectMany(m => Sources(m.Track, schemes, m.Confidence)
                    .Where(hit => hit.Id.Namespace.Equals(m.SourceNamespace, StringComparison.OrdinalIgnoreCase)))
                .Where(m => !attempted.Contains(MusicCacheIdentity.Normalize(m.Id))).ToArray();
            return Ranked(keyword is null ? matches : ScoreFileOrder(track, matches))
                .Where(m => m.Confidence >= MetadataService.AutomaticThreshold).ToList();
        }
    }
}
