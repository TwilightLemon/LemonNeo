using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Desktop.Services;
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
        void Action(string key, string icon, Func<Task> execute) => menu.Items.Add(new MenuItem
        {
            Header = row.Text[key],
            Icon = new Avalonia.Controls.Shapes.Path
            {
                Classes = { "icon", "small" },
                Data = (Avalonia.Media.Geometry)owner.FindResource("Icon." + icon)!
            },
            Command = new AsyncRelayCommand(execute)
        });
        Action("PlayNow", "PlayOutline", play);
        Action("PlayNext", "PlayNext", () => playback.QueueAsync([row], true));
        Action("AddToQueue", "Queue", () => playback.QueueAsync([row], false));
        menu.Items.Add(new Separator());
        Action("AddToPlaylist", "AddToPlaylist", () => owner.PickPlaylistsAsync([row.Track]));
        if (remove is not null && row.PlaylistItemId is not null)
            Action("MoveToPlaylist", "MoveList", () => owner.MoveToPlaylistAsync([row]));
        Action("TrackDetails", "TrackDetails", inspect);
        Action("ExportTracks", "Download", () => owner.ExportTracksAsync([row.Track]));
        if (remove is not null)
        {
            menu.Items.Add(new Separator());
            Action("RemoveTrack", "Trash", remove);
        }

        // Attach to the row so the menu closes if its virtualized container is detached.
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(container.ContextMenu, menu)) container.ContextMenu = null;
        };
        container.ContextMenu = menu;
        menu.Open(container);
        args.Handled = true;
    }
}
