using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

public sealed partial class MetadataService(IProviderRegistry registry, TrackLookupService trackLookup)
{
    private const int MinimumSearchCandidates = 10;
    public const double BatchThreshold = 0.80;

    public static bool HasPlatformId(Track track, string ns) =>
        (track.Id.ProviderId.Equals(ns, StringComparison.OrdinalIgnoreCase) &&
         !string.IsNullOrWhiteSpace(track.Id.RemoteId)) ||
        track.ExternalIds.Any(id => ns.Equals(id.Namespace, StringComparison.OrdinalIgnoreCase) &&
                                    !string.IsNullOrWhiteSpace(id.Value));

    // Retain every returned candidate for review, including results below the automatic threshold.
    public Task<MetadataLookupResult> LookupMissingAsync(Track track, IReadOnlyList<string>? targets,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var platforms = targets is { Count: > 0 } ? targets : registry.Providers.SelectMany(GetSourceNamespaces);
        var missing = platforms.Where(ns => !HasPlatformId(track, ns)).Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // LookupAsync interprets an empty filter as all namespaces.
        return missing.Length == 0
            ? Task.FromResult(new MetadataLookupResult([], new Dictionary<string, string>()))
            : LookupAsync(track, missing, 20, 0, cancellationToken: cancellationToken, keepAll: true);
    }

    public static MetadataMatch[] BestPerSource(MetadataLookupResult result) =>
        result.Matches.Where(m => m.Confidence >= BatchThreshold).OrderByDescending(m => m.Confidence)
            .DistinctBy(m => m.SourceNamespace, StringComparer.OrdinalIgnoreCase).ToArray();

    public static IReadOnlyCollection<string> GetSourceNamespaces(IMusicProvider provider) =>
        provider is ISearchProvider scoped && provider is ICatalogProvider
            ? scoped.SearchNamespaces
            : [];

    public static string GetTrackSearchKeyword(Track track)
    {
        return string.Join(" ", new[] { track.Title }.Concat(track.Artists.Select(artist => artist.Name))
            .Select(TrackMatchScorer.SearchText).Where(s => s.Length > 0));
    }

