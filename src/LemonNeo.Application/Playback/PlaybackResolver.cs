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
    public const string NoPlayableSource = "No playable source was found.";

    public async Task<PreparedPlayback> PrepareAsync(Track track, PlaybackRequest request,
        CancellationToken cancellationToken = default, Task? allowNetwork = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!engine.IsAvailable)
            throw new PlaybackResolutionException($"Audio engine unavailable: {engine.InitializationError}");
        var search = sourceDiscovery.StartSearch(track, request, cancellationToken, allowNetwork);
        await foreach (var (candidate, target) in search.CandidatesAsync(PlaybackSourceDiscoveryService.SearchMode.Playback))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (candidate.Source is HttpPlaybackSource http && http.ExpiresAt <= DateTimeOffset.UtcNow) continue;

            PreparedPlayback prepared;
            try
            {
                prepared = await PrepareSourceAsync(candidate, candidate.ExpandedTrack ?? track, cancellationToken);
            }
            catch (PlaybackSourceUnavailableException)
            {
                cancellationToken.ThrowIfCancellationRequested();
                search.FailedOpen(candidate);
                if (candidate.IsCached && candidate.Source.Quality is { } cachedQuality)
                    audioCache.Invalidate(candidate.SourceId, cachedQuality);
                continue;
            }

            // The decoder can contradict a provider's declaration. Keep only the corrected
            // descriptor for a later tier, never a second live stream or download.
            var actual = prepared.SourceDetails.Source;
            if (target is null || actual.Quality >= target) return prepared;
            prepared.Dispose();
            search.Defer(candidate with { Source = actual });
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (request.RequiredSourceProviderId is { } required && playbackSources.Get(required) is null)
            throw new PlaybackResolutionException(registry.Get(required) is null
                ? $"Required source provider '{required}' was not found."
                : $"Provider '{required}' does not supply playback sources.");
        throw new PlaybackSourceUnavailableException(NoPlayableSource);
    }

    private async Task<PreparedPlayback> PrepareSourceAsync(PlaybackSourceCandidate candidate, Track queueTrack,
        CancellationToken cancellationToken)
    {
        PlaybackAudioCache.DownloadWriter? download = null;
        AudioEngine.PlaybackStream? stream = null;
        try
        {
            if (candidate.Source is HttpPlaybackSource { IsDirectAudio: true, AllowCaching: true } http)
                download = audioCache.Start(candidate.SourceId, http, engine);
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
                    candidate.SourceId, candidate.IsCached) { Identity = candidate.Identity }, download);
        }
        catch (Exception exception)
        {
            try { stream?.Dispose(); }
            finally { download?.Dispose(); }
            if (exception is OperationCanceledException or PlaybackResolutionException) throw;
            if (exception is ObjectDisposedException or NotSupportedException or OutOfMemoryException
                or DllNotFoundException or BadImageFormatException or EntryPointNotFoundException or TypeInitializationException)
                throw new PlaybackResolutionException($"Could not prepare the audio player for '{queueTrack.Title}'.", exception);
            throw new PlaybackSourceUnavailableException($"Could not open audio for '{queueTrack.Title}'.", exception);
        }
    }
}
