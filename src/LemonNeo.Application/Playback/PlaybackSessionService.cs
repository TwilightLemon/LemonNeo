using System.Collections.Immutable;
using System.Threading.Channels;
using LemonNeo.Audio;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Playback;

public sealed record PlaybackTimelineInfo(TimeSpan Position, TimeSpan? Duration,
    TimeSpan Played = default, bool HasSkippedAudio = false)
{
    public double? Progress => Duration is { Ticks: > 0 }
        ? Math.Clamp(Position.TotalMilliseconds / Duration.Value.TotalMilliseconds, 0, 1) : null;
}

public sealed record PlaybackSessionSnapshot(
    PlaybackState State,
    Track? CurrentTrack,
    PlaybackTimelineInfo Timeline,
    PlaybackMode Mode,
    int CurrentIndex,
    int QueueCount,
    string? RequiredSourceProviderId,
    PlaybackState? RestoredStatus = null,
    AudioQuality? Quality = null,
    PlaybackSourceDetails? SourceDetails = null,
    AudioStreamInfo? AudioInfo = null,
    long RequestId = 0,
    Guid? CurrentQueueItemId = null,
    long Revision = 0,
    double Volume = 1,
    string? Error = null)
{
    public bool IsRadio { get; init; }
    public CancellationToken RadioAccount { get; init; }
    public ResolvedDecodeProfile? AppliedProfile { get; init; }
    public PlaylistEntryId? CurrentPlaylistEntry => (uint)CurrentIndex < QueueItems.Count
        ? QueueItems[CurrentIndex].PlaylistEntry : null;
    public double PlaybackSpeed { get; init; } = 1;
    public IReadOnlyList<PlaybackQueueItem> QueueItems { get; init; } = [];
}

public sealed class PlaybackSessionChangedEventArgs(PlaybackSessionSnapshot snapshot) : EventArgs
{
    public PlaybackSessionSnapshot Snapshot { get; } = snapshot;
}

public sealed class PlaybackEndedEventArgs(PlaybackSessionSnapshot snapshot, bool completed) : EventArgs
{
    public PlaybackSessionSnapshot Snapshot { get; } = snapshot;
    public bool Completed { get; } = completed;
}

/// <summary>One authority for selection, request replacement, player activation and notifications.</summary>
public sealed partial class PlaybackSessionService : IAsyncDisposable
{
    private readonly LibraryService _library;
    private readonly PlaylistService _playlists;
    private readonly AudioEngine _engine;
    private readonly PlaybackResolver _resolver;
    private readonly IPlaybackQueue _queue;
    private readonly IAppSettingsService _settingsService;
    private readonly ISettingsScope _settings;
    private ProfileDraft _preview = ProfileDraft.Empty;
    private readonly ILogger<PlaybackSessionService> _logger;
    private PlaybackClock? _clock;
    private readonly object _gate = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly record struct Notification(PlaybackSessionSnapshot Previous, PlaybackSessionSnapshot Current,
        bool? Completed = null);
    private readonly Channel<Notification> _notifications =
        Channel.CreateUnbounded<Notification>(
            new UnboundedChannelOptions { SingleReader = true, AllowSynchronousContinuations = false });
    private readonly List<PlayOperation> _operations = [];
    private readonly List<Task> _cleanups = [];
    private readonly Task _notificationTask;
    private Task? _monitorTask;
    private PlayOperation? _operation;
    private PreparedPlayback? _active;
    private long _requestId;
    private bool _initialized;
    private bool _stopping;
    private bool _completionHandled;
    private Task? _shutdown;
    private Guid? _restoredItemId;
    private TimeSpan _restoredPosition;
    private PlaybackState? _restoredStatus;
    private PlaybackSessionSnapshot _snapshot = new(PlaybackState.Stopped, null,
        new PlaybackTimelineInfo(TimeSpan.Zero, null), PlaybackMode.RepeatOne, -1, 0, null);

    public PlaybackSessionService(LibraryService library, PlaylistService playlists, PlaybackResolver resolver,
        IPlaybackQueue queue, AudioEngine engine, IAppSettingsService settings,
        ILogger<PlaybackSessionService> logger)
    {
        _library = library;
        _playlists = playlists;
        _engine = engine;
        _resolver = resolver;
        _queue = queue;
        _settingsService = settings;
        _settings = settings.ForPackage(PackageNames.Application);
        _logger = logger;
        _notificationTask = Task.Run(NotifyAsync);
    }

    public IPlaybackQueue Queue => _queue;
    public PlaybackSessionSnapshot Snapshot { get { lock (_gate) return _snapshot; } }
    public double Volume => Snapshot.Volume;
    private bool FadePlayback => _settings.Get<PlaybackPreferences>().FadePlayback;
    public bool CanAdjustVolume => _engine.IsAvailable;
    public string? AudioError => _engine.InitializationError;
    public IReadOnlyList<AudioOutputBackend> OutputBackends => _engine.OutputBackends;
    public AudioOutputConfiguration OutputConfiguration => _engine.OutputConfiguration;
    public string OutputKey => $"{OutputConfiguration.Backend}/{OutputConfiguration.DeviceId}";
    public IReadOnlyList<AudioOutputDevice> GetOutputDevices(AudioOutputBackend backend) =>
        _engine.GetOutputDevices(backend);

    public void SetOutputConfiguration(AudioOutputConfiguration configuration)
    {
        lock (_gate)
        {
            EnsureReady();
            CancelPreloadLocked();
            _engine.ChangeOutput(configuration);
            _settings.Apply<AudioOutputConfiguration>(_ => OutputConfiguration);
            RefreshActiveProfile();
            MonitorPreloadLocked();
        }
    }

    public bool CanSeek => Snapshot.State is PlaybackState.Playing or PlaybackState.Paused;
    public bool CanReadFftData => FftBinCount > 1;
    public int FftBinCount { get { lock (_gate) return _active?.Stream.FftBinCount ?? 0; } }