    public async Task<MetadataLookupResult> LookupAsync(
        Track track,
        IReadOnlyList<string>? targetNamespaces = null,
        int limitPerSource = 3,
        double minimumConfidence = 0.8,
        string? searchKeyword = null,
        CancellationToken cancellationToken = default,
        bool keepAll = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var keyword = string.IsNullOrWhiteSpace(searchKeyword) ? GetTrackSearchKeyword(track) : searchKeyword.Trim();
        if (limitPerSource <= 0 || keyword.Length == 0) return new MetadataLookupResult([], errors);

        var sources = registry.Providers.SelectMany(provider => GetSourceNamespaces(provider)
            .Where(ns => !string.IsNullOrWhiteSpace(ns))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(ns => targetNamespaces is not { Count: > 0 } ||
                         targetNamespaces.Contains(ns, StringComparer.OrdinalIgnoreCase))
            .Select(ns => (Provider: provider, Namespace: ns)));
        var matches = new List<MetadataMatch>();
        foreach (var (provider, sourceNamespace) in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var request = new SearchRequest(keyword, Math.Max(MinimumSearchCandidates, limitPerSource), sourceNamespace);
                var results = await ((ISearchProvider)provider).SearchAsync(request, cancellationToken);
                foreach (var candidate in keepAll ? results.Tracks : results.Tracks.DistinctBy(candidate => candidate.Id))
                {
                    var (confidence, level) = TrackMatchScorer.Compare(track, candidate);
                    if (confidence >= minimumConfidence)
                        matches.Add(new MetadataMatch(provider.Id, sourceNamespace, candidate, confidence, level));
                }
            }
            catch (Exception exception) when (!cancellationToken.IsCancellationRequested)
            {
                errors[$"{provider.Id}/{sourceNamespace}"] = exception.Message;
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        return new MetadataLookupResult(
            (keepAll ? matches : matches.GroupBy(match => match.SourceNamespace, StringComparer.OrdinalIgnoreCase)
                .SelectMany(group => group.OrderByDescending(match => match.Confidence).Take(limitPerSource)))
                .OrderByDescending(match => match.Confidence)
                .ThenBy(match => match.SourceNamespace, StringComparer.OrdinalIgnoreCase)
                .ToArray(),
            errors);
    }

    public async Task<(Track Track, MetadataLookupResult Lookup)> MatchAndReplaceAsync(
        Track track,
        IReadOnlyList<string>? targetNamespaces,
        CancellationToken cancellationToken = default)
    {
        var candidates = await LookupMissingAsync(track, targetNamespaces, cancellationToken);
        var reliable = BestPerSource(candidates);
        var lookup = candidates with { Matches = reliable };
        var enriched = FillMissing(track, reliable);
        if (reliable.Length == 0) return (track, lookup);
        if (enriched.Album is { Id: null } album)
            enriched = enriched with { Album = await ResolveAlbumAsync(track.Album, album, reliable, cancellationToken) };
        return (enriched, lookup);
    }

    public static Track FillMissing(Track track, IEnumerable<MetadataMatch> selections)
    {
        var selected = selections.OrderByDescending(m => m.Confidence)
            .ThenBy(m => m.SourceNamespace, StringComparer.OrdinalIgnoreCase).ToArray();
        if (selected.Length == 0) return track;
        var best = selected[0].Track;
        var album = track.Album;
        if (best.Album is { } matched && !string.IsNullOrWhiteSpace(matched.Title))
        {
            if (album is null) album = matched;
            else if (string.IsNullOrWhiteSpace(album.Title))
                album = matched with { Id = album.Id ?? matched.Id };
            else if (album.Id is null && matched.Id is not null && SameAlbumTitle(album, matched))
                album = album with { Id = matched.Id };
        }

        var groups = track.ExternalIdentities.ToList();
        foreach (var match in selected)
        foreach (var group in match.Track.ExternalIdentities)
        {
            if (!match.SourceNamespace.Equals(group.Namespace, StringComparison.OrdinalIgnoreCase) ||
                group.Ids.Any(id => string.IsNullOrWhiteSpace(id.Value)) ||
                track.ExternalIdentities.Any(g => g.Namespace.Equals(group.Namespace, StringComparison.OrdinalIgnoreCase)))
                continue;
            if (!groups.Contains(group)) groups.Add(group);
        }

        return track with
        {
            Title = string.IsNullOrWhiteSpace(track.Title) ? best.Title : track.Title,
            Artists = track.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name)) ? track.Artists : best.Artists,
            Album = album,
            Duration = track.Duration is { Ticks: > 0 } ? track.Duration : best.Duration ?? track.Duration,
            ArtworkUri = track.ArtworkUri ?? best.ArtworkUri,
            ExternalIdentities = groups
        };
    }

    private async Task<AlbumRef?> ResolveAlbumAsync(AlbumRef? original, AlbumRef? matched,
        IReadOnlyList<MetadataMatch> reliable, CancellationToken cancellationToken)
    {
        if (matched is null || string.IsNullOrWhiteSpace(matched.Title)) return original;
        if (matched.Id is not null) return matched;
        if (original is { Id: { } originalId } && SameAlbumTitle(matched, original))
            return matched with { Id = originalId };

        foreach (var match in reliable)
        {
            if (match.Track.Album is not { } candidate || !SameAlbumTitle(matched, candidate)) continue;
            if (candidate.Id is { } candidateId) return matched with { Id = candidateId };
            if (registry.Get(match.MetadataProviderId) is not { } provider ||
                provider is not (ICatalogProvider and ITrackLookupProvider)) continue;

            var songIds = match.Track.ExternalIds.Where(id =>
                    string.Equals(id.Namespace, match.SourceNamespace, StringComparison.OrdinalIgnoreCase) &&
                    id.Kind is "song-mid" or "song-id")
                .OrderBy(id => id.Kind == "song-mid" ? 0 : 1);
            foreach (var songId in songIds)
            {
                try
                {
                    var track = await trackLookup.GetTrackAsync(provider.Id, songId.Value, cancellationToken);
                    if (track?.Album is { Id: { } id } album && SameAlbumTitle(matched, album))
                        return matched with { Id = id };
                }
                catch (ProviderException)
                {
                    // Keep the metadata match even when the source cannot resolve the album.
                }
            }
        }
        return matched;
    }

    private static bool SameAlbumTitle(AlbumRef left, AlbumRef right) =>
        left.Title.Trim().Equals(right.Title.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SameScheme(ExternalMusicId left, ExternalMusicId right)
    {
        return string.Equals(left.Namespace, right.Namespace, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase);
    }
}
