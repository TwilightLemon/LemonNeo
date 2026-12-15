using LemonNeo.Audio;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

/// <summary>All resources belong to this preparation, never to a later request.</summary>
public sealed class PreparedPlayback(
    AudioEngine.PlaybackStream stream,
    Track track,
    PlaybackSourceDetails sourceDetails,
    IPlaybackDownloadSink? download) : IDisposable
{
    private int _disposed;
    public AudioEngine.PlaybackStream Stream { get; } = stream;
    public Track Track { get; } = track;
    public PlaybackSourceDetails SourceDetails { get; } = sourceDetails;
    public ResolvedDecodeProfile? AppliedProfile { get; private set; }

    internal void ApplyResolvedProfile(ResolvedDecodeProfile profile)
    {
        if (profile == AppliedProfile) return;
        if (AppliedProfile?.Profile != profile.Profile)
            Stream.ApplyProfile(profile.Profile);
        AppliedProfile = profile;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
        try { Stream.Dispose(); }
        finally { download?.Dispose(); }
    }
}

/// <summary>Prepares independent requests; the session owns activation and active state.</summary>
public sealed class PlaybackResolver(
    IProviderRegistry registry,
    IPlaybackSourceProviderRegistry playbackSources,
    AudioEngine engine,
    PlaybackSourceDiscoveryService sourceDiscovery,
    PlaybackAudioCache audioCache)
{
    internal PlaybackSourceProviderRegistration? QualityProvider(PlaybackSourceDetails details)
    {
        if (details.ProviderId is { } providerId) return playbackSources.Get(providerId);
        if (!details.IsCached) return null;

        // Cache entries record the identity, not the resolving plugin. Avoid guessing between providers.
        var matches = playbackSources.Sources.Where(provider =>
            provider.AcceptedIdSchemes.Any(scheme => scheme.Accepts(details.SourceId))).Take(2).ToArray();
        return matches.Length == 1 ? matches[0] : null;
    }

    public async Task<PreparedPlayback> PrepareAsync(Track track, PlaybackRequest request,
        CancellationToken cancellationToken = default, Task? allowNetwork = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!engine.IsAvailable)
            throw new PlaybackResolutionException($"Audio engine unavailable: {engine.InitializationError}");
        var discovery = await sourceDiscovery.FindAsync(track, request, cancellationToken, allowNetwork: allowNetwork);
        var candidate = FirstCandidate(discovery, track, request);
        try
        {
            return await PrepareSourceAsync(candidate, discovery.UpdatedTrack ?? track, cancellationToken);
        }
        catch (PlaybackSourceUnavailableException) when (candidate.IsCached)
        {
            audioCache.Invalidate(candidate.SourceId, candidate.Source.Quality!.Value);
            discovery = await sourceDiscovery.FindAsync(discovery.UpdatedTrack ?? track, request, cancellationToken,
                !discovery.MetadataExpanded, allowNetwork);
            candidate = FirstCandidate(discovery, track, request);
            return await PrepareSourceAsync(candidate, discovery.UpdatedTrack ?? track, cancellationToken);
        }
    }

    private PlaybackSourceCandidate FirstCandidate(PlaybackSourceDiscoveryResult discovery, Track track,
        PlaybackRequest request)
    {
        if (discovery.Candidates.FirstOrDefault() is { } candidate) return candidate;
        if (request.RequiredSourceProviderId is { } required && playbackSources.Get(required) is null)
            throw new PlaybackResolutionException(registry.Get(required) is null
                ? $"Required source provider '{required}' was not found."
                : $"Provider '{required}' does not supply playback sources.");
        throw new PlaybackSourceUnavailableException($"No playable source could be found for '{track.Title}'.");
    }

    private async Task<PreparedPlayback> PrepareSourceAsync(PlaybackSourceCandidate candidate, Track queueTrack,
        CancellationToken cancellationToken)
    {
        PlaybackAudioCache.DownloadWriter? download = null;
        AudioEngine.PlaybackStream? stream = null;
        try
        {
            if (candidate.Source is HttpPlaybackSource { IsDirectAudio: true } http)
                download = audioCache.Start(candidate.SourceId, http);
            stream = await engine.PrepareAsync(candidate.Track, candidate.Source, download, cancellationToken);
            cancellationToken.ThrowIfCancellationRequested();
            var source = candidate.Source;
            var info = stream.AudioInfo;
            download?.SetAudioInfo(info);
            if (info is not null)
            {
                if (candidate.IsCached && source is FilePlaybackSource cached)
                    await audioCache.RefreshAudioInfoAsync(candidate.SourceId, cached, info, cancellationToken);
                source = source with
                {
                    Quality = AudioQualities.Resolve(info, source.Quality),
                    BitrateKbps = info.BitrateKbps is > 0 ? info.BitrateKbps : source.BitrateKbps
                };
            }
            return new PreparedPlayback(stream, queueTrack,
                new PlaybackSourceDetails(source, candidate.IsCached ? null : candidate.ProviderId,
                    candidate.SourceId, candidate.IsCached), download);
        }
        catch (Exception exception)
        {
            try { stream?.Dispose(); }
            finally { download?.Dispose(); }
            if (exception is OperationCanceledException) throw;
            if (exception is ObjectDisposedException or NotSupportedException or OutOfMemoryException
                or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or TypeInitializationException)
                throw new PlaybackResolutionException($"Could not prepare the audio player for '{queueTrack.Title}'.", exception);
            throw new PlaybackSourceUnavailableException($"Could not open audio for '{queueTrack.Title}'.", exception);
        }
    }
}
