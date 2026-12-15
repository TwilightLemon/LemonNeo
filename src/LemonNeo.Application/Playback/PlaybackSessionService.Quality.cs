using System.Diagnostics;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

public sealed partial class PlaybackSessionService
{
    public IReadOnlyList<AudioQuality> GetSelectableQualities(PlaybackSourceDetails? details) =>
        details is null ? [] : _resolver.QualityProvider(details)?.PlaybackProvider.SelectableQualities ?? [];

    /// <summary>Change only this stream. Queue identity, playback preferences and the next item stay unchanged.</summary>
    public Task<bool> SwitchQualityAsync(long requestId, AudioQuality quality, CancellationToken token = default)
    {
        lock (_gate)
        {
            EnsureReady();
            token.ThrowIfCancellationRequested();
            if (_operation is not { } operation || !Owns(operation) || operation.Id != requestId ||
                _active is not { } previous || _queue.CurrentItem is not { } item ||
                _snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused))
                return Task.FromCanceled<bool>(new CancellationToken(true));

            var provider = _resolver.QualityProvider(previous.SourceDetails);
            if (provider is null || !provider.PlaybackProvider.SelectableQualities.Contains(quality))
                return Task.FromResult(false);
            if (quality == _snapshot.Quality) return Task.FromResult(true);

            var request = new PlaybackRequest(quality, provider.ProviderId, previous.SourceDetails.SourceId)
            {
                RequireExactQuality = quality != AudioQuality.Automatic
            };
            var cancellation = CancellationTokenSource.CreateLinkedTokenSource(operation.Token, token);
            var task = Task.Run(() => ReplaceStreamAsync(operation, previous, item.Track, request, cancellation));
            TrackCleanupLocked(task);
            return task;
        }
    }

    private async Task<bool> ReplaceStreamAsync(PlayOperation operation, PreparedPlayback previous, Track track,
        PlaybackRequest request, CancellationTokenSource cancellation)
    {
        using var lifetime = cancellation;
        var token = cancellation.Token;
        PreparedPlayback? replacement = null;
        try
        {
            replacement = await _resolver.PrepareAsync(track, request, token);
            var actual = replacement.SourceDetails.Source.Quality;
            if (request.RequireExactQuality && actual != request.Quality) return false;

            // Keep the original audible while the new decoder buffers. Sample the position and pause state
            // again at handoff so a seek, pause or skip made while resolving the URL is respected.
            var wait = Stopwatch.StartNew();
            while (true)
            {
                lock (_gate)
                {
                    token.ThrowIfCancellationRequested();
                    if (!Owns(operation) || !ReferenceEquals(previous, _active))
                        throw new OperationCanceledException();
                    if (actual == _snapshot.Quality || request.Quality == AudioQuality.Automatic &&
                        _snapshot.Quality is not null && (actual is null || actual < _snapshot.Quality))
                        return true;

                    var position = previous.Stream.Timeline.Position;
                    replacement.ApplyResolvedProfile(EffectiveProfile(_queue.CurrentItem?.PlaylistEntry));
                    if (position == TimeSpan.Zero || replacement.Stream.TrySetStartPosition(position))
                    {
                        var paused = _snapshot.State == PlaybackState.Paused;
                        CancelPreloadLocked();
                        try
                        {
                            replacement.Stream.Activate(_snapshot.Volume, false, paused);
                        }
                        catch
                        {
                            previous.Stream.Activate(_snapshot.Volume, false, paused);
                            throw;
                        }
                        _active = replacement;
                        replacement = null;
                        _completionHandled = false;
                        TrackCleanupLocked(Task.Run(() => DisposePlayback(previous)));
                        PublishLocked(SampleLocked() with { SourceDetails = _active.SourceDetails, Error = null });
                        MonitorPreloadLocked();
                        return true;
                    }
                }

                if (wait.Elapsed >= TimeSpan.FromSeconds(30)) return false;
                await Task.Delay(100, token);
            }
        }
        catch (PlaybackSourceUnavailableException)
        {
            token.ThrowIfCancellationRequested();
            return false;
        }
        finally
        {
            DisposePlayback(replacement);
        }
    }
}