    private Playlist? FindPlaylist(Guid? id) => id is null ? null :
        _library.Current.Playlists.FirstOrDefault(list => list.Id == id);

    private ResolvedDecodeProfile EffectiveProfile(PlaylistEntryId? entry)
    {
        var playlist = FindPlaylist(entry?.PlaylistId);
        var item = playlist?.Items.FirstOrDefault(item => item.Id == entry?.ItemId);
        var preferences = _settings.Get<DecodePreferences>();
        return _preview.ResolvePlayback(preferences, playlist, item, OutputKey);
    }

    public void RefreshActiveProfile()
    {
        lock (_gate)
        {
            if (_active is not null) ApplyActiveProfile(EffectiveProfile(_queue.CurrentItem?.PlaylistEntry));
            RefreshPreloadProfileLocked();
        }
    }

    public void PreviewProfiles(ProfileDraft draft)
    {
        lock (_gate)
        {
            var previous = _preview;
            _preview = draft;
            try { RefreshActiveProfile(); }
            catch
            {
                if (draft != ProfileDraft.Empty) _preview = previous;
                throw;
            }
        }
    }

    public async Task SaveProfilesAsync(ProfileDraft draft, ImmutableArray<EqualizerPreset> presets)
    {
        var changes = new List<(Playlist List, PlaylistItem? Item, DecodeProfile? Before, DecodeProfile? After)>();
        var previous = _settings.Get<DecodePreferences>();
        var savePreferences = draft.EffectsEnabled.HasValue || draft.Corrections is not null ||
                              draft.Global is not null || !presets.SequenceEqual(previous.Presets);
        lock (_gate)
        {
            EnsureReady();
            using var mutation = _library.BeginMutation();
            foreach (var ((playlistId, itemId), value) in draft.Overrides)
            {
                var playlist = FindPlaylist(playlistId);
                var item = playlist?.Items.FirstOrDefault(i => i.Id == itemId);
                if (playlist is null || itemId.HasValue && item is null)
                    throw new InvalidOperationException("The selected playlist or entry no longer exists.");
                changes.Add((playlist, item, item is null ? playlist.DecodeProfile : item.DecodeProfile, value));
            }
            ApplyChanges(false);
        }

        try
        {
            if (savePreferences)
            {
                _settings.Apply<DecodePreferences>(prefs => prefs with
                {
                    EffectsEnabled = draft.EffectsEnabled ?? prefs.EffectsEnabled,
                    Global = draft.Global ?? prefs.Global, Presets = presets,
                    Corrections = draft.Corrections ?? prefs.Corrections
                });
                await _settingsService.SaveAsync();
            }
            if (changes.Count > 0) await _library.SaveAsync();
        }
        catch
        {
            ApplyChanges(true);
            if (savePreferences)
            {
                _settings.Apply<DecodePreferences>(_ => previous);
                await _settingsService.SaveAsync();
            }
            throw;
        }

        void ApplyChanges(bool restore)
        {
            using var mutation = _library.BeginMutation();
            foreach (var (list, item, before, after) in changes)
            {
                var value = restore ? before : after;
                if (item is null) list.DecodeProfile = value;
                else item.DecodeProfile = value;
                list.UpdatedAt = DateTimeOffset.UtcNow;
                _library.Touch(list.Id);
            }
        }
    }

    private void ApplyActiveProfile(ResolvedDecodeProfile profile)
    {
        if (_active is null) return;
        _active.ApplyResolvedProfile(profile);
        if (_active.AppliedProfile != _snapshot.AppliedProfile) PublishLocked(SampleLocked());
    }

    public bool TryGetFftData(Span<float> destination)
    {
        lock (_gate)
            return _active?.Stream.TryGetFftData(destination) ?? false;
    }

    public event EventHandler<PlaybackEndedEventArgs>? PlaybackEnded;
    public event EventHandler<PlaybackSessionChangedEventArgs>? MetadataChanged;
    public event EventHandler<PlaybackSessionChangedEventArgs>? ProfileChanged;
    public event EventHandler<PlaybackSessionChangedEventArgs>? TimelineChanged;
    public event EventHandler<PlaybackSessionChangedEventArgs>? StateChanged;
    public event EventHandler<PlaybackSessionChangedEventArgs>? VolumeChanged;
    public event EventHandler<PlaybackSessionChangedEventArgs>? QueueChanged;

