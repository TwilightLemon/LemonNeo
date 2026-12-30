using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Playback;

public sealed partial class PlaybackSessionService
{
    private const int QueueLeadSeconds = 5;

    // All ownership changes happen under the session gate. A preload does not select a
    // queue item, change the request id, or publish metadata until it reaches the output.
    private sealed class Preload(PlaybackQueueState queue, IReadOnlyList<PlaybackQueueItem> candidates,
        PlaybackRequest request, PlaybackResolver resolver)
    {
        public PlaybackQueueState Queue { get; set; } = queue;
        public int Skipped { get; private set; }
        public PlaybackQueueItem Item => candidates[Skipped];
        public IReadOnlyList<PlaybackQueueItem> Remaining => Skipped == 0 ? candidates : candidates.Skip(Skipped).ToArray();
        public PlaybackRequest Request { get; } = request;
        public CancellationTokenSource Cancellation { get; } = new();
        public TaskCompletionSource Network { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task<PreparedPlayback> Preparation { get; private set; } = null!;
        public PreparedPlayback? Ready => Preparation.IsCompletedSuccessfully ? Preparation.Result : null;
        public bool Expired => Ready?.SourceDetails.Source is HttpPlaybackSource { ExpiresAt: { } expiry } &&
                               expiry <= DateTimeOffset.UtcNow;
        public bool Queued { get; set; }
        public bool QueueFailed { get; set; }
        public bool WatchingBoundary { get; set; }

        public void Start() => Preparation = Task.Run(() =>
            resolver.PrepareAsync(Item.Track, Request, Cancellation.Token, Network.Task));

        public bool TryNext()
        {
            if (Skipped + 1 >= candidates.Count) return false;
            Skipped++;
            Start();
            return true;
        }
    }

    private Preload? _preload;

    public void SetGaplessPlayback(bool enabled)
    {
        lock (_gate)
        {
            EnsureReady();
            _settings.Apply<PlaybackPreferences>(value => value with { GaplessPlayback = enabled });
            MonitorPreloadLocked();
        }
    }

    private void TrackCleanupLocked(Task task)
    {
        _cleanups.RemoveAll(t => t.IsCompleted);
        _cleanups.Add(task);
    }

    private bool IsCurrentLocked(Preload plan)
    {
        if (_stopping || _operation is null || _operation.Token.IsCancellationRequested ||
            !_settings.Get<PlaybackPreferences>().GaplessPlayback ||
            plan.Queued && !plan.Ready!.Stream.IsQueued) return false;
        var state = _queue.Snapshot();
        return state.CurrentItemId == _operation.ItemId &&
               state.Items == plan.Queue.Items && state.Mode == plan.Queue.Mode &&
               state.CurrentItemId == plan.Queue.CurrentItemId && state.ShuffleOrder == plan.Queue.ShuffleOrder &&
               EffectiveRequest() == plan.Request;
    }

    // The mixer may fill the entire tail as soon as playback resumes. Attach a
    // prepared successor before that happens, including when seeking while paused.
    private void RetainPreloadLocked(TimeSpan position)
    {
        if (_preload is not { } plan) return;
        if (!IsCurrentLocked(plan) || plan.Expired || plan.QueueFailed ||
            plan.Preparation.IsFaulted || plan.Preparation.IsCanceled)
        {
            CancelPreloadLocked();
            return;
        }

        if (_snapshot.Timeline.Duration is { } duration)
            QueuePreloadLocked(plan, (duration - position).TotalSeconds / _snapshot.PlaybackSpeed);
    }

    private void MonitorPreloadLocked()
    {
        if (_preload is { } previous && !IsCurrentLocked(previous)) CancelPreloadLocked();
        if (_active is null || _snapshot.State != PlaybackState.Playing || _stopping ||
            _operation is null || _operation.Token.IsCancellationRequested ||
            !_settings.Get<PlaybackPreferences>().GaplessPlayback ||
            _snapshot.Timeline.Duration is not { } duration || duration <= TimeSpan.Zero) return;

        var remaining = (duration - _snapshot.Timeline.Position).TotalSeconds / _snapshot.PlaybackSpeed;
        if (_preload is null)
        {
            if (remaining > 30) return;
            var candidates = NextCandidatesLocked();
            if (candidates.Count == 0) return;
            _preload = new Preload(_queue.Snapshot(), candidates, EffectiveRequest(), _resolver);
            _preload.Start();
            TrackCleanupLocked(ObservePreparationAsync(_preload));
        }

        if (remaining <= 15) _preload.Network.TrySetResult();
        QueuePreloadLocked(_preload, remaining);
    }

    private void QueuePreloadLocked(Preload plan, double remaining)
    {
        if (remaining > QueueLeadSeconds || _active is null || plan.QueueFailed || plan.Ready is not { } ready) return;
        if (!plan.Queued)
        {
            try
            {
                ready.ApplyResolvedProfile(EffectiveProfile(plan.Item.PlaylistEntry));
                plan.Queued = _active.Stream.QueueNext(ready.Stream);
            }
            catch (Exception exception)
            {
                _logger.LogWarning(exception, "Could not queue {Item}. Normal advancement will be used.", plan.Item.Id);
            }
            plan.QueueFailed = !plan.Queued;
        }

        if (!plan.Queued || plan.WatchingBoundary || _snapshot.State != PlaybackState.Playing) return;
        plan.WatchingBoundary = true;
        TrackCleanupLocked(WatchBoundaryAsync(plan));
    }

    private async Task ObservePreparationAsync(Preload plan)
    {
        while (true)
        {
            try
            {
                await plan.Preparation.ConfigureAwait(false);
                lock (_gate)
                    if (ReferenceEquals(_preload, plan)) MonitorPreloadLocked();
                return;
            }
            catch (OperationCanceledException) { return; }
            catch (Exception exception)
            {
                // Only skip unavailable sources, just like a normal automatic advance.
                // Keep the original finite traversal, including its shuffle order.
                _logger.LogDebug(exception, "Preload failed for {Item}.", plan.Item.Id);
                lock (_gate)
                {
                    if (exception is not PlaybackSourceUnavailableException unavailable ||
                        !CanSkipUnavailable(unavailable, _radio, plan.Skipped + 1) ||
                        !ReferenceEquals(_preload, plan) || !IsCurrentLocked(plan) || !plan.TryNext()) return;
                }
            }
        }
    }

    private void RefreshPreloadProfileLocked()
    {
        if (_preload is not { Queued: true, Ready: { } ready } plan) return;
        try { ready.ApplyResolvedProfile(EffectiveProfile(plan.Item.PlaylistEntry)); }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not apply the next audio profile.");
            CancelPreloadLocked();
        }
    }

