using System.Diagnostics;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Playback;

public sealed partial class PlaybackSessionService
{
    private sealed class QualitySwitch(CancellationTokenSource cancellation) : IAsyncDisposable
    {
        private Task _cancel = Task.CompletedTask;
        public CancellationToken Token => cancellation.Token;
        public void Cancel()
        {
            if (!Token.IsCancellationRequested) _cancel = cancellation.CancelAsync();
        }

        public async ValueTask DisposeAsync()
        {
            try { await _cancel; }
            finally { cancellation.Dispose(); }
        }
    }

    private QualitySwitch? _qualitySwitch;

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

            _qualitySwitch?.Cancel();
            if (quality == _snapshot.Quality) return Task.FromResult(true);

            // Bypass global cache-first ordering just for this preparation. Per-tier cache reads still apply.
            var request = new PlaybackRequest(quality);
            var cancellation = new QualitySwitch(CancellationTokenSource.CreateLinkedTokenSource(operation.Token, token));
            _qualitySwitch = cancellation;
            var task = Task.Run(() => ReplaceStreamAsync(operation, previous, item.Track, request, cancellation));
            TrackCleanupLocked(task);
            return task;
        }
    }

    private async Task<bool> ReplaceStreamAsync(PlayOperation operation, PreparedPlayback previous, Track track,
        PlaybackRequest request, QualitySwitch cancellation)
    {
        await using var lifetime = cancellation;
        var token = cancellation.Token;
        PreparedPlayback? replacement = null;
        try
        {
            replacement = await _resolver.PrepareAsync(track, request, token);
            var actual = replacement.SourceDetails.Source.Quality;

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
                    var current = _snapshot.Quality;
                    if (actual is null || actual == current) return request.Quality == AudioQuality.Automatic;
                    if (current is not null && (request.Quality == AudioQuality.Automatic || request.Quality > current)
                        && actual < current) return false;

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
                        _listening.Switch(previous.SourceDetails, replacement.SourceDetails, _snapshot.Timeline.Duration,
                            position, replacement.Stream.Timeline.Position, !paused);
                        _active = replacement;
                        replacement = null;
                        _completionHandled = false;
                        TrackCleanupLocked(Task.Run(() => DisposePlayback(previous)));
                        if (CommitDiscoveredIdsLocked(track, _active.Track))
                            TrackCleanupLocked(Task.Run(SaveDiscoveredIdsAsync));
                        PublishLocked(WithQueue(SampleLocked() with { SourceDetails = _active.SourceDetails, Error = null }));
                        UpdateSettingsLocked();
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
            lock (_gate)
                if (ReferenceEquals(_qualitySwitch, cancellation)) _qualitySwitch = null;
            DisposePlayback(replacement);
        }
    }
}
