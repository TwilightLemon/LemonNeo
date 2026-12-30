using Avalonia.Headless;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Shell;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class QuickFavoriteTests
{
    [Fact]
    public async Task PlaybackHeartTogglesOnlyTheCurrentTrackInTheFavoritePlaylist()
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
            await session.Dispatch<bool>(async () =>
            {
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                var context = shell.SharedContext;
                var library = host.Get<LibraryService>();
                var playlists = host.Get<PlaylistService>();
                var playback = host.Get<PlaybackSessionService>();
                var track = new Track { Id = new("test", "1"), Title = "Song" };
                await host.Settings.LoadAsync();
                await library.EnsureCreatedAsync();
                await playback.InitializeAsync();
                await playback.InsertQueueItemsAsync([new() { Track = track }], next: false);
                context.IsInitialized = true;
                shell.Playback.UpdateSnapshot();

                var reviews = 0;
                Task ToggleAsync() => shell.ToggleQuickFavoriteAsync((_, _, incoming) =>
                {
                    reviews++;
                    return Task.FromResult<Track[]?>(incoming);
                });

                await ToggleAsync();
                var favorites = Assert.Single(context.Playlists);
                Assert.Equal(track.Id, Assert.Single(favorites.Items).Track.Id);
                Assert.True(shell.IsFavorite);
                Assert.Equal(text[LanguageManager.Keys.RemoveFavorite], shell.QuickFavoriteLabel);
                await ToggleAsync();
                Assert.Empty(favorites.Items);
                Assert.False(shell.IsFavorite);
                Assert.Equal(text[LanguageManager.Keys.QuickFavorite], shell.QuickFavoriteLabel);
                Assert.Equal(1, reviews);
                await ToggleAsync();
                Assert.Equal(track.Id, Assert.Single(favorites.Items).Track.Id);

                var custom = playlists.Create("Custom");
                playlists.Add(custom.Id, track);
                var other = playlists.Add(custom.Id, track with { Id = new("other", "1") });
                var duplicate = playlists.Add(custom.Id, track with { Title = "Old title" });
                context.RefreshLibrary();
                await shell.SetFavoriteAsync(custom);
                await ToggleAsync(); // Multiple occurrences require an explicit selection.
                Assert.True(shell.IsFavorite);
                Assert.Equal(3, custom.Items.Count);
                await shell.ToggleQuickFavoriteAsync((_, _, incoming) => Task.FromResult<Track[]?>(incoming),
                    members =>
                    {
                        Assert.Equal(2, members.Count);
                        return Task.FromResult<Guid?>(duplicate.Id);
                    });
                Assert.True(shell.IsFavorite);
                Assert.DoesNotContain(custom.Items, item => item.Id == duplicate.Id);
                await ToggleAsync();
                Assert.False(shell.IsFavorite);
                Assert.Equal(custom.Id, shell.Preferences.FavoritePlaylistId);
                await library.LoadAsync();
                Assert.Equal(other.Id, Assert.Single(playlists.GetRequired(custom.Id).Items).Id);
                Assert.Equal(track.Id, Assert.Single(playlists.GetRequired(favorites.Id).Items).Track.Id);
                Assert.Equal(track.Id, playback.Snapshot.CurrentTrack?.Id);
                return true;
            }, CancellationToken.None);
        }
        finally
        {
            HttpClient.DefaultProxy = proxy;
        }
    }
}