    private async Task WatchBoundaryAsync(Preload plan)
    {
        // BASSmix itself stitches the samples. This short-lived observer only times the UI,
        // lyrics and media controls. It never runs inside a native audio callback.
        try
        {
            while (true)
            {
                await Task.Delay(15, _lifetime.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (!ReferenceEquals(_preload, plan)) return;
                    // On pause or a backward seek keep the native queue but stop polling.
                    // The normal monitor restarts observation when the boundary is near.
                    if (_snapshot.State != PlaybackState.Playing ||
                        _snapshot.Timeline.Duration is { } duration &&
                        (duration - _snapshot.Timeline.Position).TotalSeconds > QueueLeadSeconds * _snapshot.PlaybackSpeed)
                    {
                        plan.WatchingBoundary = false;
                        return;
                    }
                    TryAdvancePreloadLocked();
                }
            }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not observe the audio boundary."); }
    }

    private void TryAdvancePreloadLocked()
    {
        if (_preload is not { Queued: true, Ready: { } next } plan || _active is not { } previous) return;
        if (!IsCurrentLocked(plan))
        {
            CancelPreloadLocked();
            return;
        }
        if (_snapshot.State != PlaybackState.Playing || !previous.Stream.TryAdvanceTo(next.Stream)) return;

        History.End(_snapshot.Timeline.Duration, completed: true);
        _preload = null;
        plan.Cancellation.Dispose();
        _active = next;
        TrackCleanupLocked(Task.Run(() => DisposePlayback(previous)));
        var item = _queue.Select(plan.Item.Id);
        if (item is null)
        {
            _ = StopLocked(false, CancellationToken.None, manual: false);
            return;
        }
        var operation = StartOperationLocked(item.Id, PlayOrigin.AutoAdvance, TimeSpan.Zero, _lifetime.Token);
        if (CommitPlayingLocked(operation, item.Track, next))
            TrackCleanupLocked(Task.Run(SaveDiscoveredIdsAsync));
    }

    // A manual skip or a slow opening stream can use the original preparation. Transfer
    // responsibility for awaiting and disposing it to RunPlaybackAsync exactly once.
    private Preload? TakePreloadLocked(PlaybackQueueItem item, PlayOrigin origin)
    {
        if (_preload is not { } plan) return null;
        // An automatic advance owns the last failure too. A user selection can retry it.
        if (plan.Item == item && plan.Request == EffectiveRequest() && !plan.QueueFailed && !plan.Expired &&
            (origin == PlayOrigin.AutoAdvance || !plan.Preparation.IsFaulted) && !plan.Preparation.IsCanceled &&
            (!plan.Queued || plan.Ready!.Stream.Unqueue(keepCurrent: false, reuse: true)))
        {
            _preload = null;
            plan.Network.TrySetResult();
            return plan;
        }
        CancelPreloadLocked(keepCurrent: false);
        return null;
    }

    private void CancelPreloadLocked(bool keepCurrent = true)
    {
        if (_preload is not { } plan) return;
        _preload = null;
        try
        {
            if (plan.Queued) plan.Ready!.Stream.Unqueue(keepCurrent, reuse: false);
        }
        finally
        {
            TrackCleanupLocked(Task.Run(async () =>
            {
                using (plan.Cancellation)
                {
                    try { await plan.Cancellation.CancelAsync(); }
                    catch (Exception exception) { _logger.LogWarning(exception, "Preload cancellation failed."); }
                    try { DisposePlayback(await plan.Preparation.ConfigureAwait(false)); }
                    catch (Exception) { /* Observed by ObservePreparationAsync. */ }
                }
            }));
        }
    }
}
