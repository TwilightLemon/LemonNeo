using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

public sealed partial class MetadataService(IProviderRegistry registry, TrackLookupService trackLookup,
    SearchService searchService)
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

    public IReadOnlyList<string> GetSourceNamespaces(IMusicProvider provider) =>
        provider is ICatalogProvider ? searchService.GetNamespaces(provider) : [];

    /// <summary>Prefer searchable namespaces for which playback is available.</summary>
    public IReadOnlyList<(string Namespace, bool Selected)> GetSources(IPlaybackSourceProviderRegistry playbackSources)
    {
        var names = registry.Providers.SelectMany(GetSourceNamespaces)
            .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        var supported = playbackSources.Sources
            .SelectMany(source => source.AcceptedIdSchemes.Select(s => s.Namespace).Append(source.ProviderId))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        var any = names.Any(supported.Contains);
        return names.OrderByDescending(supported.Contains).ThenBy(ns => ns, StringComparer.OrdinalIgnoreCase)
            .Select(ns => (ns, !any || supported.Contains(ns))).ToArray();
    }

    private static string? GetUnstructuredTitle(Track track)
    {
        var path = track.ExternalIds.FirstOrDefault(id =>
            id.Namespace == MusicIdNamespaces.File && id.Kind == "path")?.Value;
        if (string.IsNullOrWhiteSpace(path)) return null;
        var stem = Path.GetFileNameWithoutExtension(path);
        if (string.IsNullOrWhiteSpace(stem)) return null;
        // A missing title falls back to the whole stem. Avoid appending an artist already in it.
        if (!track.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name))) return stem;
        if (track.Title != stem) return null;
        return track.Artists.All(a => !string.IsNullOrWhiteSpace(a.Name) &&
            stem.Contains(a.Name, StringComparison.OrdinalIgnoreCase)) ? stem : null;
    }

    public static string GetTrackSearchKeyword(Track track)
    {
        if (GetUnstructuredTitle(track) is { } text) return text;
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

        var unstructured = GetUnstructuredTitle(track);
        var sources = registry.Providers.SelectMany(provider => GetSourceNamespaces(provider)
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
                    var (confidence, level) = TrackMatchScorer.Compare(track, candidate, unstructured);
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

    public static bool HasLocalFile(Track track) =>
        track.Id.ProviderId.Equals("local", StringComparison.OrdinalIgnoreCase) ||
        track.ExternalIds.Any(id => id.Namespace == MusicIdNamespaces.File && id.Kind == "path");

    public static Track ApplyMetadata(Track original, Track candidate, bool replace)
    {
        var album = original.Album;
        if (candidate.Album is { } matched && !string.IsNullOrWhiteSpace(matched.Title))
        {
            if (album is not null && SameAlbumTitle(album, matched))
                album = (replace ? matched : album) with { Id = album.Id ?? matched.Id };
            else if (replace || string.IsNullOrWhiteSpace(album?.Title))
                album = matched;
        }

        return original with
        {
            Title = (replace || string.IsNullOrWhiteSpace(original.Title)) && !string.IsNullOrWhiteSpace(candidate.Title)
                ? candidate.Title : original.Title,
            Artists = (replace || !original.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name))) &&
                candidate.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name)) ? candidate.Artists : original.Artists,
            Album = album,
            Duration = !HasLocalFile(original) && (replace || original.Duration is not { Ticks: > 0 }) &&
                candidate.Duration is { Ticks: > 0 } ? candidate.Duration : original.Duration,
            ArtworkUri = replace ? candidate.ArtworkUri ?? original.ArtworkUri : original.ArtworkUri ?? candidate.ArtworkUri
        };
    }

    // Title and artist together supply 75 points. Weaker originals may contain only a filename.
    public static Track ApplyBatchMetadata(Track original, Track candidate) =>
        ApplyMetadata(original, candidate, TrackMatchScorer.Completeness(original) < 75);

    private static bool IsSourceIdentity(MetadataMatch match, ExternalMusicIdentity group) =>
        match.SourceNamespace.Equals(group.Namespace, StringComparison.OrdinalIgnoreCase) &&
        group.Ids.All(id => !string.IsNullOrWhiteSpace(id.Value));

    public static bool HasSourceIdentity(MetadataMatch match) =>
        match.Track.ExternalIdentities.Any(group => IsSourceIdentity(match, group));

    // Confidence controls recommendations only. Reviewers may explicitly select any valid group.
    public static Track AddSelectedIdentities(Track track, IEnumerable<MetadataMatch> selections)
    {
        var groups = track.ExternalIdentities.ToList();
        foreach (var match in selections.DistinctBy(m => m.SourceNamespace, StringComparer.OrdinalIgnoreCase))
        {
            if (HasPlatformId(track, match.SourceNamespace)) continue;
            foreach (var group in match.Track.ExternalIdentities)
                if (IsSourceIdentity(match, group) && !groups.Contains(group)) groups.Add(group);
        }
        return track with { ExternalIdentities = groups };
    }

    private static bool SameAlbumTitle(AlbumRef left, AlbumRef right) =>
        left.Title.Trim().Equals(right.Title.Trim(), StringComparison.OrdinalIgnoreCase);

    private static bool SameScheme(ExternalMusicId left, ExternalMusicId right)
    {
        return string.Equals(left.Namespace, right.Namespace, StringComparison.OrdinalIgnoreCase) &&
               string.Equals(left.Kind, right.Kind, StringComparison.OrdinalIgnoreCase);
    }
}
