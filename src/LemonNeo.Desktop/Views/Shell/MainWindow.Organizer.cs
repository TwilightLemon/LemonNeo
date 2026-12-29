using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LemonNeo.Application.Library;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Library;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    private void OnPlaylistSearch(object? sender, RoutedEventArgs e)
    {
        PlaylistSearchBox.IsVisible = !PlaylistSearchBox.IsVisible;
        if (PlaylistSearchBox.IsVisible) PlaylistSearchBox.Focus();
        else if (DataContext is MainViewModel shell) shell.PlaylistQuery = "";
    }

    private void OnPlaylistSearchKey(object? sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape) return;
        e.Handled = true;
        OnPlaylistSearch(sender, e);
        PlaylistList.Focus();
    }

    private void OnPlaylistGroup(object? sender, RoutedEventArgs e)
    {
        if (sender is not Button button || DataContext is not MainViewModel shell) return;
        var menu = new MenuFlyout();
        foreach (var option in Enum.GetValues<PlaylistGrouping>())
            menu.Items.Add(PlaylistMenu.Item(this, shell.SharedContext.Text["Group" + option],
                shell.Preferences.Grouping == option ? "Done" : null,
                () => shell.OrganizeAsync(p => p with { Grouping = option })));
        menu.ShowAt(button);
    }

    private void OnPlaylistContext(object? sender, ContextRequestedEventArgs e)
    {
        if (DataContext is not MainViewModel { CanInteract: true } shell) return;
        var container = (e.Source as Avalonia.Visual)?.GetSelfAndVisualAncestors().OfType<ListBoxItem>().FirstOrDefault();
        if (container is null && !e.TryGetPosition(null, out _) && PlaylistList.SelectedItem is { } selected)
            container = PlaylistList.ContainerFromItem(selected) as ListBoxItem;
        if (container?.DataContext is not PlaylistMenuItemViewModel row) return;
        var context = shell.SharedContext;
        var playlist = context.Playlists.FirstOrDefault(p => p.Id == row.Id);
        if (playlist is null) return;
        var service = context.Host.Get<PlaylistService>();
        var sync = context.Host.Get<PlaylistSyncService>();
        var menu = new ContextMenu();
        void Add(string key, string icon, Func<Task> action) =>
            menu.Items.Add(PlaylistMenu.Item(this, context.Text[key], icon, action));
        async Task OpenAsync(Func<LibraryViewModel, Task> action)
        {
            await shell.Navigation.NavigateAsync(DesktopRoutes.Library, row.Id);
            if (shell.Navigation.Current is LibraryViewModel vm && vm.SelectedPlaylist?.Id == row.Id)
                await action(vm);
        }
        Add(row.IsPinned ? "UnpinPlaylist" : "PinPlaylist", "Pin", () => shell.OrganizeAsync(p => p with
        {
            PinnedPlaylists = row.IsPinned ? p.PinnedPlaylists.Where(id => id != row.Id).ToArray() :
                [.. p.PinnedPlaylists, row.Id]
        }));
        Add("PlaylistFolder", "Folder", async () =>
        {
            var folders = shell.Preferences.PlaylistFolders;
            var path = await new PlaylistFolderDialog(folders.GetValueOrDefault(row.Id), context.Playlists
                .Where(p => folders.ContainsKey(p.Id)).Select(p => folders[p.Id])).ShowDialog<string?>(this);
            if (path is not null) await shell.OrganizeAsync(p => p.WithFolder(row.Id, path));
        });
        if (sync.CanEditMembership(row.Id))
            Add("ChooseFavorite", "Heart", () => shell.SetFavoriteAsync(playlist));
        if (service.IsReadOnly(row.Id))
            Add("SyncPlaylistNow", "RepeatAll", () => context.Synchronization.SynchronizeAsync(row.Id));
        menu.Items.Add(new Separator());
        if (sync.IsEditable(row.Id))
            Add("EditPlaylist", "Edit", () => OpenAsync(_ => EditPlaylistAsync()));
        Add("CreateEditablePlaylistCopy", "Duplicates", () => OpenAsync(vm => vm.CopyPlaylistCommand.ExecuteAsync(null)));
        Add("DeletePlaylist", "Trash", () => OpenAsync(_ => DeletePlaylistAsync()));
        menu.Closed += (_, _) =>
        {
            if (ReferenceEquals(container.ContextMenu, menu)) container.ContextMenu = null;
        };
        container.ContextMenu = menu;
        menu.Open(container);
        e.Handled = true;
    }
}
