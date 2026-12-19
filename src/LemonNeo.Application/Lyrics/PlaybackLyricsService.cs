using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Lyrics;

public enum PlaybackLyricsStatus { Empty, Loading, Loaded, Failed }

public sealed record PlaybackLyricsSnapshot(long RequestId, PlaybackLyricsStatus Status, LyricsLookupResult? Result = null)
{
    public Core.Lyrics.Lyrics? Document => Result?.Lyrics;
}

/// <summary>Loads once per successful playback request, independently of view lifetime.</summary>
public sealed class PlaybackLyricsService : IAsyncDisposable
{
    private readonly PlaybackSessionService _playback;
    private readonly LyricsService _lyrics;
    private readonly ILogger<PlaybackLyricsService>? _logger;
    private readonly object _gate = new();
    private readonly List<Load> _loads = [];
    private Load? _load;
    private ExternalMusicId? _preferred;
    private readonly SemaphoreSlim _writes = new(1, 1);
    private long? _savingRequest;
    private bool _disposed;
    private PlaybackLyricsSnapshot _snapshot = new(0, PlaybackLyricsStatus.Empty);

    public PlaybackLyricsService(PlaybackSessionService playback, LyricsService lyrics,
        ILogger<PlaybackLyricsService>? logger = null)
    {
        _playback = playback;
        _lyrics = lyrics;
        _logger = logger;
        playback.MetadataChanged += OnPlaybackChanged;
        playback.StateChanged += OnPlaybackChanged;
        Refresh();
    }

    public PlaybackLyricsSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
    public event EventHandler? Changed;

    /// <summary>Use the playing recording's length without changing saved metadata.</summary>
    public static Track? GetSearchTrack(PlaybackSessionSnapshot snapshot) =>
        snapshot.CurrentTrack is { } track && snapshot.Timeline.Duration is { Ticks: > 0 } duration
            ? track with { Duration = duration } : snapshot.CurrentTrack;

    /// <summary>Passing null retries automatic matching without discarding a working preference on failure.</summary>
    public async Task<bool> SetSelectionAsync(long requestId, LyricsLookupResult? selection,
        CancellationToken token = default)
    {
        await _writes.WaitAsync(token);
        try { return await SelectAsync(requestId, selection, token); }
        finally { _writes.Release(); }
    }

    private async Task<bool> SelectAsync(long requestId, LyricsLookupResult? selection, CancellationToken token)
    {
        var playback = _playback.Snapshot;
        if (playback.RequestId != requestId || playback.CurrentTrack is not { } track ||
            playback.State is not (PlaybackState.Playing or PlaybackState.Paused)) return false;

        var id = selection?.ResolvedId ?? selection?.Lyrics?.SourceId;
        if (selection is not null && (id is null || !LyricsCache.IsValid(selection.Lyrics)))
            throw new ArgumentException("A valid lyric preview and its source are required.", nameof(selection));

        if (selection is null)
        {
            Refresh(requestId);
            return true;
        }

        lock (_gate)
        {
            if (_disposed) return false;
            _savingRequest = requestId;
        }
        try
        {
            if (!await _playback.SaveLyricsPreferenceAsync(requestId, id, track.PreferredLyricsId, token))
                return false;
            lock (_gate)
            {
                var current = _playback.Snapshot;
                if (_disposed || current.RequestId != requestId || current.CurrentTrack?.Id != track.Id ||
                    current.CurrentQueueItemId != playback.CurrentQueueItemId || current.CurrentTrack.PreferredLyricsId != id ||
                    current.State is not (PlaybackState.Playing or PlaybackState.Paused)) return false;
                _load?.Cancel();
                _load = null;
                _preferred = id;
                _snapshot = new(requestId, PlaybackLyricsStatus.Loaded, selection);
            }
        }
        finally { lock (_gate) _savingRequest = null; }
        RaiseChanged();
        return true;
    }

    private void OnPlaybackChanged(object? sender, PlaybackSessionChangedEventArgs args) => Refresh();

