using Avalonia.Controls;
using Avalonia.Interactivity;
using LemonNeo.Application.Library;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shell;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    private async void OnOpenPlaylistSaveMenu(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || DataContext is not MainViewModel shell ||
            FavoriteRequest.FromPlayback(shell.Playback.Snapshot) is not { } request) return;
        var track = request.Track;
        var text = shell.SharedContext.Text;
        var menu = new MenuFlyout { Placement = PlacementMode.Top };
        var targets = shell.GetLibraryTargets();
        foreach (var target in targets)
        {
            if (target.Playlist is not { } playlist) continue;
            var contained = shell.TargetContains(target, track);
            var label = target.IsOnline ? $"{target.Name}  ·  {shell.TargetSourceName(target)}" : target.Name;
            if (shell.IsFavoriteTarget(target)) label += "  ♥";
            var item = PlaylistMenu.Item(this, label, contained ? "Done" : null,
                () => shell.SetPlaylistTrackAsync(playlist, track, !contained, ChooseFavoriteMemberAsync, request.Preferred));
            ToolTip.SetTip(item, target.IsOnline
                ? text.Format(LanguageManager.Keys.OnlinePlaylistMenuHint, target.Name, shell.TargetSourceName(target))
                : target.Name);
            menu.Items.Add(item);
        }
        if (targets.Count > 0) menu.Items.Add(new Separator());
        menu.Items.Add(PlaylistMenu.Item(this, text[LanguageManager.Keys.MorePlaylists],
            "AddToPlaylist", () => PickPlaylistsAsync([track], request.Preferred)));
        menu.ShowAt(button);
    }
}
