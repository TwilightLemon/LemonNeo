using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Playback;

public sealed partial class PlaybackSessionService
{
    // Only metadata is fetched ahead. The ordinary playback pipeline still owns audio preloading.
    private const int RadioLowWater = 3;
    private const int RadioHistory = 24;
    private const int RadioBatchLimit = 20;
    public const string EmptyRadio = "No new radio tracks.";
    private const int RadioSkipLimit = 6;
    private static readonly TimeSpan RadioSkipDelay = TimeSpan.FromMilliseconds(100);
    private static readonly TimeSpan RadioRetryDelay = TimeSpan.FromSeconds(2);
    private RadioFeed? _radio;

    private sealed class RadioFeed(Func<CancellationToken, Task<IReadOnlyList<Track>>> fetch,
        CancellationToken account, CancellationToken lifetime)
    {
        public readonly CancellationTokenSource Cancellation =
            CancellationTokenSource.CreateLinkedTokenSource(account, lifetime);
        public readonly Func<CancellationToken, Task<IReadOnlyList<Track>>> Fetch = fetch;
        public readonly CancellationToken Account = account;
        public readonly HashSet<Guid> Recommendations = [];
        public Task? Pending;
        public RadioAdvance? Advance;
        public long RetryAfter;
    }

    private sealed record RadioAdvance(long RequestId, PlayOrigin Origin, CancellationToken Token, Task<Track?> Completion);

    public Task PlayRadioAsync(IReadOnlyList<Track> initial,
        Func<CancellationToken, Task<IReadOnlyList<Track>>> fetch,
        CancellationToken account, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(initial);
        ArgumentNullException.ThrowIfNull(fetch);
        var tracks = initial.DistinctBy(t => t.Id).Take(RadioBatchLimit).ToArray();
        if (tracks.Length == 0) throw new ArgumentException("No radio tracks.", nameof(initial));
        lock (_gate)
        {
            EnsureReady();
            cancellationToken.ThrowIfCancellationRequested();
            account.ThrowIfCancellationRequested();
            EndRadioLocked();
            _radio = new RadioFeed(fetch, account, _lifetime.Token);
            _queue.Replace(tracks);
            _radio.Recommendations.UnionWith(_queue.Items.Select(item => item.Id));
            _queue.SetRequest(new PlaybackRequest(UseQualityPreference: true));
            return BeginLocked(_queue.Items, PlayOrigin.RadioStart, cancellationToken);
        }
    }

    // An inserted queue item can contain the same song without being a recommendation.
    public Task<Track?>? DismissRadioTrack(PlaybackSessionSnapshot shown, CancellationToken token)
    {
        lock (_gate)
        {
            if (_stopping || _radio is not { } feed || feed.Cancellation.IsCancellationRequested ||
                token.IsCancellationRequested || shown.RequestId != _snapshot.RequestId ||
                shown.RadioAccount != feed.Account || shown.CurrentQueueItemId is not { } id ||
                _queue.CurrentItem?.Id != id || !feed.Recommendations.Remove(id)) return null;
            PublishLocked(_snapshot);
            return MoveRadioLocked(feed, true, PlayOrigin.User, token);
        }
    }

    private void EndRadioLocked()
    {
        if (_radio is not { } feed) return;
        _radio = null;
        CancelPreloadLocked();
        TrackCleanupLocked(DisposeFeedAsync(feed));
    }

    private static async Task DisposeFeedAsync(RadioFeed feed)
    {
        using (feed.Cancellation)
        {
            await feed.Cancellation.CancelAsync().ConfigureAwait(false);
            if (feed.Pending is { } task) await task.ConfigureAwait(false);
        }
    }

    // Ignore repeat/shuffle while listening to radio without modifying the user's saved mode.
    private IReadOnlyList<PlaybackQueueItem> NextCandidatesLocked() => _radio is null
        ? _queue.GetNextCandidates() : _queue.Items.Skip(_queue.CurrentIndex + 1).ToArray();

    private void PrefetchRadioLocked()
    {
        if (_radio is { } feed && _queue.Items.Count - _queue.CurrentIndex - 1 <= RadioLowWater)
            _ = RefillRadioLocked(feed);
    }

    private Task RefillRadioLocked(RadioFeed feed)
    {
        if (feed.Pending is { IsCompleted: false } active) return active;
        if (feed.Cancellation.IsCancellationRequested) return Task.CompletedTask;
        feed.Pending = Task.Run(() => RefillRadioAsync(feed));
        TrackCleanupLocked(feed.Pending);
        return feed.Pending;
    }

