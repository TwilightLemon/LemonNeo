using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Shell;

public sealed partial class MainViewModel
{
    internal LibraryPreferences Preferences => Context.Settings.Get<LibraryPreferences>();

    internal Task SetFavoriteAsync(Playlist target) => ExecuteAsync(async ct =>
    {
        Context.Settings.Apply<LibraryPreferences>(p => p with { FavoritePlaylistId = target.Id });
        await _host.Settings.SaveAsync(ct);
        Notify(NotificationLevel.Success, LanguageManager.Keys.FavoriteSet, target.Name);
    });

    internal Task AddToListsAsync(Track[] tracks, Playlist[] targets, string? create, bool atStart,
        bool favorite = false) => ExecuteAsync(async ct =>
    {
        var service = _host.Get<PlaylistService>();
        var library = _host.Get<LibraryService>();
        if (tracks.Length == 0 || targets.Any(p => !EditablePlaylists.Contains(p))) return;
        var added = new List<(Guid Playlist, Guid Item)>();
        Playlist? created = null;
        try
        {
            if (create is not null)
            {
                created = service.Create(create);
                targets = [.. targets, created];
            }
            foreach (var target in targets)
                foreach (var item in service.AddRange(target.Id, tracks, atStart))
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
