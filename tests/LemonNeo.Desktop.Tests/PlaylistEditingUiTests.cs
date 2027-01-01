using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.VisualTree;
using Avalonia.Media;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.ViewModels.Metadata;
using LemonNeo.Desktop.ViewModels.Shared;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Library;
using LemonNeo.Desktop.Views.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class PlaylistEditingUiTests(AvaloniaFixture fixture)
{
    [Fact]
    public void DraggingTheFirstRowToTheEndPublishesOneMove()
    {
        var rows = new TrackCollection<object>();
        var initial = Enumerable.Range(0, 2000).Select(_ => new object()).ToArray();
        rows.Update(initial, true);
        var moves = 0;
        rows.CollectionChanged += (_, args) =>
        {
            Assert.Equal(System.Collections.Specialized.NotifyCollectionChangedAction.Move, args.Action);
            moves++;
        };
        var target = initial.Skip(1).Append(initial[0]).ToArray();
        rows.Update(target, false);
        Assert.Equal(1, moves);
        Assert.Equal(target, rows);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReorderOnlineTracksOnlyOnDoneAndKeepRowsInPlace(bool favorites)
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                var provider = new EditableOnlineProvider();
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths,
                    [provider]);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                await host.Settings.LoadAsync();
                await host.Get<LibraryService>().EnsureCreatedAsync();
                await host.Get<PlaybackSessionService>().InitializeAsync();
                shell.SharedContext.IsInitialized = true;
                var sync = host.Get<PlaylistSyncService>();
                var online = await provider.CreatePlaylistAsync("42", "Mine", null);
                if (favorites) provider.MarkFavorites(online.Id);
                await provider.AddTracksAsync("42", online.Id, Enumerable.Range(1, 4)
                    .Select(id => new ExternalMusicIdentity([new("kugou", id.ToString(), "song-id")])).ToArray());
                var mirror = await sync.LinkEditableAsync(provider.Id, online.Id);
                shell.SharedContext.RefreshLibrary();
                await using var page = new LibraryViewModel(shell.SharedContext, shell.Navigation, shell.Playback,
                    DesktopRoutes.Library, mirror.Id);
                Assert.False(page.CanEditPlaylist);
                Assert.True(page.CanReorderTracks);
                Assert.Equal(!favorites, page.CanEditPlaylistDetails);
                var view = new LibraryView { DataContext = page };
                var window = new Window { Content = view, Width = 1060, Height = 760 };
                window.Show();
                try
                {
                    window.UpdateLayout();
                    var list = view.FindControl<ListBox>("TrackList")!;
                    Point PointOnRow(int index, double fraction)
                    {
                        var row = Assert.IsType<ListBoxItem>(list.ContainerFromIndex(index));
                        return row.TranslatePoint(new Point(160, row.Bounds.Height * fraction), window)!.Value;
                    }
                    void Drag(int from, int to)
                    {
                        window.UpdateLayout();
                        var start = PointOnRow(from, 0.45);
                        var end = PointOnRow(to, 0.8);
                        window.MouseMove(start);
                        window.MouseDown(start, MouseButton.Left);
                        window.MouseMove(start.WithY(start.Y + 10), RawInputModifiers.LeftMouseButton);
                        window.MouseMove(end, RawInputModifiers.LeftMouseButton);
                        window.MouseUp(end, MouseButton.Left);
                    }
                    Drag(0, 2);
                    Assert.Equal(["2", "3", "1", "4"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                    Assert.True(page.IsSelectionMode);
                    await Task.Delay(850);
                    Assert.Equal(0, provider.OrderWrites);
                    Assert.Equal(["1", "2", "3", "4"], (await provider.GetPlaylistAsync(online.Id))!.Tracks.Select(t => t.Id.RemoteId));
                    page.Tracks[0].IsMarked = page.Tracks[2].IsMarked = true;
                    Drag(0, 3);
                    Assert.Equal(["3", "4", "2", "1"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                    await page.ReorderTracksAsync(page.Tracks[1], page.Tracks[0], false);
                    Assert.Equal(["4", "3", "2", "1"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                    Assert.Equal(0, provider.OrderWrites);
                    var rows = page.Tracks.ToArray();
                    var refreshes = 0;
                    shell.SharedContext.LibraryChanged += (_, _) => refreshes++;
                    page.Tracks.CollectionChanged += (_, _) => refreshes++;
                    window.UpdateLayout();
                    var done = Assert.Single(view.GetVisualDescendants().OfType<Button>(),
                        button => ReferenceEquals(button.Command, page.ToggleSelectionCommand));
                    var center = done.TranslatePoint(new Point(done.Bounds.Width / 2, done.Bounds.Height / 2), window)!.Value;
                    window.MouseMove(center);
                    window.MouseDown(center, MouseButton.Left);
                    window.MouseUp(center, MouseButton.Left);
                    await page.ToggleSelectionCommand.ExecutionTask!;
                    Assert.False(page.IsSelectionMode);
                    Assert.Equal(0, refreshes);
                    Assert.Equal(rows, page.Tracks);
                }
                finally { window.Close(); }
                Assert.True(page.CanReorderTracks);
                Assert.Equal(1, provider.OrderWrites);
                Assert.Equal(["4", "3", "2", "1"], (await provider.GetPlaylistAsync(online.Id))!.Tracks.Select(t => t.Id.RemoteId));
                await page.ReorderTracksAsync(page.Tracks[0], page.Tracks[1], true);
                page.IsSelectionMode = false;
                Assert.Equal(["4", "3", "2", "1"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                await page.ReorderTracksAsync(page.Tracks[0], page.Tracks[1], true);
                await page.ReorderTracksAsync(page.Tracks[0], page.Tracks[1], true);
                await page.ToggleSelectionCommand.ExecuteAsync(null);
                Assert.Equal(1, provider.OrderWrites);
                page.IsSelectionMode = true;
                page.Filter = "Song";
                Assert.False(page.CanReorderTracks);
                page.Filter = "";
                page.SortBy(TrackSort.Title);
                Assert.False(page.CanReorderTracks);
                Assert.Equal(["1", "2", "3", "4"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                await page.ToggleSelectionCommand.ExecuteAsync(null);
                Assert.True(page.IsSorted);
                Assert.Equal(1, provider.OrderWrites);
                page.SortBy(TrackSort.Manual);
                Assert.Equal(["4", "3", "2", "1"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                await page.MoveTrackAsync(mirror.Id, page.Tracks[3].PlaylistItemId!.Value, 2);
                await page.MoveTrackAsync(mirror.Id, page.Tracks[3].PlaylistItemId!.Value, 3);
                Assert.Equal(["4", "1", "2", "3"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                Assert.Equal(1, provider.OrderWrites);
                page.SortBy(TrackSort.Title);
                await page.ToggleSelectionCommand.ExecuteAsync(null);
                Assert.Equal(2, provider.OrderWrites);
                Assert.Equal(["4", "1", "2", "3"], (await provider.GetPlaylistAsync(online.Id))!.Tracks.Select(t => t.Id.RemoteId));
                page.SortBy(TrackSort.Manual);
                provider.RejectOrder = true;
                var notifications = new List<DesktopNotification>();
                shell.SharedContext.Notifications.Published += notifications.Add;
                await page.ReorderTracksAsync(page.Tracks[0], page.Tracks[3], true);
                Assert.Equal(["1", "2", "3", "4"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                await page.ToggleSelectionCommand.ExecuteAsync(null);
                Assert.Equal(3, provider.OrderWrites);
                Assert.Contains(notifications, n => n.Level == NotificationLevel.Warning &&
                    n.Message == text.Format(LanguageManager.Keys.PlaylistOrderReadOnly, "Mine"));
                Assert.Equal(["4", "1", "2", "3"], page.Tracks.Select(row => row.Track.Id.RemoteId));

                provider.RejectOrder = false;
                await page.ReorderTracksAsync(page.Tracks[0], page.Tracks[3], true);
                await page.RemoveTrackAsync(page.Tracks[1]);
                Assert.Equal(["1", "3", "4"], page.Tracks.Select(row => row.Track.Id.RemoteId));
                Assert.Equal(["4", "1", "3"], (await provider.GetPlaylistAsync(online.Id))!.Tracks.Select(t => t.Id.RemoteId));
                await page.ToggleSelectionCommand.ExecuteAsync(null);
                Assert.Equal(4, provider.OrderWrites);
                Assert.Equal(["1", "3", "4"], (await provider.GetPlaylistAsync(online.Id))!.Tracks.Select(t => t.Id.RemoteId));
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }

    [Fact]
    public async Task LocalPlaylistOnlyPersistsDraftOnDone()
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths, []);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                await host.Settings.LoadAsync();
                await host.Get<LibraryService>().EnsureCreatedAsync();
                await host.Get<PlaybackSessionService>().InitializeAsync();
                shell.SharedContext.IsInitialized = true;
                var playlists = host.Get<PlaylistService>();
                var playlist = playlists.Create("Local");
                foreach (var id in new[] { "1", "2", "3" })
                    playlists.Add(playlist.Id, new Track { Id = new("test", id), Title = id });
                shell.SharedContext.RefreshLibrary();
                IEnumerable<string> Stored() => TrackSorting.Order(playlist, TrackSort.Manual).Select(i => i.Track.Title);
                await using (var page = new LibraryViewModel(shell.SharedContext, shell.Navigation, shell.Playback,
                    DesktopRoutes.Library, playlist.Id))
                {
                    page.IsSelectionMode = true;
                    await page.ReorderTracksAsync(page.Tracks[0], page.Tracks[2], true);
                    Assert.Equal(["2", "3", "1"], page.Tracks.Select(r => r.Track.Title));
                    Assert.Equal(["1", "2", "3"], Stored());
                    await page.ToggleSelectionCommand.ExecuteAsync(null);
                    Assert.Equal(["2", "3", "1"], Stored());
                    page.SortBy(TrackSort.Title);
                    Assert.Equal(["1", "2", "3"], page.Tracks.Select(r => r.Track.Title));
                    page.SelectedTrack = page.Tracks[0];
                    Assert.False(page.CanMoveTrack);
                    await page.MoveTrackAsync(playlist.Id, page.Tracks[0].PlaylistItemId!.Value, 1);
                    page.SortBy(TrackSort.Manual);
                    Assert.Equal(["2", "3", "1"], page.Tracks.Select(r => r.Track.Title));
                    page.IsSelectionMode = true;
                    await page.ReorderTracksAsync(page.Tracks[2], page.Tracks[0], false);
                }
                Assert.Equal(["2", "3", "1"], Stored());
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }

    [Fact]
    public void SelectingAnOnlineDestinationClearsHiddenFolderImport()
    {
        var online = new PlaylistDestination("kugou", "Kugou", true);
        var dialog = new PlaylistDialogViewModel(destinations: [new(null, "Local", false), online]);
        dialog.SelectFolder(Path.GetTempPath());
        dialog.Synchronize = true;
        dialog.SelectedDestination = online;
        Assert.Null(dialog.FolderPath);
        Assert.False(dialog.Synchronize);
        Assert.False(dialog.IsLocalDestination);
    }

    [Fact]
    public async Task HeartCanUseEditableOnlinePlaylistAndPlayerBarOffersThreeTrackActions()
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                var provider = new EditableOnlineProvider();
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths,
                    [provider]);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                var context = shell.SharedContext;
                await host.Settings.LoadAsync();
                await host.Get<LibraryService>().EnsureCreatedAsync();
                await host.Get<PlaybackSessionService>().InitializeAsync();
                context.IsInitialized = true;
                context.RefreshLibrary();

                var mirror = await host.Get<PlaylistSyncService>().CreateOnlinePlaylistAsync(provider.Id, "Online favorites", null);
                context.RefreshLibrary();
                Assert.True(host.Get<PlaylistSyncService>().IsOnlineEditable(mirror.Id));
                var track = new Track
                {
                    Id = new("kugou", "1"), Title = "Song",
                    ExternalIds = [new("kugou", "1", "song-id")]
                };
                await host.Get<PlaybackSessionService>().InsertQueueItemsAsync([new() { Track = track }], next: false);
                shell.Playback.UpdateSnapshot();
                await shell.SetFavoriteTargetAsync(new PlaylistTarget(mirror, true, provider.Id));
                Assert.Equal(mirror.Id, shell.Preferences.FavoritePlaylistId);

                await shell.ToggleQuickFavoriteAsync((_, _, incoming) => Task.FromResult<Track[]?>(incoming));
                Assert.True(shell.IsFavorite);
                Assert.Equal(track.Id, Assert.Single(provider.Added).Id);
                Assert.Equal(track.Id, Assert.Single(mirror.Items).Track.Id);
                Assert.Contains(mirror.Items, item => item.Track.ExternalIds.Any(id => id.Namespace == "kugou"));

                await shell.ToggleQuickFavoriteAsync((_, _, incoming) => Task.FromResult<Track[]?>(incoming));
                Assert.False(shell.IsFavorite);
                Assert.Empty(mirror.Items);
                Assert.Equal(track.Id, Assert.Single(provider.Removed).Id);

                var local = host.Get<PlaylistService>().Create("Local");
                context.RefreshLibrary();
                var targets = shell.GetLibraryTargets().ToArray();
                Assert.Equal(2, targets.Length);
                await shell.AddToTargetsAsync([track], targets, null, false,
                    (_, _, _) => Task.FromResult<Track[]?>(null));
                Assert.Single(provider.Added);
                Assert.Empty(mirror.Items);
                Assert.Empty(local.Items);

                var selected = track with { Id = new("kugou", "2"), ExternalIds = [new("kugou", "2", "song-id")] };
                host.Get<PlaylistService>().Add(local.Id, selected);
                Assert.Equal(selected.Id, Assert.Single(local.Items).Track.Id);
                Assert.False(shell.IsFavorite);

                var window = new MainWindow { DataContext = shell };
                window.Width = 1180;
                window.Height = 790;
                window.Show();
                try
                {
                    window.UpdateLayout();
                    Assert.Null(window.FindControl<Button>("PlaylistSaveMenuButton"));
                    var button = window.FindControl<Button>("NowPlayingMoreButton");
                    Assert.NotNull(button);
                    Assert.True(button.IsEffectivelyVisible);
                    Assert.True(button.Bounds.Width > 0);
                    Assert.True(button.IsEnabled);
                    Assert.Same(window.FindControl<Grid>("TrackInfo"), button.Parent);
                    Assert.Equal(2, Grid.GetColumn(button));
                    button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    var menu = Assert.IsType<ContextMenu>(button.ContextMenu);
                    Assert.True(menu.IsOpen);
                    Assert.Equal([text["AddToPlaylist"], text["TrackDetails"], text["ExportTracks"]],
                        menu.Items.Cast<MenuItem>().Select(item => item.Header));
                    Assert.All(menu.Items.Cast<MenuItem>(), item => Assert.NotNull(item.Icon));
                    var commands = menu.Items.Cast<MenuItem>()
                        .Select(item => Assert.IsAssignableFrom<IAsyncRelayCommand>(item.Command)).ToArray();
                    menu.Close();

                    var heart = Assert.IsType<Avalonia.Controls.Shapes.Path>(
                        window.FindControl<Button>("QuickFavoriteButton")!.Content);
                    Assert.Null(heart.Fill);

                    var matches = new[] { local.Items[0], host.Get<PlaylistService>().Add(local.Id, selected) };
                    var conflict = new FavoriteMemberDialog(matches);
                    var removal = conflict.ShowDialog<Guid?>(window);
                    var removeButton = conflict.FindControl<Button>("RemoveButton")!;
                    Assert.False(removeButton.IsEnabled);
                    conflict.FindControl<ListBox>("Members")!.SelectedIndex = 1;
                    Assert.True(removeButton.IsEnabled);
                    removeButton.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(matches[1].Id, await removal);
                    var cancel = new FavoriteMemberDialog(matches);
                    var cancelled = cancel.ShowDialog<Guid?>(window);
                    cancel.FindControl<Button>("CancelButton")!.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.Null(await cancelled);
                    host.Get<PlaylistService>().Remove(local.Id, matches[1].Id);

                    var move = new PlaylistPickerDialog(shell, [track], local.Id);
                    move.Show(window);
                    Assert.Empty(move.FindControl<StackPanel>("Rows")!.Children);
                    Assert.True(move.FindControl<ToggleSwitch>("AtStart")!.IsEnabled);
                    move.Close();

                    var choice = commands[0].ExecuteAsync(null);
                    var picker = Assert.IsType<PlaylistPickerDialog>(Assert.Single(window.OwnedWindows));
                    var rows = picker.FindControl<StackPanel>("Rows")!.Children.OfType<Grid>().ToArray();
                    Assert.Equal(2, rows.Length);
                    foreach (var row in rows)
                        row.Children.OfType<Button>().Single(item => item.Content is TextBlock)
                            .RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    Assert.True(picker.IsVisible);
                    Assert.All(rows, row => Assert.True(row.Children.OfType<CheckBox>().Single().IsChecked));
                    var confirm = picker.FindControl<Button>("Confirm")!;
                    Assert.True(confirm.IsEnabled);
                    confirm.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
                    await choice.WaitAsync(TimeSpan.FromSeconds(2));
                    Assert.True(shell.IsFavorite);
                    window.UpdateLayout();
                    var pink = Color.Parse("#FF5288");
                    Assert.Equal(pink, Assert.IsAssignableFrom<ISolidColorBrush>(heart.Fill).Color);
                    Assert.Equal(pink, Assert.IsAssignableFrom<ISolidColorBrush>(heart.Stroke).Color);
                    Assert.Equal(track.Id, Assert.Single(mirror.Items).Track.Id);
                    Assert.Contains(local.Items, item => item.Track.Id == track.Id);

                    var export = commands[2].ExecuteAsync(null);
                    Assert.IsType<TrackExportDialog>(Assert.Single(window.OwnedWindows)).Close();
                    await export.WaitAsync(TimeSpan.FromSeconds(2));
                    await commands[1].ExecuteAsync(null);
                    Assert.IsType<TrackEditorPageViewModel>(shell.Navigation.Current);
                }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            HttpClient.DefaultProxy = proxy;
        }
    }

    private sealed class EditableOnlineProvider :
        IMusicProvider, IEditablePlaylistProvider
    {
        private readonly Dictionary<string, RemotePlaylist> _remotes = [];
        private int _nextId;
        public string Id => "kugou";
        public ProviderDescriptor Descriptor => new("Kugou Music", "Editing test");
        public AuthenticationState State { get; } = new(true, "Tester", "42");
        public IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; } = [new("kugou", "song-id")];
        public ExternalMusicId GetNativePlaylistId(string remoteId) => new(Id, remoteId, "song-id");
        private Track AsTrack(ExternalMusicIdentity identity) => new()
        {
            Id = new(Id, identity.GetValue("song-id") ?? identity.GetValue("song-id")!),
            Title = "Song " + identity.GetValue("song-id"), ExternalIdentities = [identity]
        };

        public List<Track> Added { get; } = [];
        public List<Track> Removed { get; } = [];
        public void MarkFavorites(string id) => _remotes[id] = _remotes[id] with { IsEditable = false, IsFavorites = true };

        public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default) =>
            Task.FromResult(_remotes.GetValueOrDefault(playlistId));

        public IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<RemotePlaylistSummary>>(_remotes.Values.Select(Summary).ToArray());

        public Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
            CancellationToken cancellationToken = default)
        {
            if (userId != State.UserId) return Task.FromException<RemotePlaylistSummary>(new ProviderException("Wrong account"));
            var id = $"owned:{++_nextId}";
            _remotes[id] = new RemotePlaylist
            {
                Id = id, ProviderId = Id, Name = name, Description = description, IsComplete = true, IsEditable = true
            };
            return Task.FromResult(Summary(_remotes[id]));
        }

        public Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
            CancellationToken cancellationToken = default) => Task.CompletedTask;

        public Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
        {
            _remotes.Remove(playlistId);
            return Task.CompletedTask;
        }

        public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
            CancellationToken cancellationToken = default)
        {
            var tracks = recordings.Select(AsTrack).ToArray();
            Added.AddRange(tracks);
            var remote = _remotes[playlistId];
            _remotes[playlistId] = remote with { Tracks = [.. remote.Tracks, .. tracks] };
            return Task.CompletedTask;
        }

        public int OrderWrites { get; private set; }
        public bool RejectOrder { get; set; }
        public Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
            CancellationToken cancellationToken = default)
        {
            var remote = _remotes[playlistId];
            OrderWrites++;
            if (RejectOrder) return Task.FromResult(PlaylistReorderResult.ReadOnly);
            var entries = remote.Tracks.ToDictionary(track => track.Id.RemoteId);
            _remotes[playlistId] = remote with { Tracks = change.OrderedEntryKeys.Select(key => entries[key]).ToArray() };
            return Task.FromResult(PlaylistReorderResult.Accepted);
        }

        public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
            CancellationToken cancellationToken = default)
        {
            var tracks = recordings.Select(AsTrack).ToArray();
            Removed.AddRange(tracks);
            var remote = _remotes[playlistId];
            _remotes[playlistId] = remote with
            {
                Tracks = remote.Tracks.Where(track => tracks.All(item => item.Id != track.Id)).ToArray()
            };
            return Task.CompletedTask;
        }

        private static RemotePlaylistSummary Summary(RemotePlaylist playlist) =>
            new(playlist.Id, playlist.Name, playlist.Tracks.Count) { IsEditable = true };
        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(State);
        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
