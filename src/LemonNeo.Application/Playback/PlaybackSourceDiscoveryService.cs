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
    Track? UpdatedTrack = null,
    bool MetadataExpanded = false)
{
    public string? SignedOutAccountId { get; init; }
    public PlaybackSourceUnavailableException? AccessFailure { get; init; }
}

public sealed class PlaybackSourceDiscoveryService(
    IPlaybackSourceProviderRegistry playbackSources,
    MetadataService metadataService,
    PlaybackAudioCache audioCache)
{
    private static readonly MusicIdScheme LocalFileScheme = new(MusicIdNamespaces.File, "path");
    private readonly PlaybackAudioCache _audioCache = audioCache;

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
        cancellationToken.ThrowIfCancellationRequested();
        var search = new Search(this, request, cancellationToken, allowNetwork);
        var known = GetIdentities(track).Where(identity =>
            (request.RequiredSourceId is null ||
             MusicCacheIdentity.Normalize(identity.Id) == MusicCacheIdentity.Normalize(request.RequiredSourceId)) &&
            (request.RequiredIdentity is null || request.RequiredIdentity.Equals(identity.Group))).ToList();
        var qualities = AudioQualities.SearchOrder(request.Quality).ToArray();
        var files = known.Where(i => LocalFileScheme.Accepts(i.Id)).ToArray();
        PlaybackSourceCandidate? first = null;
        if (files.Length > 0 && (request.RequiredSourceProviderId is null ||
            request.RequiredSourceProviderId.Equals("local", StringComparison.OrdinalIgnoreCase)))
        {
            first = files.Select(search.ResolveLocalFile).FirstOrDefault(c => c is not null)
                ?? throw new PlaybackSourceUnavailableException(
                    $"Local file not found: {files[0].Id.Value}. Remove the file binding in track details to use other sources.");
        }
        known.RemoveAll(i => LocalFileScheme.Accepts(i.Id));
        first ??= await ResolveBestAsync(known);
        IdentityExpansion? expansion = null;
        if (first is null && search.AccessFailure is null && expandMetadata &&
            request.RequiredSourceId is null && request.RequiredIdentity is null)
        {
            var schemes = SelectedProviders(request).SelectMany(p => p.AcceptedIdSchemes).ToArray();
            if (schemes.Length > 0)
            {
                if (allowNetwork is not null) await allowNetwork.WaitAsync(cancellationToken);
                expansion = await metadataService.ExpandAsync(track, schemes, cancellationToken);
                foreach (var error in expansion.Errors) search.Errors[$"metadata/{error.Key}"] = error.Value;
                var extra = expansion.Groups.SelectMany(group =>
                {
                    var updated = IdentityExpansion.Apply(track, group);
                    return GetIdentities(updated).Where(i => group.Ids.Contains(i.Id));
                }).Select(i => i with { Method = $"metadata-match:{i.Id.Namespace}" })
                    .Where(i => ProvidersFor(i, request).Any()).ToArray();
                first = await ResolveBestAsync(extra);
                known.AddRange(extra);
            }
        }

        var candidates = new List<PlaybackSourceCandidate>();
        if (first is not null) Add(first);
        // The editor exposes alternatives after the same winner, sharing attempts and cache reads.
        if (inspect)
            foreach (var identity in known)
            {
                if (first is not null && identity.Matches(first)) continue;
                if (await ResolveBestAsync([identity]) is { } alternative) Add(alternative);
            }
        return new PlaybackSourceDiscoveryResult(candidates, search.Errors,
            candidates.FirstOrDefault()?.ExpandedTrack ?? track, expansion is not null)
        {
            AccessFailure = candidates.Count == 0 ? search.AccessFailure : null,
            SignedOutAccountId = candidates.Count == 0 ? search.SignedOutAccountId : null
        };

        void Add(PlaybackSourceCandidate candidate)
        {
            var updated = expansion?.ForSource(track, candidate.SourceId, candidate.Identity);
            candidates.Add(updated is null || ReferenceEquals(updated, track)
                ? candidate : candidate with { ExpandedTrack = updated });
        }

        async Task<PlaybackSourceCandidate?> ResolveBestAsync(IReadOnlyList<SourceIdentity> identities)
        {
            if (request.PreferCachedResources && await search.FindCachedAsync(identities, qualities) is { } cached)
                return cached;
            foreach (var quality in qualities)
            foreach (var identity in identities)
                if (await search.ResolveAsync(identity, quality) is { } candidate) return candidate;
            return identities.Select(search.UnknownFor).FirstOrDefault(c => c is not null);
        }
    }

    private static IEnumerable<SourceIdentity> GetIdentities(Track track)
    {
        var native = MusicCacheIdentity.FromTrackId(track.Id);
        if (!track.ExternalIds.Any(id => MusicCacheIdentity.Normalize(id) == MusicCacheIdentity.Normalize(native)))
            yield return new SourceIdentity(native, new ExternalMusicIdentity([native]), track, "provider-native-id");
        foreach (var group in track.ExternalIdentities)
        foreach (var id in group.Ids)
        {
            yield return new SourceIdentity(id, group, track, $"declared-id:{id.Namespace}/{id.Kind}");
        }
    }

    private IEnumerable<PlaybackSourceProviderRegistration> SelectedProviders(PlaybackRequest request)
    {
        return playbackSources.Sources.Where(p => request.RequiredSourceProviderId is null ||
                                                  string.Equals(p.ProviderId, request.RequiredSourceProviderId,
                                                      StringComparison.OrdinalIgnoreCase));
    }

    private IEnumerable<PlaybackSourceProviderRegistration> ProvidersFor(SourceIdentity identity,
        PlaybackRequest request)
    {
        return SelectedProviders(request).Where(p => p.PlaybackProvider.PrimaryIdScheme.Accepts(identity.Id))
            .OrderByDescending(p => p.PlaybackProvider.ManagesAccountAccess);
    }

    private sealed record SourceIdentity(ExternalMusicId Id, ExternalMusicIdentity Group, Track Track, string Method)
    {
        public string? NativeProviderId => string.Equals(Id.Kind, "track-id", StringComparison.OrdinalIgnoreCase)
            ? Id.Namespace : null;
        public bool Matches(PlaybackSourceCandidate candidate) => Id == candidate.SourceId && Group.Equals(candidate.Identity);
    }

    // All state is local to a single search, including URLs silently downgraded by third parties.
    private sealed class Search(
        PlaybackSourceDiscoveryService owner,
        PlaybackRequest request,
        CancellationToken cancellationToken,
        Task? allowNetwork = null)
    {
        private readonly Dictionary<(ExternalMusicIdentity Identity, string Provider, AudioQuality Quality), PlaybackSource?>
            _attempts = [];

        private readonly List<PlaybackSourceCandidate> _deferred = [];
        private readonly Dictionary<(ExternalMusicId, AudioQuality), FilePlaybackSource?> _cacheChecks = [];
        private readonly HashSet<ExternalMusicIdentity> _denied = [];

        public Dictionary<string, string> Errors { get; } = new(StringComparer.OrdinalIgnoreCase);
        public string? SignedOutAccountId { get; private set; }
        public PlaybackSourceUnavailableException? AccessFailure { get; private set; }

        public PlaybackSourceCandidate? UnknownFor(SourceIdentity identity)
        {
            return _denied.Contains(identity.Group) ? null : _deferred.FirstOrDefault(c =>
                identity.Matches(c) &&
                c.Source.Quality is null);
        }

        public PlaybackSourceCandidate? ResolveLocalFile(SourceIdentity identity)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequiredSourceProviderId is not null &&
                !string.Equals(request.RequiredSourceProviderId, "local", StringComparison.OrdinalIgnoreCase))
                return null;
            if (!File.Exists(identity.Id.Value)) return null;
            return new PlaybackSourceCandidate(
                "local",
                identity.Track,
                new FilePlaybackSource(identity.Id.Value),
                identity.Id,
                identity.Method) { Identity = identity.Group };
        }

        public async Task<PlaybackSourceCandidate?> FindCachedAsync(IReadOnlyList<SourceIdentity> identities,
            IEnumerable<AudioQuality> qualities)
        {
            foreach (var quality in qualities)
            foreach (var identity in identities)
                if (!_denied.Contains(identity.Group) && await ResolveCachedAsync(identity, quality) is { } candidate)
                    return candidate;
            return null;
        }

        private async Task<PlaybackSourceCandidate?> ResolveCachedAsync(SourceIdentity identity, AudioQuality quality)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var provider = owner.ProvidersFor(identity, request).FirstOrDefault();
            // A required provider restricts eligible identities, not the cache key.
            var allowed = request.RequiredSourceProviderId is null || request.RequiredSourceId is not null ||
                          provider is not null ||
                          string.Equals(identity.NativeProviderId, request.RequiredSourceProviderId,
                              StringComparison.OrdinalIgnoreCase);
            if (!allowed) return null;
            var key = (identity.Id, quality);
            if (!_cacheChecks.TryGetValue(key, out var cached))
                _cacheChecks[key] = cached = await owner._audioCache.TryGetAsync(identity.Id, quality, cancellationToken);
            return cached is null ? null : new PlaybackSourceCandidate(
                provider?.ProviderId ?? identity.NativeProviderId ?? identity.Id.Namespace,
                identity.Track, cached, identity.Id, "cache", true) { Identity = identity.Group };
        }

        public async Task<PlaybackSourceCandidate?> ResolveAsync(SourceIdentity identity, AudioQuality quality)
        {
            if (_denied.Contains(identity.Group)) return null;
            if (await ResolveCachedAsync(identity, quality) is { } cached) return cached;

            var retained = _deferred
                .Where(c => identity.Matches(c) && c.Source.Quality >= quality)
                .OrderByDescending(c => c.Source.Quality).FirstOrDefault();
            if (retained is not null) return retained;
            foreach (var provider in owner.ProvidersFor(identity, request))
            {
                if (_deferred.Any(c => identity.Matches(c) &&
                                       c.ProviderId == provider.ProviderId && c.Source.Quality is null)) continue;
                var account = provider.PlaybackProvider.ManagesAccountAccess;
                var candidate = await ResolveProviderAsync(identity, provider, quality);
                if (_denied.Contains(identity.Group) || account && candidate is not null) return candidate;
                if (candidate is null) continue;
                if (candidate.Source.Quality >= quality) return candidate;
                _deferred.Add(candidate);
            }

            return null;
        }

        private async Task<PlaybackSourceCandidate?> ResolveProviderAsync(
            SourceIdentity identity, PlaybackSourceProviderRegistration provider, AudioQuality quality)
        {
            var attempt = (identity.Group, provider.ProviderId, quality);
            if (provider.PlaybackProvider.SignedOutAccountId is { } account)
            {
                if (request.RequiredSourceProviderId is not null ||
                    identity.Track.Id.ProviderId.Equals(account, StringComparison.OrdinalIgnoreCase))
                    SignedOutAccountId = account;
                return null;
            }
            if (!_attempts.TryGetValue(attempt, out var source))
            {
                try
                {
                    if (allowNetwork is not null) await allowNetwork.WaitAsync(cancellationToken);
                    source = await provider.PlaybackProvider.ResolvePlaybackAsync(identity.Group, quality, cancellationToken);
                }
                catch (PlaybackSourceUnavailableException exception) when (exception.Issue is not null)
                {
                    // A rejected recording must not be retried through another bitrate or mirror.
                    _denied.Add(identity.Group);
                    AccessFailure ??= exception;
                    Errors[$"{provider.ProviderId}/{identity.Id.Value}"] = exception.Message;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    Errors[$"{provider.ProviderId}/{identity.Id.Value}/{quality}"] = exception.Message;
                }

                _attempts[attempt] = source;
            }

            if (source is null) return null;
            if (source.Quality == AudioQuality.Automatic) source = source with { Quality = null };
            var resolvedTrack = identity.Track.Id == new MusicItemId(provider.ProviderId, identity.Id.Value)
                ? identity.Track
                : identity.Track with { Id = new MusicItemId(provider.ProviderId, identity.Id.Value) };
            return new PlaybackSourceCandidate(provider.ProviderId, resolvedTrack, source, identity.Id,
                identity.Method) { Identity = identity.Group };
        }
    }
}
