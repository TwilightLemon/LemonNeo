using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Library;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    internal async Task PickPlaylistsAsync(Track[] tracks)
    {
        if (DataContext is not MainViewModel { CanInteract: true } shell || tracks.Length == 0) return;
        var choice = await new PlaylistPickerDialog(shell, tracks).ShowDialog<PlaylistChoice?>(this);
        if (choice is not null)
            await shell.AddToListsAsync(tracks, choice.Targets, choice.Create, choice.AtStart,
                (name, existing, batch) => ReviewIncomingAsync(shell, name, existing, batch));
    }

    private async Task<Track[]?> ReviewIncomingAsync(MainViewModel shell, string name, Track[] existing, Track[] incoming)
    {
        var matches = PlaylistDuplicates.Incoming(existing, incoming);
        if (matches.Count == 0) return incoming;
        var skip = await new DuplicatesDialog(shell.SharedContext.Text, name, incoming.Length, _ => matches)
            .ShowDialog<HashSet<int>?>(this);
        return skip is null ? null : incoming.Where((_, i) => !skip.Contains(i)).ToArray();
    }

    internal async Task MoveToPlaylistAsync(IReadOnlyList<TrackRow> rows)
    {
        if (DataContext is not MainViewModel { CanInteract: true } shell ||
            rows.FirstOrDefault()?.PlaylistId is not { } source) return;
        var tracks = rows.Select(row => row.Track).ToArray();
        var choice = await new PlaylistPickerDialog(shell, tracks, source).ShowDialog<PlaylistChoice?>(this);
        if (choice?.Targets.SingleOrDefault() is not { } target) return;
        var matches = PlaylistDuplicates.Incoming(target.Items.Select(i => i.Track), tracks);
        HashSet<int>? skipped = matches.Count == 0 ? [] :
            await new DuplicatesDialog(shell.SharedContext.Text, target.Name, tracks.Length, _ => matches)
                .ShowDialog<HashSet<int>?>(this);
        if (skipped is null || skipped.Count == tracks.Length) return;
        var ids = rows.Where((_, index) => !skipped.Contains(index)).Select(r => r.PlaylistItemId!.Value).ToArray();
        await shell.MoveEntriesAsync(source, target, ids, choice.AtStart);
    }

    private async void OnQuickFavorite(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel { Playback.Snapshot.CurrentTrack: { } track } shell) return;
        var preferences = shell.Preferences;
        var target = shell.EditablePlaylists.FirstOrDefault(p => p.Id == preferences.FavoritePlaylistId);
        await shell.AddToListsAsync([track], target is null ? [] : [target],
            target is null ? shell.SharedContext.Text[LanguageManager.Keys.FavoriteName] : null,
            preferences.InsertAtStart, (name, existing, batch) => ReviewIncomingAsync(shell, name, existing, batch),
            favorite: true);
    }
}
