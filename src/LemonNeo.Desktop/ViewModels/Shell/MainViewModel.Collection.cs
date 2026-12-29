using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Shell;

public sealed partial class MainViewModel
{
    internal LibraryPreferences Preferences => Context.Settings.Get<LibraryPreferences>();

    private Playlist? FavoritePlaylist
    {
        get
        {
            var id = Preferences.FavoritePlaylistId;
            return Context.Playlists.FirstOrDefault(p => p.Id == id && _host.Get<PlaylistSyncService>().CanEditMembership(p.Id));
        }
    }

    public bool IsFavorite => Playback.Snapshot.CurrentTrack is { } track &&
        FavoritePlaylist is { } playlist && TrackIdentity.Contains(playlist, track);

    public string QuickFavoriteLabel => FavoritePlaylist is { } target &&
        _host.Get<PlaylistSyncService>().GetMirror(target.Id) is { } mirror
        ? _text.Format(IsFavorite ? LanguageManager.Keys.RemoveFromTarget : LanguageManager.Keys.SaveToTarget,
            target.Name, ProviderName(mirror.ProviderId))
        : _text[IsFavorite ? LanguageManager.Keys.RemoveFavorite : LanguageManager.Keys.QuickFavorite];

    private void RefreshFavorite(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(QuickFavoriteLabel));
    }

    /// <summary>The library playlists that can receive tracks, including owned online mirrors.</summary>
    internal IReadOnlyList<PlaylistTarget> GetLibraryTargets()
    {
        var sync = _host.Get<PlaylistSyncService>();
        return Context.Playlists.Where(playlist => sync.CanEditMembership(playlist.Id))
            .Select(playlist =>
            {
                var mirror = sync.GetMirror(playlist.Id);
                return new PlaylistTarget(playlist, mirror is not null, mirror?.ProviderId, AccountId: mirror?.AccountId);
            }).ToArray();
    }

    internal async Task<IReadOnlyList<PlaylistTarget>> GetEditableRemoteTargetsAsync(
        CancellationToken cancellationToken = default, Action<string>? unavailable = null)
    {
        var sync = _host.Get<PlaylistSyncService>();
        var remotes = await sync.GetEditableRemotePlaylistsAsync(cancellationToken, unavailable);
        var linked = _host.Get<LibraryService>().Current.Mirrors
            .Where(mirror => mirror.SourceKind == PlaylistSourceKind.Provider && sync.CanEditMembership(mirror.PlaylistId))
            .Select(mirror => (mirror.ProviderId, mirror.RemotePlaylistId, mirror.AccountId)).ToHashSet();
        return remotes.Where(remote => !linked.Contains((remote.ProviderId, remote.Summary.Id, remote.AccountId)))
            .Select(remote => new PlaylistTarget(null, true, remote.ProviderId, remote.Summary, remote.AccountId)).ToArray();
    }

    internal bool IsFavoriteTarget(PlaylistTarget target)
    {
        var favorite = FavoritePlaylist;
        if (favorite is null) return false;
        if (target.Playlist is { } playlist) return favorite.Id == playlist.Id;
        var mirror = _host.Get<PlaylistSyncService>().GetMirror(favorite.Id);
        return target.IsOnline && mirror is { SourceKind: PlaylistSourceKind.Provider } &&
               mirror.ProviderId == target.ProviderId && mirror.RemotePlaylistId == target.Remote?.Id &&
               mirror.AccountId == target.AccountId;
    }

    internal string TargetSourceName(PlaylistTarget target) =>
        target.IsOnline && target.ProviderId is { } provider ? ProviderName(provider) : _text[LanguageManager.Keys.LocalLists];

    internal bool TargetContains(PlaylistTarget target, Track track) =>
        target.Playlist is { } playlist && TrackIdentity.Contains(playlist, track);

    internal string ProviderName(string providerId) =>
        _host.Get<IProviderRegistry>().Get(providerId)?.Descriptor.Name ?? providerId;

    internal IReadOnlyList<(string Id, string Name)> GetEditableProviders() =>
        _host.Get<IProviderRegistry>().Providers.OfType<IEditablePlaylistProvider>()
            .Where(provider => provider.State.IsAuthenticated)
            .Select(provider => (provider.Id, provider.Descriptor.Name)).ToArray();

    private async Task<Playlist?> EnsureLinkedCoreAsync(PlaylistTarget target, CancellationToken ct)
    {
        if (target.Playlist is { } playlist) return playlist;
        if (!target.IsOnline || target.ProviderId is null || target.Remote is null) return null;
        var linked = await _host.Get<PlaylistSyncService>().LinkEditableAsync(target.ProviderId,
            target.Remote.Id, ct, target.AccountId);
        Context.RefreshLibrary();
        return linked;
    }

    internal Task ToggleQuickFavoriteAsync(Func<string, Track[], Track[], Task<Track[]?>> filter) =>
        ExecuteAsync(async ct =>
        {
            if (Playback.Snapshot.CurrentTrack is not { } track) return;
            var target = FavoritePlaylist;
            if (target is null)
            {
                if (Preferences.FavoritePlaylistId is { } id && _host.Get<PlaylistSyncService>().GetMirror(id) is not null)
                {
                    Notify(NotificationLevel.Warning, LanguageManager.Keys.FavoriteTargetUnavailable);
                    return;
                }
                await AddToListsCoreAsync([track], [], _text[LanguageManager.Keys.FavoriteName],
                    Preferences.InsertAtStart, filter, true, ct);
                return;
            }

            await SetTrackMembershipAsync(target, track, !TrackIdentity.Contains(target, track), filter, ct);
        });

    internal Task SetFavoriteAsync(Playlist target) =>
        SetFavoriteTargetAsync(new PlaylistTarget(target, _host.Get<PlaylistSyncService>().GetMirror(target.Id) is not null));

    internal Task SetFavoriteTargetAsync(PlaylistTarget target) => ExecuteAsync(async ct =>
    {
        var playlist = await EnsureLinkedCoreAsync(target, ct);
        if (playlist is null || !_host.Get<PlaylistSyncService>().CanEditMembership(playlist.Id)) return;
        if (!Context.Playlists.Contains(playlist)) return;
        Context.Settings.Apply<LibraryPreferences>(p => p with { FavoritePlaylistId = playlist.Id });
        await _host.Settings.SaveAsync(ct);
        RefreshFavorite(this, EventArgs.Empty);
        Notify(NotificationLevel.Success, LanguageManager.Keys.FavoriteSet, playlist.Name);
    });

    // Use the track and intended action shown when the menu opened, even if playback advances.
    internal Task SetPlaylistTrackAsync(Playlist target, Track track, bool add) =>
        ExecuteAsync(ct => SetTrackMembershipAsync(target, track, add,
            static (_, _, incoming) => Task.FromResult<Track[]?>(incoming), ct));

    private async Task SetTrackMembershipAsync(Playlist playlist, Track track, bool add,
        Func<string, Track[], Track[], Task<Track[]?>> filter, CancellationToken ct)
    {
        var sync = _host.Get<PlaylistSyncService>();
        if (!Context.Playlists.Contains(playlist) || !sync.CanEditMembership(playlist.Id))
        {
            Notify(NotificationLevel.Warning, LanguageManager.Keys.FavoriteTargetUnavailable);
            return;
        }
        var ids = playlist.Items.Where(item => TrackIdentity.Matches(item.Track, track))
            .Select(item => item.Id).ToHashSet();
        if (add == (ids.Count > 0)) return;
        if (sync.GetMirror(playlist.Id) is not null)
        {
            var outcome = add
                ? await sync.AddTracksAsync(playlist.Id, [track], ct)
                : await sync.RemoveItemsAsync(playlist.Id, ids, ct);
            Context.RefreshLibrary();
            NotifyOutcome(outcome, playlist.Name, removed: !add);
        }
        else if (add)
            await AddToListsCoreAsync([track], [playlist], null, Preferences.InsertAtStart, filter, false, ct);
        else
        {
            await _host.Get<PlaylistService>().RemoveItemsAsync(playlist.Id, ids, ct);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.FavoriteRemoved, playlist.Name);
        }
    }

    private void NotifyOutcome(PlaylistEditOutcome outcome, string name, bool removed)
    {
        if (!outcome.LocalRefreshed)
            Notify(NotificationLevel.Warning, LanguageManager.Keys.OnlinePlaylistEditPending, name,
                outcome.Error ?? _text[LanguageManager.Keys.PlaylistRefreshDelayed]);
        else if (removed)
            Notify(NotificationLevel.Success, LanguageManager.Keys.FavoriteRemoved, name);
        else if (outcome.Modified == 0)
            Notify(NotificationLevel.Success, LanguageManager.Keys.AlreadyInTarget, name);
        else
            Notify(NotificationLevel.Success, LanguageManager.Keys.TracksAdded, outcome.Modified, name);
    }

    internal Task MoveEntriesAsync(Guid source, Playlist target, Guid[] ids, bool atStart) => ExecuteAsync(async ct =>
    {
        if (!EditablePlaylists.Contains(target)) return;
        using var lease = await _host.Get<PlaylistSyncService>().AcquireLibraryChangeAsync(ct);
        await _host.Get<PlaylistService>().TransferAsync(source, target.Id, ids, atStart, ct);
        Context.RefreshLibrary();
        Context.Settings.Apply<LibraryPreferences>(p => p.Remember([target.Id]) with { InsertAtStart = atStart });
        await _host.Settings.SaveAsync(ct);
        Notify(NotificationLevel.Success, LanguageManager.Keys.MovedToList, ids.Length, target.Name);
    });

    private async Task<bool> AddToListsCoreAsync(Track[] tracks, Playlist[] targets, string? create, bool atStart,
        Func<string, Track[], Track[], Task<Track[]?>> filter, bool favorite,
        CancellationToken ct)
    {
        var service = _host.Get<PlaylistService>();
        var library = _host.Get<LibraryService>();
        if (tracks.Length == 0 || targets.Any(p => !EditablePlaylists.Contains(p))) return false;
        var batches = new Dictionary<Playlist, Track[]>();
        foreach (var target in targets)
        {
            var filtered = await filter(target.Name, target.Items.Select(i => i.Track).ToArray(), tracks);
            if (filtered is null) return false;
            if (filtered.Length > 0) batches.Add(target, filtered);
        }
        var fresh = create is null ? null : await filter(create, [], tracks);
        if (create is not null && fresh is null) return false;
        if (create is null && batches.Count == 0) return true;
        if (targets.Any(p => !EditablePlaylists.Contains(p))) return false;
        var added = new List<(Guid Playlist, Guid Item)>();
        Playlist? created = null;
        try
        {
            if (create is not null)
            {
                created = service.Create(create);
                batches.Add(created, fresh!);
            }
            targets = batches.Keys.ToArray();
            foreach (var (target, batch) in batches)
                foreach (var item in service.AddRange(target.Id, batch, atStart))
                    added.Add((target.Id, item.Id));
            await library.SaveAsync(ct);
        }
        catch
        {
            foreach (var entry in added) service.Remove(entry.Playlist, entry.Item);
            if (created is not null) service.Delete(created.Id);
            Context.RefreshLibrary();
            throw;
        }

        Context.Settings.Apply<LibraryPreferences>(p => p.Remember(targets.Select(t => t.Id)) with
        {
            InsertAtStart = atStart,
            FavoritePlaylistId = favorite ? targets.Single().Id : p.FavoritePlaylistId
        });
        Context.RefreshLibrary();
        await _host.Settings.SaveAsync(ct);
        if (targets.Length == 1)
            Notify(NotificationLevel.Success, LanguageManager.Keys.TracksAdded, added.Count, targets[0].Name);
        else Notify(NotificationLevel.Success, LanguageManager.Keys.AddedToLists, added.Count, targets.Length);
        return true;
    }

    /// <summary>Adds tracks to local and owned online playlists. Remote writes are independent per target.</summary>
    internal Task AddToTargetsAsync(Track[] tracks, PlaylistTarget[] targets, string? create, bool atStart,
        Func<string, Track[], Track[], Task<Track[]?>> filter) => ExecuteAsync(async ct =>
    {
        if (tracks.Length == 0) return;
        var local = targets.Where(target => target.Playlist is not null && !target.IsOnline)
            .Select(target => target.Playlist!).ToArray();
        var online = targets.Where(target => target.IsOnline).ToArray();
        if ((local.Length > 0 || create is not null) &&
            !await AddToListsCoreAsync(tracks, local, create, atStart, filter, false, ct)) return;
        var sync = _host.Get<PlaylistSyncService>();
        foreach (var target in online)
        {
            Playlist? linked = null;
            try
            {
                linked = await EnsureLinkedCoreAsync(target, ct);
                if (linked is null) continue;
                var outcome = await sync.AddTracksAsync(linked.Id, tracks, ct);
                Context.RefreshLibrary();
                Context.Settings.Apply<LibraryPreferences>(preferences =>
                    preferences.Remember([linked.Id]) with { InsertAtStart = atStart });
                await _host.Settings.SaveAsync(ct);
                NotifyOutcome(outcome, linked.Name, removed: false);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                Notify(NotificationLevel.Error, LanguageManager.Keys.OnlinePlaylistEditFailed,
                    linked?.Name ?? target.Name, error.Message);
            }
        }
    });
}