    private void Refresh(long? retry = null)
    {
        var playback = _playback.Snapshot;
        var changed = false;
        lock (_gate)
        {
            if (_disposed) return;
            var previous = retry == playback.RequestId ? _snapshot.Result : null;
            var preferenceChanged = _savingRequest != playback.RequestId &&
                _preferred != playback.CurrentTrack?.PreferredLyricsId;
            if (retry == playback.RequestId || preferenceChanged || _snapshot.RequestId != playback.RequestId ||
                playback.State is PlaybackState.Loading or PlaybackState.Failed or PlaybackState.Stopped)
            {
                _load?.Cancel();
                _load = null;
                var empty = new PlaybackLyricsSnapshot(playback.RequestId, PlaybackLyricsStatus.Empty);
                changed = _snapshot != empty;
                _snapshot = empty;
            }
            if (playback.State is PlaybackState.Playing or PlaybackState.Paused && playback.CurrentTrack is not null &&
                _load is null && _snapshot.Status == PlaybackLyricsStatus.Empty)
            {
                for (var i = _loads.Count - 1; i >= 0; i--)
                    if (_loads[i].Task.IsCompleted) { _loads[i].Dispose(); _loads.RemoveAt(i); }
                _preferred = playback.CurrentTrack.PreferredLyricsId;
                var load = new Load(playback.RequestId);
                _load = load;
                _loads.Add(load);
                _snapshot = new PlaybackLyricsSnapshot(playback.RequestId, PlaybackLyricsStatus.Loading);
                load.Task = Task.Run(() => LoadAsync(load, playback, retry == playback.RequestId, previous));
                changed = true;
            }
        }
        if (changed) RaiseChanged();
    }

    private async Task LoadAsync(Load load, PlaybackSessionSnapshot playback, bool retry,
        LyricsLookupResult? priorResult)
    {
        LyricsLookupResult? result = null;
        var status = PlaybackLyricsStatus.Loaded;
        try
        {
            var track = GetSearchTrack(playback)!;
            result = await _lyrics.GetLyricsAsync(retry ? track with { PreferredLyricsId = null } : track,
                load.Cancellation.Token);
        }
        catch (OperationCanceledException) when (load.Cancellation.IsCancellationRequested) { return; }
        catch (Exception) { status = PlaybackLyricsStatus.Failed; }
        lock (_gate)
        {
            if (_disposed || !ReferenceEquals(_load, load) || load.Cancellation.IsCancellationRequested ||
                _playback.Snapshot.RequestId != load.RequestId) return;
            _snapshot = result?.Lyrics is null && priorResult?.Lyrics is not null
                ? new PlaybackLyricsSnapshot(load.RequestId, PlaybackLyricsStatus.Loaded, priorResult)
                : new PlaybackLyricsSnapshot(load.RequestId, status, result);
        }
        RaiseChanged();

        var previous = playback.CurrentTrack!.PreferredLyricsId;
        if (result is not { ResolvedId: { } id, TemporaryFallback: false } ||
            previous is not null && MusicCacheIdentity.Normalize(previous) == MusicCacheIdentity.Normalize(id)) return;

        // Serialize with explicit selections. A late load must never overwrite a newer choice.
        try
        {
            await _writes.WaitAsync(load.Cancellation.Token);
            try
            {
                lock (_gate)
                {
                    if (_disposed || _load != load) return;
                    _savingRequest = load.RequestId;
                }
                if (await _playback.SaveLyricsPreferenceAsync(load.RequestId, id, previous, load.Cancellation.Token))
                    lock (_gate)
                        if (_load == load) _preferred = id;
            }
            finally
            {
                lock (_gate) _savingRequest = null;
                _writes.Release();
            }
        }
        catch (OperationCanceledException) when (load.Cancellation.IsCancellationRequested) { }
        catch (Exception e) { _logger?.LogWarning(e, "Could not remember the resolved lyric source."); }
    }

    private void RaiseChanged()
    {
        if (Changed is not { } handlers) return;
        foreach (EventHandler handler in handlers.GetInvocationList())
            try { handler(this, EventArgs.Empty); }
            catch (Exception exception) { _logger?.LogWarning(exception, "A lyrics subscriber failed."); }
    }

    public async ValueTask DisposeAsync()
    {
        Load[] loads;
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
            _playback.MetadataChanged -= OnPlaybackChanged;
            _playback.StateChanged -= OnPlaybackChanged;
            loads = _loads.ToArray();
            foreach (var load in loads) load.Cancel();
        }
        await Task.WhenAll(loads.Select(load => load.Task));
        foreach (var load in loads) load.Dispose();
    }

    private sealed class Load(long requestId) : IDisposable
    {
        public long RequestId { get; } = requestId;
        public CancellationTokenSource Cancellation { get; } = new();
        public Task Task { get; set; } = Task.CompletedTask;
        private Task _cancellation = Task.CompletedTask;
        public void Cancel() => _cancellation = Cancellation.CancelAsync();
        public void Dispose()
        {
            if (_cancellation.IsCompleted) Cancellation.Dispose();
            else _ = _cancellation.ContinueWith(_ => Cancellation.Dispose(), TaskScheduler.Default);
        }
    }
}
