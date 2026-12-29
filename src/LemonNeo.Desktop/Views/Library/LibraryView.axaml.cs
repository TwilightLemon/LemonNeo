using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Application.Library;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Metadata;
using LemonNeo.Desktop.Views.Shell;

namespace LemonNeo.Desktop.Views.Library;

public partial class LibraryView : UserControl
{
    private readonly ListReorderBehavior _reorder;
    private readonly DispatcherTimer _syncTimeTimer = new() { Interval = TimeSpan.FromSeconds(30) };

    public LibraryView()
    {
        InitializeComponent();
        _syncTimeTimer.Tick += (_, _) => (DataContext as LibraryViewModel)?.RefreshSyncTime();
        Loaded += (_, _) =>
        {
            if (DataContext is not LibraryViewModel { HasSelectedPlaylist: true } vm) return;
            vm.RefreshSyncTime();
            _syncTimeTimer.Start();
        };
        Unloaded += (_, _) => _syncTimeTimer.Stop();
        // Composite the faded list before the floating button samples its backdrop.
        PageBottomFade.Attach(TrackList);
        CollapsibleListHeader.Attach(LibraryHeader, CompactTitle, LibraryTools, LibraryEmptyState, TrackList);
        _reorder = new ListReorderBehavior(TrackList, () => DataContext is LibraryViewModel { CanReorderTracks: true },
            (source, target, after) => DataContext is LibraryViewModel vm && source is TrackRow row &&
                                       target is TrackRow destination
                ? vm.ReorderTracksAsync(row, destination, after)
                : Task.CompletedTask);
        TrackListInteraction.Attach(TrackList, row =>
            DataContext is LibraryViewModel vm && vm.CanRemoveTrack(row) ? () => vm.RemoveTrackAsync(row) : null);
    }

    internal (Guid? ItemId, bool After) PreviewFileDrop(DragEventArgs args, Control playbackBar)
    {
        if (DataContext is LibraryViewModel { IsSorted: true }) return default;
        var position = args.GetPosition(TrackList);
        var top = LibraryTools.TranslatePoint(new Point(0, LibraryTools.Bounds.Height), TrackList)?.Y ?? 0;
        var bottom = playbackBar.TranslatePoint(default, TrackList)?.Y ?? TrackList.Bounds.Height;
        if (position.Y < top)
        {
            EndFileDrop();
            return default;
        }
        var (item, after) = _reorder.PreviewDrop(position, bottom);
        return item is TrackRow row ? (row.PlaylistItemId, after) : default;
    }

    internal void EndFileDrop() => _reorder.EndPreview();

    private void OnLocatePlaying(object? sender, RoutedEventArgs args)
    {
        if (DataContext is LibraryViewModel vm && vm.RevealPlayingTrack() is { } row)
            Dispatcher.UIThread.Post(() =>
            {
                TrackList.ScrollIntoView(row);
                TrackList.Focus();
            }, DispatcherPriority.Loaded);
    }

    private void OnSort(object? sender, RoutedEventArgs args)
    {
        if (sender is not Button button || DataContext is not LibraryViewModel vm ||
            TopLevel.GetTopLevel(this)?.DataContext is not MainViewModel shell) return;
        var menu = new MenuFlyout();
        var text = shell.SharedContext.Text;
        foreach (var option in Enum.GetValues<TrackSort>())
            menu.Items.Add(PlaylistMenu.Item(button, text["Sort" + option], vm.Sort == option ? "Done" : null, () =>
            {
                vm.SortBy(option);
                return Task.CompletedTask;
            }));
        if (vm.IsSorted && vm.CanEditPlaylist)
        {
            menu.Items.Add(new Separator());
            menu.Items.Add(PlaylistMenu.Item(button, text[LanguageManager.Keys.SaveOrder], "Save", vm.SaveOrderAsync));
        }
        menu.ShowAt(button);
    }

    private async void OnMoveToPlaylist(object? sender, RoutedEventArgs args)
    {
        if (DataContext is LibraryViewModel vm && TopLevel.GetTopLevel(this) is MainWindow window)
            await window.MoveToPlaylistAsync(vm.ActionTracks);
    }

    private async void OnMatchPlaylist(object? sender, RoutedEventArgs args) => await MatchAsync(false);
    private async void OnMatchSelected(object? sender, RoutedEventArgs args) => await MatchAsync(true);

    private async Task MatchAsync(bool selectedOnly)
    {
        if (DataContext is not LibraryViewModel { CanMatchPlaylist: true, SelectedPlaylist: { } playlist } vm ||
            TopLevel.GetTopLevel(this) is not MainWindow { DataContext: MainViewModel shell } owner) return;
        var selection = selectedOnly ? vm.ActionTracks.Select(row => row.PlaylistItemId).ToHashSet() : null;
        var items = TrackSorting.Order(playlist, vm.Sort)
            .Where(item => selection is null || selection.Contains(item.Id)).ToArray();
        if (items.Length == 0) return;
        var context = shell.SharedContext;
        if (await new MatchTracksDialog(context, playlist, items).ShowDialog<bool>(owner))
        {
            context.RefreshLibrary();
            context.Notifications.Show(context.Text[LanguageManager.Keys.LibrarySaved]);
        }
    }

    private async void OnDuplicates(object? sender, RoutedEventArgs args)
    {
        if (DataContext is not LibraryViewModel { CanEditMembership: true, SelectedPlaylist: { } playlist } vm ||
            TopLevel.GetTopLevel(this) is not MainWindow { DataContext: MainViewModel shell } owner) return;
        var context = shell.SharedContext;
        var initial = PlaylistDuplicates.Review(playlist, KeepTrack.Oldest);
        if (initial.Count == 0)
        {
            context.Notifications.Show(context.Text[LanguageManager.Keys.NoDuplicates]);
            return;
        }
        var ids = playlist.Items.Select(i => i.Id).ToArray();
        var result = await new DuplicatesDialog(context.Text, playlist.Name, null, keep =>
            keep == KeepTrack.Oldest ? initial : PlaylistDuplicates.Review(playlist, keep))
            .ShowDialog<HashSet<int>?>(owner);
        if (result is { Count: > 0 } && vm.CanEditMembership && ReferenceEquals(vm.SelectedPlaylist, playlist))
            await vm.RemovePlaylistTracksAsync(playlist.Id, result.Select(i => ids[i]).ToArray());
    }

    private async void OnEditPlaylist(object? sender, RoutedEventArgs args)
    {
        if (this.GetVisualAncestors().OfType<MainWindow>().FirstOrDefault() is { } window)
            await window.EditPlaylistAsync();
    }

    private async void OnDeletePlaylist(object? sender, RoutedEventArgs args)
    {
        if (this.GetVisualAncestors().OfType<MainWindow>().FirstOrDefault() is { } window)
            await window.DeletePlaylistAsync();
    }

    private async void OnMoveTrack(object? sender, RoutedEventArgs args)
    {
        if (this.GetVisualAncestors().OfType<MainWindow>().FirstOrDefault() is { } window)
            await window.MoveTrackAsync();
    }
}
