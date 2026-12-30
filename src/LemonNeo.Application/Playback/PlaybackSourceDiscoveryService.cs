using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

public sealed record PlaybackSourceCandidate(
    string ProviderId,
    Track Track,
    PlaybackSource Source,
    ExternalMusicId SourceId,
    string ResolutionMethod,
    bool IsCached = false)
{
    public required ExternalMusicIdentity Identity { get; init; }
    public Track? ExpandedTrack { get; init; }
}

public sealed record PlaybackSourceDiscoveryResult(
    IReadOnlyList<PlaybackSourceCandidate> Candidates,
    IReadOnlyDictionary<string, string> ProviderErrors,
    Track? UpdatedTrack = null);

public sealed class PlaybackSourceDiscoveryService(
    IPlaybackSourceProviderRegistry playbackSources,
    MetadataService metadataService,
    PlaybackAudioCache audioCache)
{
    private static readonly MusicIdScheme LocalFileScheme = new(MusicIdNamespaces.File, "path");

    public Task<PlaybackSourceDiscoveryResult> InspectAsync(Track track, PlaybackRequest? request = null,
        CancellationToken cancellationToken = default) =>
        DiscoverAsync(track, request ?? new(), cancellationToken, true, null, inspect: true);

    public Task<PlaybackSourceDiscoveryResult> FindAsync(
        Track track, PlaybackRequest? request = null, CancellationToken cancellationToken = default,
        bool expandMetadata = true, Task? allowNetwork = null) =>
        DiscoverAsync(track, request ?? new(), cancellationToken, expandMetadata, allowNetwork, inspect: false);

    private async Task<PlaybackSourceDiscoveryResult> DiscoverAsync(Track track, PlaybackRequest request,
        CancellationToken cancellationToken, bool expandMetadata, Task? allowNetwork, bool inspect)
    {
        var search = StartSearch(track, request, cancellationToken, allowNetwork);
        var candidates = new List<PlaybackSourceCandidate>();
        await foreach (var (candidate, _) in search.CandidatesAsync(
            inspect ? SearchMode.Inspect : SearchMode.Find, expandMetadata))
        {
            candidates.Add(candidate);
            if (!inspect) break;
        }
        return new(candidates, search.Errors, candidates.FirstOrDefault()?.ExpandedTrack ?? track);
    }

    internal Search StartSearch(Track track, PlaybackRequest request, CancellationToken token, Task? allowNetwork) =>
        new(track, request, playbackSources.Sources.Where(p => request.RequiredSourceProviderId is null ||
            string.Equals(p.ProviderId, request.RequiredSourceProviderId, StringComparison.OrdinalIgnoreCase)).ToArray(),
            metadataService, audioCache, token, allowNetwork);

    private static IEnumerable<SourceIdentity> GetIdentities(Track track)
    {
        var native = MusicCacheIdentity.FromTrackId(track.Id);
        if (!track.ExternalIds.Any(id => MusicCacheIdentity.Normalize(id) == MusicCacheIdentity.Normalize(native)))
            yield return new SourceIdentity(native, new ExternalMusicIdentity([native]), track, "provider-native-id");
        foreach (var group in track.ExternalIdentities)
        foreach (var id in group.Ids)
            yield return new SourceIdentity(id, group, track, $"declared-id:{id.Namespace}/{id.Kind}");
    }

    private sealed record SourceIdentity(ExternalMusicId Id, ExternalMusicIdentity Group, Track Track, string Method)
    {
        public bool Matches(PlaybackSourceCandidate candidate) => Id == candidate.SourceId && Group.Equals(candidate.Identity);
    }

    internal enum SearchMode { Playback, Find, Inspect }

    // Each consumer owns one search. Resuming after a bad URL continues at the next candidate.
    internal sealed class Search(Track track, PlaybackRequest request, PlaybackSourceProviderRegistration[] providers,
        MetadataService metadata, PlaybackAudioCache cache, CancellationToken token, Task? allowNetwork)
    {
        private readonly HashSet<(ExternalMusicIdentity, string, AudioQuality)> _attempts = [];
        private readonly HashSet<(ExternalMusicId, AudioQuality)> _cacheChecks = [];
        private readonly List<PlaybackSourceCandidate> _deferred = [];
        private readonly List<PlaybackSourceCandidate> _failedOpens = [];
        public Dictionary<string, string> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);

        public void FailedOpen(PlaybackSourceCandidate candidate)
        {
            _failedOpens.Add(candidate);
            _deferred.RemoveAll(c => SameResource(c, candidate));
        }

        // Both the service and the decoder can reveal a lower tier than requested.
        public void Defer(PlaybackSourceCandidate candidate)
        {
            var previous = _deferred.FindIndex(c => SameResource(c, candidate));
            if (previous < 0) _deferred.Add(candidate);
            else _deferred[previous] = candidate;
        }

        // A service can return the same link at several tiers. Different headers or
        // recording groups may grant different access, even when the URL is identical.
        private static bool SameResource(PlaybackSourceCandidate a, PlaybackSourceCandidate b) =>
            a.ProviderId == b.ProviderId && a.Identity.Equals(b.Identity) && a.SourceId == b.SourceId &&
            (a.Source, b.Source) switch
            {
                (HttpPlaybackSource left, HttpPlaybackSource right) => left.Uri == right.Uri &&
                    left.Headers.Count == right.Headers.Count &&
                    left.Headers.All(h => right.Headers.TryGetValue(h.Key, out var value) && h.Value == value),
                (FilePlaybackSource left, FilePlaybackSource right) => left.Path == right.Path,
                _ => false
            };

        public async IAsyncEnumerable<(PlaybackSourceCandidate Candidate, AudioQuality? Target)> CandidatesAsync(
            SearchMode mode, bool expandMetadata = true)
        {
            var inspect = mode == SearchMode.Inspect;
            token.ThrowIfCancellationRequested();
            var known = GetIdentities(track).Where(identity =>
                (request.RequiredSourceId is null ||
                 MusicCacheIdentity.Normalize(identity.Id) == MusicCacheIdentity.Normalize(request.RequiredSourceId)) &&
                (request.RequiredIdentity is null || request.RequiredIdentity.Equals(identity.Group))).ToList();
            var files = known.Where(i => LocalFileScheme.Accepts(i.Id)).ToArray();
            if (files.Length > 0 && (request.RequiredSourceProviderId is null ||
                request.RequiredSourceProviderId.Equals("local", StringComparison.OrdinalIgnoreCase)))
            {
                var file = files.FirstOrDefault(i => File.Exists(i.Id.Value))
                    ?? throw new PlaybackSourceUnavailableException(
                        $"Local file not found: {files[0].Id.Value}. Remove the file binding in track details to use other sources.");
                yield return (new PlaybackSourceCandidate("local", track, new FilePlaybackSource(file.Id.Value),
                    file.Id, file.Method) { Identity = file.Group }, null);
                if (!inspect) yield break;
                expandMetadata = false;
            }

            known.RemoveAll(i => LocalFileScheme.Accepts(i.Id));
            await foreach (var item in EnumerateAsync(known, mode))
            {
                yield return item;
                if (inspect) expandMetadata = false;
            }
            if (!expandMetadata || request.RequiredSourceId is not null || request.RequiredIdentity is not null)
                yield break;

            var schemes = providers.SelectMany(p => p.AcceptedIdSchemes).ToArray();
            if (schemes.Length == 0) yield break;
            if (allowNetwork is not null) await allowNetwork.WaitAsync(token);
            var expansion = await metadata.ExpandAsync(track, schemes, token);
            foreach (var error in expansion.Errors) Errors[$"metadata/{error.Key}"] = error.Value;
            var extra = expansion.Groups.SelectMany(group =>
                GetIdentities(IdentityExpansion.Apply(track, group)).Where(i => group.Ids.Contains(i.Id)))
                .Where(i => ProvidersFor(i).Any())
                .Select(i => i with { Method = $"metadata-match:{i.Id.Namespace}" }).ToArray();
            await foreach (var (candidate, target) in EnumerateAsync(extra, mode))
            {
                var updated = expansion.ForSource(track, candidate.SourceId, candidate.Identity);
                yield return (candidate with { ExpandedTrack = updated }, target);
            }
        }

        private IEnumerable<PlaybackSourceProviderRegistration> ProvidersFor(SourceIdentity identity) =>
            providers.Where(p => p.PlaybackProvider.PrimaryIdScheme.Accepts(identity.Id));

        private async IAsyncEnumerable<(PlaybackSourceCandidate Candidate, AudioQuality? Target)> EnumerateAsync(
            IReadOnlyList<SourceIdentity> identities, SearchMode mode)
        {
            var inspect = mode == SearchMode.Inspect;
            var qualities = AudioQualities.SearchOrder(request.Quality).ToArray();
            // Inspection lists a single choice per recording ID without opening audio streams.
            var listed = new HashSet<(ExternalMusicIdentity, ExternalMusicId)>();
            if (request.PreferCachedResources)
                foreach (var quality in qualities)
                foreach (var identity in identities)
                {
                    if (listed.Contains((identity.Group, identity.Id))) continue;
                    if (await CachedAsync(identity, quality) is not { } cached) continue;
                    yield return (cached, quality);
                    if (inspect) listed.Add((identity.Group, identity.Id));
                }

            foreach (var quality in qualities)
            foreach (var identity in identities)
            {
                token.ThrowIfCancellationRequested();
                var key = (identity.Group, identity.Id);
                if (listed.Contains(key)) continue;
                if (!request.PreferCachedResources && await CachedAsync(identity, quality) is { } cached)
                {
                    yield return (cached, quality);
                    if (inspect) listed.Add(key);
                }
                while (!listed.Contains(key) && TakeDeferred(identity, quality) is { } retained)
                {
                    yield return (retained, quality);
                    if (inspect) listed.Add(key);
                }
                foreach (var provider in ProvidersFor(identity))
                {
                    if (listed.Contains(key)) break;
                    if (!_attempts.Add((identity.Group, provider.ProviderId, quality))) continue;
                    var candidate = await ResolveAsync(identity, provider, quality);
                    if (candidate is null) continue;
                    // During playback let the decoder measure an unknown tier before advancing.
                    if (candidate.Source.Quality < quality ||
                        (candidate.Source.Quality is null && mode != SearchMode.Playback))
                    {
                        Defer(candidate);
                        continue;
                    }
                    yield return (candidate, quality);
                    if (inspect) listed.Add(key);
                }
            }

            foreach (var identity in identities)
                while (!listed.Contains((identity.Group, identity.Id)) && TakeDeferred(identity, null) is { } unknown)
                {
                    yield return (unknown, null);
                    if (inspect) listed.Add((identity.Group, identity.Id));
                }
        }

        private PlaybackSourceCandidate? TakeDeferred(SourceIdentity identity, AudioQuality? target)
        {
            _deferred.RemoveAll(c => c.Source is HttpPlaybackSource http && http.ExpiresAt <= DateTimeOffset.UtcNow);
            var index = _deferred.FindIndex(c => identity.Matches(c) &&
                (target is null ? c.Source.Quality is null : c.Source.Quality >= target));
            if (index < 0) return null;
            var retained = _deferred[index];
            _deferred.RemoveAt(index);
            return retained;
        }

        private async Task<PlaybackSourceCandidate?> CachedAsync(SourceIdentity identity, AudioQuality quality)
        {
            token.ThrowIfCancellationRequested();
            var provider = ProvidersFor(identity).FirstOrDefault();
            if (request.RequiredSourceProviderId is not null && request.RequiredSourceId is null && provider is null)
                return null;
            if (!_cacheChecks.Add((identity.Id, quality))) return null;
            var cached = await cache.TryGetAsync(identity.Id, quality, token);
            return cached is null ? null : new PlaybackSourceCandidate(
                provider?.ProviderId ?? identity.Id.Namespace,
                identity.Track, cached, identity.Id, "cache", true) { Identity = identity.Group };
        }

        private async Task<PlaybackSourceCandidate?> ResolveAsync(
            SourceIdentity identity, PlaybackSourceProviderRegistration provider, AudioQuality quality)
        {
            token.ThrowIfCancellationRequested();
            if (allowNetwork is not null) await allowNetwork.WaitAsync(token);
            PlaybackSource? source;
            try
            {
                source = await provider.PlaybackProvider.ResolvePlaybackAsync(identity.Group, quality, token);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                token.ThrowIfCancellationRequested();
                Errors[$"{provider.ProviderId}/{identity.Id.Value}/{quality}"] = error.Message;
                return null;
            }

            token.ThrowIfCancellationRequested();
            if (source is not (FilePlaybackSource or HttpPlaybackSource)) return null;
            if (source is HttpPlaybackSource http && (!http.IsDirectAudio || http.ExpiresAt <= DateTimeOffset.UtcNow ||
                http.Uri is not { IsAbsoluteUri: true, Scheme: "http" or "https" })) return null;
            if (source.Quality is { } tier && (tier == AudioQuality.Automatic || !Enum.IsDefined(tier)))
                source = source with { Quality = null };
            var resolvedId = new MusicItemId(provider.ProviderId, identity.Id.Value);
            var resolvedTrack = identity.Track.Id == resolvedId ? identity.Track : identity.Track with { Id = resolvedId };
            var candidate = new PlaybackSourceCandidate(provider.ProviderId, resolvedTrack, source, identity.Id,
                identity.Method) { Identity = identity.Group };
            return _failedOpens.Any(c => SameResource(c, candidate)) ? null : candidate;
        }
    }
}
