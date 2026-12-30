using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.Views.Shell;

namespace LemonNeo.Desktop.Controls.Shared;

internal static class TrackContextMenu
{
    public static (ListBoxItem Container, T Row)? GetTarget<T>(ListBox list, ContextRequestedEventArgs args)
        where T : class
    {
        var container = (args.Source as Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if (container is null && !args.TryGetPosition(null, out _) && list.SelectedItem is { } selected)
            container = list.ContainerFromItem(selected) as ListBoxItem;
        if (container is null || list.ItemFromContainer(container) is not T row) return null;

        list.SetCurrentValue(ListBox.SelectedItemProperty, row);
        return (container, row);
    }

    public static void Open(ListBoxItem container, ContextRequestedEventArgs args, TrackRow row,
        PlaybackViewModel playback, Func<Task> play, Func<Task> inspect, Func<Task>? remove)
    {
        if (TopLevel.GetTopLevel(container) is not MainWindow owner) return;
        var menu = new ContextMenu
        {
            Placement = args.TryGetPosition(null, out _) ? PlacementMode.Pointer : PlacementMode.Bottom
        };
        void Action(string key, string icon, Func<Task> execute) =>
            menu.Items.Add(PlaylistMenu.Item(owner, row.Text[key], icon, execute));
        Action("PlayNow", "PlayOutline", play);
        Action("PlayNext", "PlayNext", () => playback.QueueAsync([row], true));
        Action("AddToQueue", "Queue", () => playback.QueueAsync([row], false));
        menu.Items.Add(new Separator());
        AddTrackActions(menu, owner, row, inspect, canMove: remove is not null && row.PlaylistItemId is not null);
        if (remove is not null)
        {
            menu.Items.Add(new Separator());
            Action("RemoveTrack", "Trash", remove);
        }

        Show(container, menu);
        args.Handled = true;
    }

    public static void OpenNowPlaying(Button button, MainWindow owner, TrackRow row, Func<Task> inspect,
        ExternalMusicIdentity? preferred)
    {
        var menu = new ContextMenu { Placement = PlacementMode.Top };
        AddTrackActions(menu, owner, row, inspect, canMove: false, preferred);
        Show(button, menu);
    }

    private static void AddTrackActions(ContextMenu menu, MainWindow owner, TrackRow row, Func<Task> inspect,
        bool canMove, ExternalMusicIdentity? preferred = null)
    {
        void Action(string key, string icon, Func<Task> execute) =>
            menu.Items.Add(PlaylistMenu.Item(owner, row.Text[key], icon, execute));
        Action("AddToPlaylist", "AddToPlaylist", () => owner.PickPlaylistsAsync([row.Track], preferred));
        if (canMove) Action("MoveToPlaylist", "MoveList", () => owner.MoveToPlaylistAsync([row]));
        Action("TrackDetails", "TrackDetails", inspect);
        Action("ExportTracks", "Download", () => owner.ExportTracksAsync([row.Track]));
    }

    private static void Show(Control container, ContextMenu menu)
    {
        // Attach to the control so the menu closes if its container is detached.
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(container.ContextMenu, menu)) container.ContextMenu = null;
        };
        container.ContextMenu = menu;
        menu.Open(container);
    }
}
