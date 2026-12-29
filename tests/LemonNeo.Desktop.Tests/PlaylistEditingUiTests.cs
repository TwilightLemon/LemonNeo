using Avalonia.Controls;
using Avalonia.Headless;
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
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Library;
using LemonNeo.Desktop.Views.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class PlaylistEditingUiTests
{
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
            await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
            await session.Dispatch<bool>(async () =>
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
            Title = "Song", ExternalIdentities = [identity]
        };

        public List<Track> Added { get; } = [];
        public List<Track> Removed { get; } = [];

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
