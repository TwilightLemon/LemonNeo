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
            return Context.Playlists.FirstOrDefault(p => p.Id == id && !_host.Get<PlaylistService>().IsReadOnly(p.Id));
        }
    }

    public bool IsFavorite => Playback.Snapshot.CurrentTrack is { } track &&
        FavoritePlaylist?.Items.Any(i => i.Track.Id == track.Id) == true;

    public string QuickFavoriteLabel =>
        _text[IsFavorite ? LanguageManager.Keys.RemoveFavorite : LanguageManager.Keys.QuickFavorite];

    private void RefreshFavorite(object? sender, EventArgs e)
    {
        OnPropertyChanged(nameof(IsFavorite));
        OnPropertyChanged(nameof(QuickFavoriteLabel));
    }

    internal Task ToggleQuickFavoriteAsync(Func<string, Track[], Track[], Task<Track[]?>> filter)
    {
        if (Playback.Snapshot.CurrentTrack is not { } track) return Task.CompletedTask;
        var target = FavoritePlaylist;
        if (target is null || !IsFavorite)
            return AddToListsAsync([track], target is null ? [] : [target],
                target is null ? _text[LanguageManager.Keys.FavoriteName] : null,
                Preferences.InsertAtStart, filter, favorite: true);

        return ExecuteAsync(async ct =>
        {
            await _host.Get<PlaylistService>().RemoveTrackAsync(target.Id, track.Id, ct);
            Context.RefreshLibrary();
            Notify(NotificationLevel.Success, LanguageManager.Keys.FavoriteRemoved, target.Name);
        });
    }

    internal Task SetFavoriteAsync(Playlist target) => ExecuteAsync(async ct =>
    {
        Context.Settings.Apply<LibraryPreferences>(p => p with { FavoritePlaylistId = target.Id });
        await _host.Settings.SaveAsync(ct);
        RefreshFavorite(this, EventArgs.Empty);
        Notify(NotificationLevel.Success, LanguageManager.Keys.FavoriteSet, target.Name);
    });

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

    internal Task AddToListsAsync(Track[] tracks, Playlist[] targets, string? create, bool atStart,
        Func<string, Track[], Track[], Task<Track[]?>> filter, bool favorite = false) => ExecuteAsync(async ct =>
    {
        var service = _host.Get<PlaylistService>();
        var library = _host.Get<LibraryService>();
        if (tracks.Length == 0 || targets.Any(p => !EditablePlaylists.Contains(p))) return;
        var batches = new Dictionary<Playlist, Track[]>();
        foreach (var target in targets)
        {
            var filtered = await filter(target.Name, target.Items.Select(i => i.Track).ToArray(), tracks);
            if (filtered is null) return;
            if (filtered.Length > 0) batches.Add(target, filtered);
        }
        var fresh = create is null ? null : await filter(create, [], tracks);
        if (create is not null && fresh is null || create is null && batches.Count == 0) return;
        if (targets.Any(p => !EditablePlaylists.Contains(p))) return;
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
    });
}
