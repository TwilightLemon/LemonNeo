using Avalonia.Controls;
using Avalonia.Interactivity;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Library;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Library;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    private void OnNowPlayingMore(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || DataContext is not MainViewModel shell) return;
        var snapshot = shell.Playback.Snapshot;
        if (FavoriteRequest.FromPlayback(snapshot) is not { } current) return;
        var row = new TrackRow(current.Track, snapshot.CurrentIndex + 1, shell.SharedContext.Text);
        TrackContextMenu.OpenNowPlaying(button, this, row, () => shell.Navigation.OpenEditorAsync(row), current.Preferred);
    }

    internal async Task PickPlaylistsAsync(Track[] tracks, ExternalMusicIdentity? preferred = null)
    {
        if (DataContext is not MainViewModel { CanInteract: true } shell || tracks.Length == 0) return;
        if (preferred is null && tracks.Length == 1 &&
            FavoriteRequest.FromPlayback(shell.Playback.Snapshot) is { } current && current.Track.Id == tracks[0].Id)
            preferred = current.Preferred;
        var choice = await new PlaylistPickerDialog(shell, tracks).ShowDialog<PlaylistChoice?>(this);
        if (choice is not null)
            await shell.AddToTargetsAsync(tracks, choice.Targets, choice.Create, choice.AtStart,
                (name, existing, batch) => ReviewIncomingAsync(shell, name, existing, batch), preferred);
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
        if (choice?.Targets.SingleOrDefault()?.Playlist is not { } target) return;
        var matches = PlaylistDuplicates.Incoming(target.Items.Select(i => i.Track), tracks);
        HashSet<int>? skipped = matches.Count == 0 ? [] :
            await new DuplicatesDialog(shell.SharedContext.Text, target.Name, tracks.Length, _ => matches)
                .ShowDialog<HashSet<int>?>(this);
        if (skipped is null || skipped.Count == tracks.Length) return;
        var ids = rows.Where((_, index) => !skipped.Contains(index)).Select(r => r.PlaylistItemId!.Value).ToArray();
        await shell.MoveEntriesAsync(source, target, ids, choice.AtStart);
    }

    private Task<Guid?> ChooseFavoriteMemberAsync(IReadOnlyList<PlaylistItem> members) =>
        new FavoriteMemberDialog(members).ShowDialog<Guid?>(this);

    private async void OnQuickFavorite(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not MainViewModel shell) return;
        await shell.ToggleQuickFavoriteAsync((name, existing, batch) => ReviewIncomingAsync(shell, name, existing, batch), ChooseFavoriteMemberAsync);
    }
}