    private async Task RefillRadioAsync(RadioFeed feed)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(feed.Cancellation.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(12));
        try
        {
            // Share a delayed retry during cooldown so Next still works after a failed prefetch.
            var delay = feed.RetryAfter - Environment.TickCount64;
            if (delay > 0) await Task.Delay(TimeSpan.FromMilliseconds(delay), timeout.Token);
            for (var attempt = 0; attempt < 2; attempt++)
            {
                if (attempt != 0) await Task.Delay(350, timeout.Token);
                var batch = await feed.Fetch(timeout.Token).ConfigureAwait(false);
                lock (_gate)
                {
                    if (_radio != feed || _stopping || timeout.IsCancellationRequested) return;
                    var current = _queue.CurrentIndex;
                    if (current < 0) return;
                    var queue = _queue.Items;
                    var seen = queue.Select(i => i.Track.Id).ToHashSet();
                    var additions = batch.Where(t => seen.Add(t.Id)).Take(RadioBatchLimit)
                        .Select(t => new PlaybackQueueItem { Track = t }).ToArray();
                    if (additions.Length == 0) continue;

                    var trim = Math.Max(0, current - RadioHistory);
                    if (trim > 0) _queue.ReplaceItems(queue.Skip(trim).Concat(additions), current - trim);
                    else _queue.InsertItems(additions, next: false);
                    feed.Recommendations.IntersectWith(_queue.Items.Select(item => item.Id));
                    feed.Recommendations.UnionWith(additions.Select(item => item.Id));
                    // Appending at the tail preserves an already prepared immediate successor.
                    if (_preload is { } preload) preload.Queue = _queue.Snapshot();
                    PublishLocked(WithQueue(_snapshot));
                    UpdateSettingsLocked();
                    MonitorPreloadLocked();
                    return;
                }
            }
        }
        catch (OperationCanceledException) when (feed.Cancellation.IsCancellationRequested) { return; }
        catch (Exception error)
        {
            _logger.LogDebug("Radio refill failed ({Type}).", error.GetType().Name);
        }
        lock (_gate) feed.RetryAfter = Environment.TickCount64 + (long)RadioRetryDelay.TotalMilliseconds;
    }

    private async Task<IReadOnlyList<PlaybackQueueItem>> RemainingRadioAsync(PlayOperation operation)
    {
        Task pending;
        RadioFeed feed;
        lock (_gate)
        {
            if (!Owns(operation) || _radio is null || _radio != operation.Radio) return [];
            feed = _radio;
            if (_queue.CurrentIndex + 1 < _queue.Items.Count) return NextCandidatesLocked();
            pending = RefillRadioLocked(feed);
        }
        await pending.ConfigureAwait(false);
        lock (_gate)
            return Owns(operation) && _radio == feed && !feed.Cancellation.IsCancellationRequested
                ? NextCandidatesLocked() : [];
    }

    private Task<Track?> MoveRadioLocked(RadioFeed feed, bool next, PlayOrigin origin, CancellationToken token)
    {
        var index = _queue.CurrentIndex;
        if (index < 0 || !next && index == 0) return Task.FromResult<Track?>(null);
        if (!next) return BeginLocked([_queue.Items[index - 1]], origin, token);
        var candidates = NextCandidatesLocked();
        if (origin == PlayOrigin.User) origin = PlayOrigin.RadioSkip;
        if (candidates.Count > 0) return BeginLocked(candidates, origin, token);
        // Repeated media-key events at the tail wait for a single transition.
        var requestId = _snapshot.RequestId;
        if (feed.Advance is { Completion.IsCompleted: false } pending && pending.RequestId == requestId &&
            pending.Origin == origin && pending.Token == token) return pending.Completion;
        var wait = WaitForRadioAsync(feed, requestId, origin, token);
        feed.Advance = new RadioAdvance(requestId, origin, token, wait);
        TrackCleanupLocked(wait);
        return wait;
    }

    private async Task<Track?> WaitForRadioAsync(RadioFeed feed, long requestId, PlayOrigin origin, CancellationToken token)
    {
        try { await RefillRadioLocked(feed).WaitAsync(token).ConfigureAwait(false); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { return null; }
        Task<Track?> play;
        lock (_gate)
        {
            // A newer request may have replayed the very same queue item.
            if (_radio != feed || _snapshot.RequestId != requestId || _stopping ||
                token.IsCancellationRequested || feed.Cancellation.IsCancellationRequested) return null;
            var next = NextCandidatesLocked();
            if (next.Count == 0)
            {
                if (origin == PlayOrigin.AutoAdvance)
                {
                    var ended = _active;
                    _active = null;
                    if (ended is not null) TrackCleanupLocked(Task.Run(() => DisposePlayback(ended)));
                    PublishLocked(_snapshot with
                    {
                        State = PlaybackState.Failed, Error = EmptyRadio
                    });
                }
                return null;
            }
            play = BeginLocked(next, origin, token);
        }
        return await play.ConfigureAwait(false);
    }
}
