using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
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
                (name, existing) => ReviewIncomingAsync(shell, name, existing, tracks));
    }

    private async Task<Track[]?> ReviewIncomingAsync(MainViewModel shell, string name, Track[] existing, Track[] incoming)
    {
        var matches = PlaylistDuplicates.Incoming(existing, incoming);
        if (matches.Count == 0) return incoming;
        var skip = await new DuplicatesDialog(shell.SharedContext.Text, name, incoming.Length, _ => matches)
            .ShowDialog<HashSet<int>?>(this);
        return skip is null ? null : incoming.Where((_, i) => !skip.Contains(i)).ToArray();
    }

    private async void OnQuickFavorite(object? sender, Avalonia.Interactivity.RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel { Playback.Snapshot.CurrentTrack: { } track } shell) return;
        var preferences = shell.Preferences;
        var target = shell.EditablePlaylists.FirstOrDefault(p => p.Id == preferences.FavoritePlaylistId);
        await shell.AddToListsAsync([track], target is null ? [] : [target],
            target is null ? shell.SharedContext.Text[LanguageManager.Keys.FavoriteName] : null,
            preferences.InsertAtStart, (name, existing) => ReviewIncomingAsync(shell, name, existing, [track]), favorite: true);
    }
}
