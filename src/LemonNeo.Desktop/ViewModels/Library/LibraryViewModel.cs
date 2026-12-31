using CommunityToolkit.Mvvm.Input;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Library;

public sealed class LibraryViewModel : TrackListViewModel
{
    private readonly Guid? _playlistId;
    private Track? _lastPlaybackTrack;
    private Guid[] _queueIds = [];
    private IReadOnlyList<Guid>? _previewOrder;
    private Task? _savingOrder;
    private TaskCompletionSource? _flushOrder;
    private long _lastDrag;

    public LibraryViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        string route, Guid? playlistId = null)
        : base(context, navigation, playback, route)
    {
        _playlistId = playlistId;
        PlayEntireCommand = new AsyncRelayCommand(() => PlayRowsAsync(null, true));
        RemoveTrackCommand = new AsyncRelayCommand(RemoveSelectedTrackAsync);
        MoveTrackUpCommand = new AsyncRelayCommand(() => MoveSelectedTrackAsync(-1));
        MoveTrackDownCommand = new AsyncRelayCommand(() => MoveSelectedTrackAsync(1));
        NewTrackCommand = new RelayCommand(() =>
        {
            if (!CanEditPlaylist) return;
            _ = Navigation.OpenEditorAsync(new TrackRow(
                new Track { Id = new MusicItemId("library", Guid.NewGuid().ToString("N")), Title = "" }, 0, _text,
                PlaylistId: SelectedPlaylist!.Id), true);
        });
        RefreshCommand = new AsyncRelayCommand(ReloadLibraryAsync);
        SyncPlaylistCommand = new AsyncRelayCommand(() => _playlistId is { } id
            ? Synchronization.SynchronizeAsync(id) : Task.CompletedTask);
        ToggleSyncPauseCommand = new AsyncRelayCommand(() => _playlistId is { } id && Mirror is { } mirror
            ? Synchronization.SetPausedAsync(id, !mirror.IsPaused) : Task.CompletedTask);
        DetachPlaylistCommand = new AsyncRelayCommand(() => ExecuteAsync(async ct =>
        {
            if (_playlistId is not { } id) return;
            await _host.Get<PlaylistSyncService>().DetachAsync(id, ct);
            Context.RefreshLibrary();
        }));
        CopyPlaylistCommand = new AsyncRelayCommand(() => ExecuteAsync(async ct =>
        {
            if (_playlistId is not { } id) return;
            var copy = _host.Get<PlaylistService>().CreateEditableCopy(id);
            _host.Get<PlaylistService>().Update(copy.Id,
                _text.Format(LanguageManager.Keys.EditablePlaylistCopyName, copy.Name), copy.Description);
            await _host.Get<LibraryService>().SaveAsync(ct);
            Context.RefreshLibrary();
            await Navigation.NavigateAsync(DesktopRoutes.Library, copy.Id);
        }));
        Playback.MetadataChanged += OnPlaybackChanged;
        Playback.QueueChanged += OnPlaybackChanged;
        RefreshTracks();
    }

    public Playlist? SelectedPlaylist => Playlists.FirstOrDefault(p => p.Id == _playlistId);
    public bool IsLibrary => Route == DesktopRoutes.Library;
    public bool IsQueue => Route == DesktopRoutes.Queue;
    public PlaylistSynchronizationViewModel Synchronization => Context.Synchronization;
    public PlaylistMirror? Mirror => _playlistId is { } id ? _host.Get<PlaylistSyncService>().GetMirror(id) : null;
    public bool IsMirrored => Mirror is not null;
    public string SyncPauseLabel => _text[Mirror?.IsPaused == true ? "ResumePlaylistSync" : "PausePlaylistSync"];
    public string? SyncDescription => Mirror switch
    {
        { LastSynchronizedAt: { } syncedAt } =>
            _text.Format(LanguageManager.Keys.PlaylistLastSynced, FormatSyncAge(syncedAt)),
        not null => _text[LanguageManager.Keys.PlaylistNeverSynced],
        _ => null
    };

    public string? SyncDetails => Mirror is { } mirror
        ? _text.Format(LanguageManager.Keys.PlaylistSyncStatus,
            mirror.SourceKind == PlaylistSourceKind.Folder ? mirror.DirectoryPath : mirror.ProviderId,
            _text[mirror.IsPaused || Synchronization.IsPaused ? "PlaylistSyncPaused" : "PlaylistSyncAutomatic"],
            mirror.LastSynchronizedAt is { } syncedAt ? FormatSyncAge(syncedAt) : "—") +
          (mirror.LastError is { } error ? Environment.NewLine + error : "")
        : null;
    public bool CanEditPlaylist => CanInteract && IsLibrary && SelectedPlaylist is not null && !IsMirrored;
    public bool IsOnlineEditable => CanInteract && IsLibrary && SelectedPlaylist is { } playlist &&
                                    _host.Get<PlaylistSyncService>().IsOnlineEditable(playlist.Id);
    public bool CanEditPlaylistDetails => CanEditPlaylist || IsOnlineEditable;
    public bool CanEditMembership => CanInteract && IsLibrary && SelectedPlaylist is { } playlist &&
                                     _host.Get<PlaylistSyncService>().CanEditMembership(playlist.Id);
    public bool CanEditPlaylistArtwork => CanInteract && HasSelectedPlaylist && !_host.Get<PlaylistService>()
        .IsArtworkReadOnly(SelectedPlaylist!.Id);
    public ArtworkService ArtworkLoader => _host.Get<ArtworkService>();
    public Uri? PlaylistArtworkUri => PlaylistArtworkFiles.ResolveForDisplay(_host.StorageLocations.LibraryDirectory,
        SelectedPlaylist);
    internal Uri? CustomPlaylistArtworkUri => PlaylistArtworkFiles.Resolve(_host.StorageLocations.LibraryDirectory,
        SelectedPlaylist?.ArtworkUri);
    public bool CanMatchPlaylist => CanInteract && HasSelectedPlaylist && SelectedPlaylist!.Items.Count > 0;
    public bool HasSelectedPlaylist => IsLibrary && SelectedPlaylist is not null;
    public AsyncRelayCommand PlayEntireCommand { get; }
    public bool HasNarrowScope => HasSelectedPlaylist && (IsSelectionMode || !string.IsNullOrWhiteSpace(Filter));
    public string PlayLabel => IsQueue ? _text[LanguageManager.Keys.PlayAll] :
        IsSelectionMode ? _text.Format(LanguageManager.Keys.PlayMarked, ActionTracks.Count) :
        !string.IsNullOrWhiteSpace(Filter) ? _text.Format(LanguageManager.Keys.PlayFiltered, Tracks.Count) :
        _text[LanguageManager.Keys.PlayAll];
    protected override bool HasPlayableTracks => IsSelectionMode && !IsQueue ? HasActionTracks : HasTracks;

    public bool CanEditTrack => CanInspectTrack && SelectedTrack!.PlaylistId is not null &&
                                SelectedTrack.PlaylistItemId is not null &&
                                !_host.Get<PlaylistService>().IsReadOnly(SelectedTrack.PlaylistId.Value);

    public bool CanRemoveTracks => CanEditMembership && HasActionTracks;
    public TrackSort Sort { get; private set; }
    public bool IsSorted => Sort != TrackSort.Manual;
    public string? ReorderHint => CanReorderTracks ? _text[LanguageManager.Keys.DragTracksToReorder] : null;
    public bool CanChangeOrder => CanEditPlaylist || CanEditMembership && string.IsNullOrWhiteSpace(Filter);
    public bool CanReorderTracks => CanChangeOrder && !IsSorted && (IsSelectionMode || IsMirrored) &&
        string.IsNullOrWhiteSpace(Filter);
    public bool CanMoveTrack => CanEditTrack || IsMirrored && CanChangeOrder && !IsSorted && CanInspectTrack &&
        SelectedTrack?.PlaylistItemId is not null && SelectedTrack.PlaylistId == SelectedPlaylist?.Id;
    public bool CanMoveUp => CanMoveTrack && SelectedTrack!.Number > 1;
    public bool CanMoveDown => CanMoveTrack && SelectedTrack!.Number < SelectedPlaylist?.Items.Count;
    public override string PageTitle => SelectedPlaylist?.Name ?? base.PageTitle;
    public override string PageDescription => IsLibrary ? SelectedPlaylist?.Description ?? "" : base.PageDescription;

    public string EmptyTitle =>
        _text[
            !string.IsNullOrWhiteSpace(Filter) ? "NoResults" :
            IsQueue ? "EmptyQueue" :
            SelectedPlaylist is null ? "EmptyLibrary" : "PlaylistEmpty"];

    public string EmptyDescription =>
        _text[
            !string.IsNullOrWhiteSpace(Filter) ? "NoResultsDescription" :
            IsQueue ? "EmptyQueueDescription" :
            SelectedPlaylist is null ? "EmptyLibraryDescription" : "PlaylistEmptyDescription"];

    public AsyncRelayCommand RemoveTrackCommand { get; }
    public AsyncRelayCommand MoveTrackUpCommand { get; }
    public AsyncRelayCommand MoveTrackDownCommand { get; }
    public RelayCommand NewTrackCommand { get; }
    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand SyncPlaylistCommand { get; }
    public AsyncRelayCommand ToggleSyncPauseCommand { get; }
    public AsyncRelayCommand DetachPlaylistCommand { get; }
    public AsyncRelayCommand CopyPlaylistCommand { get; }

    protected override IEnumerable<TrackRow> GetTracks()
    {
        return IsQueue
            ? _host.Get<PlaybackSessionService>().Queue.Items
                .Select((i, index) => new TrackRow(i.Track, index + 1, _text, i.Id, playbackEntry: i.PlaylistEntry))
            : SelectedPlaylist is { } playlist
                ? DisplayOrder(playlist)
                    .Select((i, index) =>
                        new TrackRow(i.Track, index + 1, _text, PlaylistId: playlist.Id, PlaylistItemId: i.Id))
                : [];
    }

    private IEnumerable<PlaylistItem> DisplayOrder(Playlist playlist)
    {
        if (!IsSorted && _previewOrder is { } ids && playlist.Items.Count == ids.Count)
        {
            var byId = playlist.Items.ToDictionary(item => item.Id);
            if (ids.All(byId.ContainsKey)) return ids.Select(id => byId[id]);
        }
        return TrackSorting.Order(playlist, Sort);
    }

    public override Task PlayAsync(TrackRow? selected = null) => PlayRowsAsync(selected, false);

    private Task PlayRowsAsync(TrackRow? selected, bool entire)
    {
        if (selected is null && !entire) ApplyFilter();
        return Playback.ExecutePlaybackAsync(async ct =>
        {
            var session = _host.Get<PlaybackSessionService>();
            if (IsQueue)
            {
                if ((selected ?? Tracks.FirstOrDefault())?.QueueItemId is { } id)
                    await session.PlayQueueItemAsync(id, ct);
                return;
            }

            IList<TrackRow> rows = entire ? UnfilteredTracks :
                IsSelectionMode && selected is null ? ActionTracks.ToArray() : Tracks;
            var index = selected is null ? 0 : rows.IndexOf(selected);
            if (rows.Count == 0 || index < 0) return;
            var tracks = rows.Select(row => row.ToQueueItem()).ToArray();
            await session.PlayItemsAsync(tracks, index, cancellationToken: ct);
        });
    }

    private sealed record LibraryState(TrackSort Sort, object Tracks);

    internal override object CaptureNavigationState() => new LibraryState(Sort, base.CaptureNavigationState());

    internal override void RestoreNavigationState(object? state)
    {
        if (state is not LibraryState saved) return;
        if (Sort != saved.Sort) SortBy(saved.Sort);
        base.RestoreNavigationState(saved.Tracks);
    }

    internal void SortBy(TrackSort sort)
    {
        Sort = sort;
        RefreshProjection();
        OnPropertyChanged(nameof(IsSorted));
    }

    internal Task SaveOrderAsync()
    {
        if (SelectedPlaylist is not { } playlist || !CanChangeOrder || !IsSorted) return Task.CompletedTask;
        var previous = TrackSorting.Order(playlist, TrackSort.Manual).Select(i => i.Id).ToArray();
        var target = UnfilteredTracks.Select(r => r.PlaylistItemId!.Value).ToArray();
        if (IsMirrored)
        {
            SortBy(TrackSort.Manual);
            return SaveOnlineOrderAsync(playlist.Id, previous, target, immediate: true);
        }
        return ExecuteAsync(async ct =>
        {
            var service = _host.Get<PlaylistService>();
            service.SaveOrder(playlist.Id, target);
            try { await _host.Get<LibraryService>().SaveAsync(ct); }
            catch
            {
                service.SaveOrder(playlist.Id, previous);
                throw;
            }
            SortBy(TrackSort.Manual);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
        });
    }

    protected override void OnSelectionModeChanged(bool active)
    {
        if (!active) _flushOrder?.TrySetResult();
    }

    // Preview changes on this page only. Coalesce consecutive drags without holding the library
    // gate or disabling the list. At most one request is in flight, followed by the latest order.
    private Task SaveOnlineOrderAsync(Guid playlistId, IReadOnlyList<Guid> original, IReadOnlyList<Guid> target,
        bool immediate = false)
    {
        if (_savingOrder is null && original.SequenceEqual(target)) return Task.CompletedTask;
        _previewOrder = target;
        _lastDrag = Environment.TickCount64;
        RefreshTracks();
        _flushOrder ??= new(TaskCreationOptions.RunContinuationsAsynchronously);
        if (immediate) _flushOrder.TrySetResult();
        return _savingOrder ??= DrainOrderAsync(playlistId, original);
    }

    private async Task DrainOrderAsync(Guid playlistId, IReadOnlyList<Guid> original)
    {
        await Task.Yield();
        try
        {
            while (_previewOrder is { } target)
            {
                var flush = _flushOrder!;
                var remaining = 750 - (Environment.TickCount64 - _lastDrag);
                if (!flush.Task.IsCompleted && remaining > 0)
                    await Task.WhenAny(Task.Delay((int)remaining), flush.Task);
                if (!ReferenceEquals(target, _previewOrder)) continue;
                if (original.SequenceEqual(target)) break;
                _flushOrder = new(TaskCreationOptions.RunContinuationsAsynchronously);
                var outcome = await _host.Get<PlaylistEditingService>().SaveOnlineOrderAsync(playlistId, original, target);
                if (!outcome.LocalRefreshed || ReferenceEquals(target, _previewOrder))
                {
                    NotifyOutcome(outcome);
                    break;
                }
                original = target;
            }
        }
        catch (Exception exception)
        {
            Notify(NotificationLevel.Error, LanguageManager.Keys.OperationFailed, exception.Message);
        }
        finally
        {
            _previewOrder = null;
            _flushOrder = null;
            _savingOrder = null;
            Context.RefreshLibrary();
        }
    }

    public Task ReloadLibraryAsync()
    {
        return ExecuteAsync(async ct =>
        {
            await _host.Get<LibraryService>().LoadAsync(ct);
            Context.RefreshLibrary();
        });
    }

    public Task UpdatePlaylistAsync(Playlist playlist, string name, string? description,
        bool artworkChanged, Uri? artworkFile)
    {
        return ExecuteAsync(async ct =>
        {
            var playlists = _host.Get<PlaylistService>();
            var library = _host.Get<LibraryService>();
            var sync = _host.Get<PlaylistSyncService>();
            if (sync.IsOnlineEditable(playlist.Id))
            {
                if (!ReferenceEquals(Context.Playlists.FirstOrDefault(item => item.Id == playlist.Id), playlist)) return;
                var outcome = await sync.UpdateOnlinePlaylistAsync(playlist.Id, name, description, ct);
                Context.RefreshLibrary();
                NotifyOutcome(outcome);
                return;
            }
            using var lease = await _host.Get<PlaylistSyncService>().AcquireLibraryChangeAsync(ct);
            if (!ReferenceEquals(playlists.GetRequired(playlist.Id), playlist) || playlists.IsArtworkReadOnly(playlist.Id))
                return;

            Uri? artwork = null;
            if (artworkChanged && artworkFile is not null)
            {
                using var image = await ArtworkLoader.LoadWithDataAsync(artworkFile, ct)
                    ?? throw new InvalidOperationException(_text[LanguageManager.Keys.PlaylistCoverUnavailable]);
                artwork = await PlaylistArtworkFiles.SaveAsync(_host.StorageLocations.LibraryDirectory,
                    image.EncodedData, ct);
            }

            ct.ThrowIfCancellationRequested();
            if (!playlists.IsReadOnly(playlist.Id)) playlists.Update(playlist.Id, name, description);
            if (artworkChanged) playlists.UpdateArtwork(playlist.Id, artwork);
            await library.SaveAsync(CancellationToken.None);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
        });
    }

    public Task DeletePlaylistAsync(Guid id)
    {
        return ExecuteAsync(async ct =>
        {
            var sync = _host.Get<PlaylistSyncService>();
            if (sync.IsOnlineEditable(id))
            {
                var outcome = await sync.DeleteOnlinePlaylistAsync(id, ct);
                if (!outcome.Succeeded) return;
            }
            else
            {
                _host.Get<PlaylistService>().Delete(id);
                await _host.Get<LibraryService>().SaveAsync(ct);
            }
            if (Context.Settings.Get<LibraryPreferences>().FavoritePlaylistId == id)
            {
                Context.Settings.Apply<LibraryPreferences>(p => p with { FavoritePlaylistId = null });
                await _host.Settings.SaveAsync(ct);
            }
            if (ReferenceEquals(Navigation.Current, this) && _playlistId == id)
                await Navigation.NavigateAsync(DesktopRoutes.Library);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
        });
    }

    public string GetDeletePlaylistPrompt(Guid id, string name)
    {
        return _text.Format(_host.Get<PlaylistSyncService>().IsOnlineEditable(id)
            ? LanguageManager.Keys.DeleteOnlinePlaylistPrompt : LanguageManager.Keys.DeletePlaylistPrompt, name);
    }

    private void NotifyOutcome(PlaylistEditOutcome outcome)
    {
        if (outcome.LocalRefreshed)
        {
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
            return;
        }
        Notify(NotificationLevel.Warning, LanguageManager.Keys.OnlinePlaylistEditPending,
            SelectedPlaylist?.Name ?? "", outcome.Error ?? _text[LanguageManager.Keys.PlaylistRefreshDelayed]);
    }

    public Task RemoveSelectedTrackAsync()
    {
        if (!CanRemoveTracks || SelectedPlaylist is not { } playlist) return Task.CompletedTask;
        var ids = ActionTracks.Select(t => t.PlaylistItemId).OfType<Guid>().ToArray();
        return RemovePlaylistTracksAsync(playlist.Id, ids);
    }

    internal bool CanRemoveTrack(TrackRow row) => CanInteract &&
        (IsQueue && row.QueueItemId is not null ||
         CanEditMembership && row.PlaylistItemId is not null && row.PlaylistId == SelectedPlaylist?.Id);

    internal Task RemoveTrackAsync(TrackRow row)
    {
        if (!CanRemoveTrack(row) || !Tracks.Contains(row)) return Task.CompletedTask;
        if (IsQueue && row.QueueItemId is { } queueId)
            return Playback.ExecutePlaybackAsync(ct => _host.Get<PlaybackSessionService>().RemoveQueueItemAsync(queueId, ct));
        return RemovePlaylistTracksAsync(row.PlaylistId!.Value, [row.PlaylistItemId!.Value]);
    }

    internal Task RemovePlaylistTracksAsync(Guid playlistId, IReadOnlyList<Guid> ids)
    {
        return ExecuteAsync(async ct =>
        {
            _flushOrder?.TrySetResult();
            if (_savingOrder is { } saving) await saving;
            var outcome = await _host.Get<PlaylistEditingService>().RemoveItemsAsync(playlistId, ids, ct);
            Context.RefreshLibrary();
            NotifyOutcome(outcome);
        });
    }

    public Task ReorderTracksAsync(TrackRow source, TrackRow target, bool after)
    {
        if (!CanReorderTracks || SelectedPlaylist is not { } playlist || source.PlaylistItemId is not { } sourceId ||
            target.PlaylistItemId is not { } targetId)
            return Task.CompletedTask;
        var ids = IsSelectionMode && source.IsMarked
            ? ActionTracks.Select(t => t.PlaylistItemId!.Value).ToArray()
            : [sourceId];
        if (IsMirrored)
        {
            var original = UnfilteredTracks.Select(row => row.PlaylistItemId!.Value).ToArray();
            if (!original.Contains(sourceId) || !original.Contains(targetId)) return Task.CompletedTask;
            return SaveOnlineOrderAsync(playlist.Id, original, PlaylistService.PlanReorder(original, ids, targetId, after));
        }
        return ExecuteAsync(async ct =>
        {
            _host.Get<PlaylistService>().Reorder(playlist.Id, ids, targetId, after);
            await _host.Get<LibraryService>().SaveAsync(ct);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
        });
    }

    public Task MoveSelectedTrackAsync(int offset)
    {
        if (!CanMoveTrack || SelectedTrack is not
                { PlaylistId: { } playlistId, PlaylistItemId: { } itemId, Number: var number })
            return Task.CompletedTask;
        return MoveTrackAsync(playlistId, itemId, number + offset);
    }

    public Task MoveTrackAsync(Guid playlistId, Guid itemId, int position)
    {
        if (IsMirrored)
        {
            if (!CanChangeOrder || IsSorted || SelectedPlaylist?.Id != playlistId) return Task.CompletedTask;
            var original = UnfilteredTracks.Select(row => row.PlaylistItemId!.Value).ToArray();
            var target = original.ToList();
            if (position < 1 || position > target.Count || !target.Remove(itemId)) return Task.CompletedTask;
            target.Insert(position - 1, itemId);
            return SaveOnlineOrderAsync(playlistId, original, target, immediate: true);
        }
        return ExecuteAsync(async ct =>
        {
            _host.Get<PlaylistService>().Move(playlistId, itemId, position);
            await _host.Get<LibraryService>().SaveAsync(ct);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.LibrarySaved);
        });
    }

    internal void RefreshSyncTime()
    {
        if (Mirror?.LastSynchronizedAt is null) return;
        OnPropertyChanged(nameof(SyncDescription));
        OnPropertyChanged(nameof(SyncDetails));
    }

    private string FormatSyncAge(DateTimeOffset syncedAt)
    {
        var elapsed = DateTimeOffset.UtcNow - syncedAt;
        if (elapsed.TotalMinutes < 1) return _text[LanguageManager.Keys.RelativeTimeJustNow];

        var (count, singular, plural) = elapsed switch
        {
            { Days: > 0 } => (elapsed.Days, LanguageManager.Keys.RelativeTimeDayAgo, LanguageManager.Keys.RelativeTimeDaysAgo),
            { Hours: > 0 } => (elapsed.Hours, LanguageManager.Keys.RelativeTimeHourAgo, LanguageManager.Keys.RelativeTimeHoursAgo),
            _ => (elapsed.Minutes, LanguageManager.Keys.RelativeTimeMinuteAgo, LanguageManager.Keys.RelativeTimeMinutesAgo)
        };
        return count == 1 ? _text[singular] : _text.Format(plural, count);
    }

    private void OnPlaybackChanged(object? sender, EventArgs args)
    {
        if (!IsNavigationActive)
        {
            if (!ReferenceEquals(_lastPlaybackTrack, Playback.Snapshot.CurrentTrack))
            {
                _lastPlaybackTrack = Playback.Snapshot.CurrentTrack;
                MarkTracksDirty();
            }
            if (IsQueue) MarkTracksDirty();
            return;
        }
        // Resolution can enrich the stored snapshots with newly discovered IDs.
        // Refresh only when metadata changes, not on every playback timeline tick.
        if (!ReferenceEquals(_lastPlaybackTrack, Playback.Snapshot.CurrentTrack))
        {
            _lastPlaybackTrack = Playback.Snapshot.CurrentTrack;
            var latest = GetTracks()
                .ToDictionary(row => row.PlaylistItemId?.ToString() ?? row.QueueItemId?.ToString() ?? row.Identity,
                    row => row.Track);
            if (UnfilteredTracks.Any(row =>
                    latest.TryGetValue(row.PlaylistItemId?.ToString() ?? row.QueueItemId?.ToString() ?? row.Identity,
                        out var track) && !ReferenceEquals(row.Track, track)))
                RefreshTracks();
        }

        if (!IsQueue) return;
        var ids = _host.Get<PlaybackSessionService>().Queue.Items.Select(i => i.Id).ToArray();
        if (_queueIds.SequenceEqual(ids)) return;
        _queueIds = ids;
        RefreshTracks();
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        foreach (var name in new[]
                 {
                     nameof(PlayLabel), nameof(HasNarrowScope), nameof(CanEditPlaylist), nameof(CanEditTrack), nameof(CanMoveUp), nameof(CanMoveDown),
                     nameof(HasSelectedPlaylist), nameof(CanEditPlaylistArtwork), nameof(PlaylistArtworkUri),
                     nameof(IsOnlineEditable), nameof(CanEditPlaylistDetails), nameof(CanEditMembership),
                     nameof(SelectedPlaylist), nameof(EmptyTitle), nameof(EmptyDescription), nameof(CanRemoveTracks),
                     nameof(CanReorderTracks), nameof(CanChangeOrder), nameof(CanMoveTrack),
                     nameof(ReorderHint), nameof(IsMirrored), nameof(SyncPauseLabel), nameof(SyncDescription),
                     nameof(SyncDetails), nameof(CanMatchPlaylist)
                 }) OnPropertyChanged(name);
    }

    public override async ValueTask DisposeAsync()
    {
        _flushOrder?.TrySetResult();
        if (_savingOrder is { } saving) await saving;
        Playback.MetadataChanged -= OnPlaybackChanged;
        Playback.QueueChanged -= OnPlaybackChanged;
        await base.DisposeAsync();
    }
}