    public PlaybackSessionSnapshot GetCurrentSnapshot()
    {
        PlaybackSessionSnapshot snapshot;
        PreparedPlayback? active;
        lock (_gate) { snapshot = _snapshot; active = _active; }
        if (active is null || snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused)) return snapshot;
        var stream = active.Stream;
        var timeline = stream.Timeline;
        var info = stream.AudioInfo;
        lock (_gate)
        {
            if (!ReferenceEquals(active, _active) || snapshot.Revision != _snapshot.Revision) return _snapshot;
            return snapshot with
            {
                State = ToSessionState(stream.State),
                Timeline = _clock?.Peek(timeline with { Duration = timeline.Duration ?? snapshot.Timeline.Duration })
                    ?? snapshot.Timeline,
                AudioInfo = info,
                Quality = AudioQualities.Resolve(info, active.SourceDetails.Source.Quality)
            };
        }
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        await _settings.RegisterAsync("AudioOutput", new AudioOutputConfiguration(),
            AudioOutputConfiguration.Normalize, cancellationToken);
        _engine.Initialize(_settings.Get<AudioOutputConfiguration>());
        await _settings.RegisterAsync(nameof(DecodePreferences), new DecodePreferences(),
            value => value with
            {
                Global = (value.Global ?? new()).Normalize(),
                Corrections = (value.Corrections ?? ImmutableDictionary<string, HeadphoneCorrection>.Empty)
                    .Where(pair => pair.Value?.Normalize() is not null)
                    .ToImmutableDictionary(pair => pair.Key, pair => pair.Value.Normalize()!),
                Presets = value.Presets.IsDefault ? [] : [.. value.Presets.Where(p => p is not null &&
                    !string.IsNullOrWhiteSpace(p.Name) && !p.Gains.IsDefault &&
                    (!p.Parametric || !EqBand.Normalize(p.Bands).IsEmpty) &&
                    p.Gains.Length == DecodeProfile.BandFrequencies.Length && p.Gains.All(g => g is >= -12 and <= 12))]
            },
            cancellationToken);
        await _settings.RegisterAsync(nameof(PlaybackQueueState), new PlaybackQueueState(),
            cancellationToken: cancellationToken);
        await _settings.RegisterAsync(nameof(PlaybackResumeState), new PlaybackResumeState(), value => value with
        {
            Position = value.Position < TimeSpan.Zero ? TimeSpan.Zero : value.Position,
            Status = NormalizeResumeStatus(value.Status)
        }, cancellationToken);
        await _settings.RegisterAsync(nameof(PlaybackPreferences), new PlaybackPreferences(), value => value with
        {
            Volume = double.IsFinite(value.Volume) ? Math.Clamp(value.Volume, 0, 1) : 1,
            Quality = Enum.IsDefined(value.Quality) ? value.Quality : AudioQuality.Automatic
        }, cancellationToken);
        lock (_gate)
        {
            if (_initialized) return;
            ObjectDisposedException.ThrowIf(_stopping, this);
            _queue.Restore(_settings.Get<PlaybackQueueState>());
            _library.PlaylistsSaved += OnPlaylistsSaved;
            RefreshQueuePreferencesLocked(_library.Current.Playlists);
            var resume = _settings.Get<PlaybackResumeState>();
            if (_queue.CurrentItem is { } item && item.Id == resume.ItemId)
            {
                _restoredItemId = item.Id;
                _restoredPosition = item.Track.Duration is { } duration && resume.Position > duration
                    ? duration : resume.Position;
                _restoredStatus = resume.Status;
            }
            _initialized = true;
            PublishLocked(WithQueue(_snapshot with
            {
                Volume = _settings.Get<PlaybackPreferences>().Volume,
                RestoredStatus = _restoredStatus,
                Timeline = new PlaybackTimelineInfo(_restoredPosition, _queue.CurrentItem?.Track.Duration)
            }));
            _monitorTask = Task.Run(MonitorAsync);
        }
    }

    public Task PlayTrackAsync(Track track, PlaybackRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(track);
        lock (_gate)
        {
            EnsureReady();
            cancellationToken.ThrowIfCancellationRequested();
            EndRadioLocked();
            _queue.Replace([track]);
            _queue.SetRequest(request ?? new PlaybackRequest(UseQualityPreference: true));
            return BeginLocked([_queue.CurrentItem!], PlayOrigin.User, cancellationToken);
        }
    }

    public Task PlayPlaylistAsync(IEnumerable<Track> tracks, int startIndex = 0, PlaybackRequest? request = null,
        CancellationToken cancellationToken = default)
    {
        return PlayItemsAsync(tracks.Select(track => new PlaybackQueueItem { Track = track }), startIndex, request, cancellationToken);
    }

    public Task PlayItemsAsync(IEnumerable<PlaybackQueueItem> items, int startIndex = 0, PlaybackRequest? request = null,
        CancellationToken cancellationToken = default) =>
        StartItems(items, startIndex, request, cancellationToken, null);

    public Task PlaySourceAsync(PlaybackQueueItem item, PlaybackSourceCandidate candidate, CancellationToken token)
    {
        var request = new PlaybackRequest(candidate.Source.Quality ?? AudioQuality.Automatic,
            candidate.IsCached ? null : candidate.ProviderId, candidate.SourceId)
            { RequiredIdentity = candidate.Identity };
        // Keep the queue's original identity until the selected preview actually opens.
        return StartItems([item], 0, request, token, candidate.ExpandedTrack);
    }

    private Task StartItems(IEnumerable<PlaybackQueueItem> items, int startIndex, PlaybackRequest? request,
        CancellationToken cancellationToken, Track? preview)
    {
        var values = items.ToArray();
        if (values.Length == 0) throw new InvalidOperationException("Cannot play an empty playlist.");
        lock (_gate)
        {
            EnsureReady();
            cancellationToken.ThrowIfCancellationRequested();
            EndRadioLocked();
            _queue.ReplaceItems(values, startIndex);
            _queue.SetRequest(request ?? new PlaybackRequest(UseQualityPreference: true));
            return BeginLocked([_queue.CurrentItem!], PlayOrigin.User, cancellationToken, preview);
        }
    }

    public Task<Track?> PlayCurrentAsync(CancellationToken cancellationToken = default) =>
        PlayCurrentCore(null, cancellationToken);

    public Task<Track?> PlayQueueItemAsync(Guid itemId, CancellationToken cancellationToken = default) =>
        PlayCurrentCore(itemId, cancellationToken);

    private Task<Track?> PlayCurrentCore(Guid? itemId, CancellationToken token)
    {
        lock (_gate)
        {
            EnsureReady();
            token.ThrowIfCancellationRequested();
            if (itemId is { } id && _queue.Select(id) is null)
                throw new ArgumentException($"Queue item '{id}' was not found.", nameof(itemId));
            return _queue.CurrentItem is { } item
                ? BeginLocked([item], PlayOrigin.User, token) : Task.FromResult<Track?>(null);
        }
    }

    public Task<Track?> NextAsync(CancellationToken cancellationToken = default) => Move(true, cancellationToken);
    public Task<Track?> PreviousAsync(CancellationToken cancellationToken = default) => Move(false, cancellationToken);

    private Task<Track?> Move(bool next, CancellationToken token)
    {
        lock (_gate)
        {
            EnsureReady();
            token.ThrowIfCancellationRequested();
            if (_radio is { } feed) return MoveRadioLocked(feed, next, PlayOrigin.User, token);
            var item = next ? _queue.MoveNext() : _queue.MovePrevious();
            if (item is not null) return BeginLocked([item], PlayOrigin.User, token);
            return next ? StopAtEndAsync(StopLocked(false, token)) : Task.FromResult<Track?>(null);
        }
    }

    private static async Task<Track?> StopAtEndAsync(Task stop) { await stop; return null; }

    private PlayOperation StartOperationLocked(Guid itemId, PlayOrigin origin, TimeSpan resume, CancellationToken token)
    {
        _operation?.Cancel();
        for (var i = _operations.Count - 1; i >= 0; i--)
            if (_operations[i].Completion.IsCompleted)
            {
                _operations[i].Dispose();
                _operations.RemoveAt(i);
            }
        var operation = new PlayOperation(++_requestId, origin, EffectiveRequest(), resume,
            itemId, CancellationTokenSource.CreateLinkedTokenSource(token, _lifetime.Token))
        {
            // Selecting a specific queue item, including Previous, must stay on that item.
            Radio = origin == PlayOrigin.User ? null : _radio
        };
        _operation = operation;
        _operations.Add(operation);
        _completionHandled = false;
        return operation;
    }

    private Task<Track?> BeginLocked(IReadOnlyList<PlaybackQueueItem> candidates, PlayOrigin origin,
        CancellationToken token, Track? preview = null)
    {
        EndPlaybackLocked();
        var preload = TakePreloadLocked(candidates[0], origin);
        var previous = _active;
        _active = null;
        var first = _queue.Select(candidates[0].Id)!;
        var resume = _restoredItemId == first.Id ? _restoredPosition : TimeSpan.Zero;
        if (_restoredItemId != first.Id) ResetRestoredState();
        var operation = StartOperationLocked(first.Id, origin, resume, token);
        SelectLoadingLocked(operation);
        operation.Completion = Task.Run(() => RunPlaybackAsync(operation, candidates, previous, preload, preview));
        // The session owns failures even when an adapter only submits a request.
        _ = operation.Completion.ContinueWith(task => { _ = task.Exception; }, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        return operation.Completion;
    }

    private async Task<Track?> RunPlaybackAsync(PlayOperation operation,
        IReadOnlyList<PlaybackQueueItem> candidates, PreparedPlayback? previous, Preload? preload, Track? preview)
    {
        await ReleasePlaybackAsync(previous, !operation.Automatic && FadePlayback);
        var skipped = operation.Automatic ? preload?.Skipped ?? 0 : 0;
        var extended = false;
        var index = 0;
        while (index < candidates.Count)
        {
            var candidate = candidates[index++];
            PreparedPlayback? prepared = null;
            Track original;
            try
            {
                if (operation.Origin == PlayOrigin.RadioSkip && skipped == 0 && preload is null)
                    await Task.Delay(RadioSkipDelay, operation.Token);
                if (preload is not null)
                {
                    var taken = preload;
                    preload = null;
                    using (taken.Cancellation)
                    using (operation.Token.Register(taken.Cancellation.Cancel))
                        prepared = await taken.Preparation;
                }
                lock (_gate)
                {
                    if (!Owns(operation)) return null;
                    var item = _queue.Select(candidate.Id);
                    if (item is null) continue;
                    original = item.Track;
                    if (operation.ItemId != item.Id)
                    {
                        operation.ItemId = item.Id;
                        SelectLoadingLocked(operation);
                    }
                }
                prepared ??= await _resolver.PrepareAsync(preview ?? original, operation.Request, operation.Token);
                var restore = operation.ResumePosition > TimeSpan.Zero && skipped == 0;
                bool fade;
                lock (_gate)
                {
                    if (!Owns(operation)) return null;
                    prepared.ApplyResolvedProfile(EffectiveProfile(candidate.PlaylistEntry));
                    fade = !operation.Automatic && FadePlayback;
                    prepared.Stream.Activate(_snapshot.Volume, fade, startPaused: restore);
                    _active = prepared;
                }
                if (restore)
                    await prepared.Stream.SeekAsync(operation.ResumePosition, operation.Token);
                var playlistsChanged = false;
                lock (_gate)
                {
                    if (!Owns(operation)) return null;
                    if (restore) prepared.Stream.Resume(fade);
                    playlistsChanged = CommitPlayingLocked(operation, original, prepared, restore);
                }
                var updated = prepared.Track;
                prepared = null; // The session now owns the activated stream.
                if (playlistsChanged) await SaveDiscoveredIdsAsync();
                return updated;
            }
            catch (OperationCanceledException) when (operation.Token.IsCancellationRequested)
            {
                lock (_gate)
                    if (ReferenceEquals(_operation, operation))
                    {
                        EndPlaybackLocked();
                        _active = null;
                        PublishLocked(_snapshot with { State = PlaybackState.Stopped, Error = null });
                    }
                return null;
            }
            catch (Exception exception)
            {
                lock (_gate)
                {
                    if (!Owns(operation)) return null;
                    EndPlaybackLocked();
                    _active = null;
                }
                if ((operation.Automatic || operation.Radio is not null) &&
                    exception is PlaybackSourceUnavailableException)
                {
                    skipped++;
                    _logger.LogInformation("Skipping unavailable track {TrackId}: {Error}", candidate.Track.Id,
                        exception.Message);
                    if (!CanSkipUnavailable(operation.Radio, skipped)) break;
                    if (operation.Radio is not null && !extended && index == candidates.Count)
                    {
                        // The original candidate list predates a refill. Give the next batch one chance.
                        extended = true;
                        candidates = await RemainingRadioAsync(operation);
                        index = 0;
                    }
                    continue;
                }
                lock (_gate)
                    if (Owns(operation))
                        PublishLocked(_snapshot with
                        {
                            State = PlaybackState.Failed, Error = exception.Message
                        });
                if (!operation.Automatic) throw;
                _logger.LogWarning(exception, "Automatic playback failed.");
                return null;
            }
            finally { DisposePlayback(prepared); }
        }
        lock (_gate)
            if (Owns(operation))
                PublishLocked(_snapshot with
                {
                    State = PlaybackState.Failed,
                    Error = PlaybackResolver.NoPlayableSource
                });
        return null;
    }

    private static bool CanSkipUnavailable(RadioFeed? radio, int skipped) =>
        radio is null || skipped < RadioSkipLimit;

    private bool CommitPlayingLocked(PlayOperation operation, Track original, PreparedPlayback prepared, bool restored = false)
    {
        ResetRestoredState();
        var playlistsChanged = CommitDiscoveredIdsLocked(original, prepared.Track);
        var timeline = prepared.Stream.Timeline;
        _clock = new PlaybackClock(TimeProvider.System);
        var start = _clock.Start(timeline with { Duration = timeline.Duration ?? original.Duration },
            restored, prepared.AppliedProfile?.Profile.Speed ?? 1);
        PublishLocked(WithQueue(_snapshot with
        {
            State = PlaybackState.Playing, RequestId = operation.Id, Error = null, RestoredStatus = null,
            SourceDetails = prepared.SourceDetails,
            Quality = prepared.SourceDetails.Source.Quality,
            AudioInfo = prepared.Stream.AudioInfo,
            Timeline = start
        }));
        UpdateSettingsLocked();
        PrefetchRadioLocked();
        MonitorPreloadLocked();
        return playlistsChanged;
    }

    private bool CommitDiscoveredIdsLocked(Track original, Track expanded)
    {
        if (ReferenceEquals(original, expanded) || original.Id != expanded.Id ||
            _queue.CurrentItem is not { } current || !ReferenceEquals(current.Track, original)) return false;
        // A repeat-one preload may predate a lyrics update. Never replace the latest track snapshot.
        if (expanded.ExternalIdentities.SequenceEqual(original.ExternalIdentities) ||
            !original.ExternalIdentities.All(group => expanded.ExternalIdentities.Any(group.IsSubsetOf))) return false;

        try
        {
            using var mutation = _library.BeginMutation();
            if (current.PlaylistEntry is { } entry)
            {
                var saved = _library.Current.Playlists.FirstOrDefault(p => p.Id == entry.PlaylistId)?
                    .Items.FirstOrDefault(i => i.Id == entry.ItemId);
                if (saved is null || saved.Track.Id != original.Id ||
                    !saved.Track.ExternalIdentities.SequenceEqual(original.ExternalIdentities)) return false;
            }

            var updated = original with { ExternalIdentities = expanded.ExternalIdentities };
            _queue.UpdateTrack(current.Id, updated);
            return _playlists.EnrichExternalIds(original, updated);
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not merge discovered music IDs.");
            return false;
        }
    }

    private async Task SaveDiscoveredIdsAsync()
    {
        try { await _library.SaveAsync(_lifetime.Token); }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not save discovered music IDs."); }
    }

    private void SelectLoadingLocked(PlayOperation operation)
    {
        PublishLocked(WithQueue(_snapshot with
        {
            RequestId = operation.Id, State = PlaybackState.Loading, Error = null, RestoredStatus = null,
            SourceDetails = null, Quality = null, AudioInfo = null,
            Timeline = new PlaybackTimelineInfo(_restoredItemId == _queue.CurrentItem?.Id ? _restoredPosition : TimeSpan.Zero,
                _queue.CurrentItem?.Track.Duration)
        }));
        UpdateSettingsLocked();
        PrefetchRadioLocked();
    }

    private bool Owns(PlayOperation operation) =>
        ReferenceEquals(_operation, operation) && operation.ItemId == _queue.CurrentItem?.Id &&
        !operation.Token.IsCancellationRequested && !_stopping;

    public Task PauseAsync(CancellationToken cancellationToken = default) =>
        ChangeStreamAsync((active, _) => active.Stream.PauseAsync(FadePlayback), cancellationToken);

    public Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            EnsureReady();
            if (_snapshot.State == PlaybackState.Loading) return Task.CompletedTask;
            if (_active is null) return PlayCurrentCore(null, cancellationToken);
            if (_snapshot.State == PlaybackState.Paused) RetainPreloadLocked(_snapshot.Timeline.Position);
        }
        return ChangeStreamAsync((active, token) =>
        {
            active.Stream.Resume(FadePlayback);
            return Task.CompletedTask;
        }, cancellationToken);
    }

    public Task StopAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            EnsureReady();
            return StopLocked(false, cancellationToken);
        }
    }

    private Task StopLocked(bool clearQueue, CancellationToken token, bool manual = true)
    {
        token.ThrowIfCancellationRequested();
        EndPlaybackLocked();
        EndRadioLocked();
        CancelPreloadLocked(keepCurrent: false);
        _operation?.Cancel();
        _operation = null;
        var previous = _active;
        _active = null;
        if (clearQueue) _queue.Clear();
        ResetRestoredState();
        PublishLocked(WithQueue(_snapshot with
        {
            // Stop also supersedes a pending radio start waiting for its first batch.
            RequestId = ++_requestId, State = PlaybackState.Stopped, Error = null, SourceDetails = null,
            Quality = null, AudioInfo = null, RestoredStatus = null,
            Timeline = new PlaybackTimelineInfo(TimeSpan.Zero, _queue.CurrentItem?.Track.Duration)
        }));
        UpdateSettingsLocked();
        if (previous is null) return Task.CompletedTask;
        var fade = manual && FadePlayback;
        var cleanup = Task.Run(() => ReleasePlaybackAsync(previous, fade));
        TrackCleanupLocked(cleanup);
        return cleanup;
    }

    public Task SeekAsync(TimeSpan position, CancellationToken cancellationToken = default)
    {
        if (position < TimeSpan.Zero) throw new ArgumentOutOfRangeException(nameof(position));
        return ChangeStreamAsync(async (active, token) =>
        {
            try
            {
                Task seek;
                lock (_gate)
                {
                    if (!ReferenceEquals(active, _active)) return;
                    RetainPreloadLocked(position);
                    _clock?.BeginSeek(active.Stream.Timeline);
                    seek = active.Stream.SeekAsync(position, token);
                }
                await seek;
            }
            finally
            {
                lock (_gate)
                    if (ReferenceEquals(active, _active))
                        _clock?.EndSeek(active.Stream.Timeline, active.Stream.State == PlayerState.Playing);
            }
        }, cancellationToken);
    }

    private async Task ChangeStreamAsync(Func<PreparedPlayback, CancellationToken, Task> change, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        PreparedPlayback? active;
        PlayOperation? operation;
        lock (_gate) { EnsureReady(); active = _active; operation = _operation; }
        if (active is null || operation is null) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, operation.Token);
        try
        {
            linked.Token.ThrowIfCancellationRequested();
            await change(active, linked.Token);
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { return; }
        catch (Exception exception)
        {
            lock (_gate)
                if (Owns(operation)) PublishLocked(_snapshot with { Error = exception.Message });
            throw;
        }
        lock (_gate)
        {
            if (!Owns(operation) || !ReferenceEquals(active, _active)) return;
            _completionHandled = false;
            PublishLocked(SampleLocked());
            UpdateSettingsLocked();
            MonitorPreloadLocked();
        }
    }

    public void SetVolume(double volume)
    {
        if (!double.IsFinite(volume) || volume is < 0 or > 1) throw new ArgumentOutOfRangeException(nameof(volume));
        lock (_gate)
        {
            EnsureReady();
            _active?.Stream.SetVolume(volume);
            PublishLocked(_snapshot with { Volume = volume });
            UpdateSettingsLocked();
        }
    }

    public Task SetModeAsync(PlaybackMode mode, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            EnsureReady(); cancellationToken.ThrowIfCancellationRequested();
            EndRadioLocked();
            if (_queue.Mode != mode) CancelPreloadLocked();
            _queue.SetMode(mode);
            PublishLocked(WithQueue(_snapshot));
            UpdateSettingsLocked();
            MonitorPreloadLocked();
        }
        return Task.CompletedTask;
    }

    public Task ClearQueueAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) { EnsureReady(); return StopLocked(true, cancellationToken); }
    }

    public Task InsertQueueItemsAsync(IReadOnlyList<PlaybackQueueItem> items, bool next,
        CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            EnsureReady();
            cancellationToken.ThrowIfCancellationRequested();
            if (items.Count == 0) return Task.CompletedTask;
            CancelPreloadLocked();
            if (_queue.CurrentItem is null) _queue.SetRequest(new PlaybackRequest(UseQualityPreference: true));
            _queue.InsertItems(items, next);
            PublishLocked(WithQueue(_snapshot));
            UpdateSettingsLocked();
            MonitorPreloadLocked();
            return Task.CompletedTask;
        }
    }

    public Task RemoveQueueItemAsync(Guid itemId, CancellationToken cancellationToken = default)
    {
        lock (_gate)
        {
            EnsureReady();
            cancellationToken.ThrowIfCancellationRequested();
            var wasCurrent = _queue.CurrentItem?.Id == itemId;
            if (!_queue.Remove(itemId)) return Task.CompletedTask;

            CancelPreloadLocked(keepCurrent: !wasCurrent);
            if (wasCurrent)
            {
                if (_snapshot.State is PlaybackState.Playing or PlaybackState.Loading && _queue.CurrentItem is { } next)
                    return BeginLocked([next], PlayOrigin.User, CancellationToken.None);
                return StopLocked(false, CancellationToken.None);
            }

            PublishLocked(WithQueue(_snapshot));
            UpdateSettingsLocked();
            MonitorPreloadLocked();
            return Task.CompletedTask;
        }
    }

    public Task CaptureStateAsync(CancellationToken cancellationToken = default)
    {
        lock (_gate) { EnsureReady(); cancellationToken.ThrowIfCancellationRequested(); UpdateSettingsLocked(); }
        return Task.CompletedTask;
    }

    private async Task MonitorAsync()
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
        try
        {
            while (await timer.WaitForNextTickAsync(_lifetime.Token))
                try
                {
                    lock (_gate)
                    {
                        if (_stopping) return;
                        if (_radio?.Cancellation.IsCancellationRequested == true ||
                            _snapshot.CurrentQueueItemId != _queue.CurrentItem?.Id ||
                            _operation is { Token.IsCancellationRequested: true } &&
                            _snapshot.State is PlaybackState.Loading or PlaybackState.Playing or PlaybackState.Paused)
                        {
                            _ = StopLocked(false, CancellationToken.None);
                            continue;
                        }
                        TryAdvancePreloadLocked();
                        var timeline = _active?.Stream.Timeline;
                        if (_snapshot.State == PlaybackState.Playing && !_completionHandled &&
                            timeline is { HasEnded: true })
                        {
                            _completionHandled = true;
                            EndPlaybackLocked(timeline);
                            if (_preload is { } plan && !IsCurrentLocked(plan)) CancelPreloadLocked(keepCurrent: false);
                            var candidates = _preload?.Remaining ?? NextCandidatesLocked();
                            if (candidates.Count > 0) _ = BeginLocked(candidates, PlayOrigin.AutoAdvance, _lifetime.Token);
                            else if (_radio is { } feed) _ = MoveRadioLocked(feed, true, PlayOrigin.AutoAdvance, _lifetime.Token);
                            else _ = StopLocked(false, CancellationToken.None, manual: false);
                        }
                        else
                        {
                            PublishLocked(WithQueue(SampleLocked(timeline)));
                            MonitorPreloadLocked();
                        }
                        UpdateSettingsLocked();
                    }
                }
                catch (Exception exception) { _logger.LogWarning(exception, "Could not refresh playback."); }
        }
        catch (OperationCanceledException) when (_lifetime.IsCancellationRequested) { }
    }

    private PlaybackSessionSnapshot SampleLocked(PlayerTimeline? sampled = null)
    {
        if (_active is null || _snapshot.State == PlaybackState.Loading) return _snapshot;
        var stream = _active.Stream;
        var timeline = sampled ?? stream.Timeline;
        var info = stream.AudioInfo;
        var state = stream.State;
        timeline = timeline with { Duration = timeline.Duration ?? _snapshot.CurrentTrack?.Duration };
        var progress = _clock?.Sample(timeline, state == PlayerState.Playing,
            _active.AppliedProfile?.Profile.Speed ?? 1);
        return _snapshot with
        {
            State = ToSessionState(state), AudioInfo = info,
            Quality = AudioQualities.Resolve(info, _active.SourceDetails.Source.Quality),
            Timeline = progress ?? _snapshot.Timeline
        };
    }

    private PlaybackSessionSnapshot WithQueue(PlaybackSessionSnapshot snapshot)
    {
        var state = _queue.Snapshot();
        if (snapshot.QueueItems is ImmutableArray<PlaybackQueueItem> items && items == state.Items &&
            snapshot.CurrentQueueItemId == state.CurrentItemId)
            return snapshot with { Mode = state.Mode, RequiredSourceProviderId = state.Request.RequiredSourceProviderId };
        var item = state.Items.FirstOrDefault(item => item.Id == state.CurrentItemId);
        return snapshot with
        {
            CurrentTrack = item?.Track, CurrentQueueItemId = item?.Id,
            CurrentIndex = item is null ? -1 : state.Items.IndexOf(item), QueueCount = state.Items.Length,
            QueueItems = state.Items, Mode = state.Mode, RequiredSourceProviderId = state.Request.RequiredSourceProviderId
        };
    }

    private void PublishLocked(PlaybackSessionSnapshot snapshot)
    {
        var applied = snapshot.State is PlaybackState.Playing or PlaybackState.Paused ? _active?.AppliedProfile : null;
        snapshot = snapshot with
        {
            AppliedProfile = applied, PlaybackSpeed = applied?.Profile.Speed ?? 1, IsRadio = _radio is not null,
            RadioAccount = _radio is { } feed && snapshot.CurrentQueueItemId is { } id &&
                           feed.Recommendations.Contains(id) ? feed.Account : default
        };
        var previous = _snapshot;
        if (snapshot == previous) return;
        // Queue arrays are snapshots; compare their contents rather than their allocation identity.
        if (!ReferenceEquals(snapshot.QueueItems, previous.QueueItems) && snapshot.QueueItems.SequenceEqual(previous.QueueItems))
            snapshot = snapshot with { QueueItems = previous.QueueItems };
        if (snapshot == previous) return;
        _snapshot = snapshot with { Revision = previous.Revision + 1 };
        _notifications.Writer.TryWrite(new(previous, _snapshot));
    }

    private async Task NotifyAsync()
    {
        await foreach (var (previous, current, completed) in _notifications.Reader.ReadAllAsync())
        {
            if (completed.HasValue)
            {
                Raise(PlaybackEnded, new PlaybackEndedEventArgs(current, completed.Value));
                continue;
            }
            var args = new PlaybackSessionChangedEventArgs(current);
            if (previous.RequestId != current.RequestId || previous.CurrentTrack != current.CurrentTrack ||
                previous.CurrentQueueItemId != current.CurrentQueueItemId || previous.SourceDetails != current.SourceDetails ||
                previous.AudioInfo != current.AudioInfo || previous.Quality != current.Quality)
                Raise(MetadataChanged, args);
            if (previous.IsRadio != current.IsRadio || previous.RadioAccount != current.RadioAccount ||
                previous.Mode != current.Mode || previous.CurrentQueueItemId != current.CurrentQueueItemId ||
                !ReferenceEquals(previous.QueueItems, current.QueueItems)) Raise(QueueChanged, args);
            if (previous.State != current.State || previous.Error != current.Error) Raise(StateChanged, args);
            if (previous.RequestId != current.RequestId || previous.Timeline != current.Timeline || previous.PlaybackSpeed != current.PlaybackSpeed)
                Raise(TimelineChanged, args);
            if (previous.AppliedProfile != current.AppliedProfile) Raise(ProfileChanged, args);
            if (previous.Volume != current.Volume) Raise(VolumeChanged, args);
        }
    }

    private void Raise<T>(EventHandler<T>? handlers, T args) where T : EventArgs
    {
        if (handlers is null) return;
        foreach (EventHandler<T> handler in handlers.GetInvocationList())
            try { handler(this, args); }
            catch (Exception exception) { _logger.LogWarning(exception, "A playback subscriber failed."); }
    }

    public PlaybackRequest GetDefaultRequest()
    {
        var preferences = _settings.Get<PlaybackPreferences>();
        return new PlaybackRequest(preferences.Quality) { PreferCachedResources = preferences.PreferCachedResources };
    }

    private PlaybackRequest EffectiveRequest()
    {
        var request = _queue.Request;
        var preferences = _settings.Get<PlaybackPreferences>();
        request = request with { PreferCachedResources = request.PreferCachedResources || preferences.PreferCachedResources };
        return request.UseQualityPreference ? request with
        {
            Quality = preferences.Quality, UseQualityPreference = false
        } : request;
    }

    private void UpdateSettingsLocked()
    {
        if (!_initialized) return;
        var state = _queue.Snapshot();
        _settings.Apply<PlaybackQueueState>(current =>
            current.CurrentItemId == state.CurrentItemId && current.Mode == state.Mode &&
            current.PlayNextIds.SequenceEqual(state.PlayNextIds) &&
            current.ShuffleCursor == state.ShuffleCursor && current.Request == state.Request &&
            (current.Items == state.Items || current.Items.SequenceEqual(state.Items)) &&
            (current.ShuffleOrder == state.ShuffleOrder || current.ShuffleOrder.SequenceEqual(state.ShuffleOrder)) ? current : state);
        var status = NormalizeResumeStatus(_snapshot.RestoredStatus ?? _snapshot.State);
        var resume = new PlaybackResumeState(_snapshot.CurrentQueueItemId, _snapshot.Timeline.Position, status);
        if (_restoredItemId == _snapshot.CurrentQueueItemId && _restoredStatus is { } restoredStatus)
            resume = new PlaybackResumeState(_restoredItemId, _restoredPosition, restoredStatus);
        _settings.Apply<PlaybackResumeState>(current => current == resume ? current : resume);
        _settings.Apply<PlaybackPreferences>(current => current.Volume == _snapshot.Volume ? current : current with { Volume = _snapshot.Volume });
    }

    private void ResetRestoredState() { _restoredItemId = null; _restoredPosition = TimeSpan.Zero; _restoredStatus = null; }
    private static PlaybackState NormalizeResumeStatus(PlaybackState state) =>
        state is PlaybackState.Playing or PlaybackState.Paused ? state : PlaybackState.Stopped;
    private void EnsureReady()
    {
        ObjectDisposedException.ThrowIf(_stopping, this);
        if (!_initialized) throw new InvalidOperationException("PlaybackSessionService has not been initialized.");
    }
    private static PlaybackState ToSessionState(PlayerState state) => state switch
    {
        PlayerState.Playing => PlaybackState.Playing, PlayerState.Paused => PlaybackState.Paused, _ => PlaybackState.Stopped
    };
    private void DisposePlayback(PreparedPlayback? playback)
    {
        try { playback?.Dispose(); }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not release an audio stream."); }
    }

    private async Task ReleasePlaybackAsync(PreparedPlayback? playback, bool fade)
    {
        try
        {
            if (fade && playback is not null)
                await playback.Stream.PauseAsync(fadeOut: true).ConfigureAwait(false);
        }
        catch (Exception exception) { _logger.LogWarning(exception, "Could not fade out the audio stream."); }
        finally { DisposePlayback(playback); }
    }

    // Always publish the final interval before replacing the stream or selecting another item.
    private void EndPlaybackLocked(PlayerTimeline? final = null)
    {
        if (_clock is null || _active is null) return;
        final ??= _active.Stream.Timeline;
        var timeline = _clock.Sample(final with { Duration = final.Duration ?? _snapshot.Timeline.Duration },
            false, _snapshot.PlaybackSpeed);
        _clock = null;
        PublishLocked(_snapshot with { Timeline = timeline });
        _notifications.Writer.TryWrite(new(_snapshot, _snapshot, final.HasEnded));
    }

    public Task PrepareForShutdownAsync()
    {
        lock (_gate) return _shutdown ??= ShutdownAsync();
    }

    private async Task ShutdownAsync()
    {
        PreparedPlayback? active;
        Task[] tasks;
        lock (_gate)
        {
            _stopping = true;
            EndPlaybackLocked();
            EndRadioLocked();
            _library.PlaylistsSaved -= OnPlaylistsSaved;
            CancelPreloadLocked(keepCurrent: false);
            if (_initialized) UpdateSettingsLocked();
            _operation?.Cancel();
            _operation = null;
            active = _active;
            _active = null;
            tasks = _operations.Select(operation => (Task)operation.Completion).Concat(_cleanups).ToArray();
        }
        await _lifetime.CancelAsync();
        await ReleasePlaybackAsync(active, active is not null && FadePlayback);
        if (_monitorTask is not null) await _monitorTask;
        try { await Task.WhenAll(tasks); }
        catch (Exception) { /* Request failures are already published and observed. */ }
        foreach (var operation in _operations) operation.Dispose();
        _notifications.Writer.TryComplete();
        await _notificationTask;
    }

    public async ValueTask DisposeAsync() { await PrepareForShutdownAsync(); _lifetime.Dispose(); }

    private enum PlayOrigin { User, AutoAdvance, RadioStart, RadioSkip }
    private sealed class PlayOperation(long id, PlayOrigin origin, PlaybackRequest request, TimeSpan resumePosition, Guid itemId,
        CancellationTokenSource cancellation) : IDisposable
    {
        public long Id { get; } = id;
        public PlayOrigin Origin { get; } = origin;
        public bool Automatic => Origin == PlayOrigin.AutoAdvance;
        public RadioFeed? Radio { get; init; }
        public PlaybackRequest Request { get; } = request;
        public TimeSpan ResumePosition { get; } = resumePosition;
        public Guid ItemId { get; set; } = itemId;
        public CancellationToken Token { get; } = cancellation.Token;
        public Task<Track?> Completion { get; set; } = Task.FromResult<Track?>(null);
        private Task _cancellation = Task.CompletedTask;
        public void Cancel() => _cancellation = cancellation.CancelAsync();
        public void Dispose()
        {
            if (_cancellation.IsCompleted) cancellation.Dispose();
            else _ = _cancellation.ContinueWith(_ => cancellation.Dispose(), TaskScheduler.Default);
        }
    }
}
