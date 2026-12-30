using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Settings;
using LemonNeo.Application;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Controls.Shared;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Accounts;
using LemonNeo.Desktop.ViewModels.Catalog;
using LemonNeo.Desktop.ViewModels.Discovery;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.Views.Discovery;
using LemonNeo.Desktop.Views.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class DiscoveryTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task LibraryHostsAllProvidersWithoutAddingHistory() => WithShell(async (window, shell, providers) =>
    {
        var nav = shell.Navigation;
        var library = Assert.IsType<LibraryHomeViewModel>(nav.Current);
        Assert.Same(nav.Discovery, library.Discovery);
        Assert.True(library.Discovery.ShowSignIn);
        Assert.Empty(nav.DiscoveryAccounts);
        Assert.Same(nav.NavigateCommand, window.FindControl<Button>("LibraryNavigationButton")!.Command);
        foreach (var provider in providers)
        {
            provider.SignIn("42");
            shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
        }
        Assert.True(library.Discovery.ShowSelector);
        Assert.False(library.Discovery.ShowSignIn);
        Assert.Equal(3, nav.DiscoveryAccounts.Count);
        Assert.Equal([1, 0, 0], providers.Select(p => p.NewSongCalls));
        var playlists = shell.SharedContext.Host.Get<PlaylistService>();
        for (var i = 0; i < 4; i++)
            playlists.Add(playlists.Create($"Test {i}").Id, providers[0].Song(i));
        shell.SharedContext.RefreshLibrary();
        Assert.Equal(3, library.Playlists.Count);
        library.ToggleAllCommand.Execute(null);
        Assert.Equal(4, library.Playlists.Count);
        library.ToggleAllCommand.Execute(null);
        window.Width = window.MinWidth;
        window.Height = window.MinHeight;
        window.UpdateLayout();
        var panel = Assert.Single(nav.Host.GetVisualDescendants().OfType<DiscoveryPanel>());
        Assert.Single(nav.Host.GetVisualDescendants().OfType<ScrollViewer>(), v => v.Classes.Contains("pageScroll"));
        Assert.False(Assert.Single(nav.Host.GetVisualDescendants().OfType<Expander>()).IsExpanded);
        var selector = panel.FindControl<ItemsControl>("DiscoveryPlatforms")!;
        Assert.True(selector.IsEffectivelyVisible);
        foreach (var account in nav.DiscoveryAccounts)
        {
            var button = Assert.Single(selector.GetVisualDescendants().OfType<Button>(), b => b.DataContext == account);
            Assert.Same(account.SelectCommand, button.Command);
            await account.SelectCommand.ExecuteAsync(null);
            window.UpdateLayout();
            Assert.Same(library, nav.Current);
            Assert.False(nav.CanGoBack);
            var feed = nav.Discovery.Current!;
            Assert.Same(account, feed.Account);
            Assert.Same(account, Assert.Single(nav.DiscoveryAccounts, a => a.IsSelected));
            Assert.Contains("active", button.Classes);
            Assert.Equal([DiscoveryKind.Daily, DiscoveryKind.Radio], feed.Banners.Select(s => s.Section.Kind));
            Assert.Equal([DiscoveryKind.NewSongs, DiscoveryKind.Playlists, DiscoveryKind.Charts, DiscoveryKind.NewAlbums],
                feed.Rows.Select(s => s.Section.Kind));
            Assert.All(feed.Sections, section => Assert.True(section.HasCards && !section.HasFailed));
            var features = panel.GetVisualDescendants().OfType<Button>()
                .Where(b => b.IsEffectivelyVisible && b.Classes.Contains("feature")).ToArray();
            Assert.Equal(2, features.Length);
            foreach (var banner in feed.Banners)
            {
                var play = Assert.Single(panel.GetVisualDescendants().OfType<Button>(), b =>
                    b.Command == banner.PlayAllCommand && b.IsEffectivelyVisible && b.Classes.Contains("compact"));
                Assert.True(play.TranslatePoint(new Point(0, play.Bounds.Height), window)!.Value.Y <
                    window.Bounds.Height - 85);
            }
            Assert.All(features, b =>
            {
                Assert.True(b.Bounds.Width > 0);
                Assert.InRange(b.TranslatePoint(default, nav.Host)!.Value.X, 0, nav.Host.Bounds.Width - b.Bounds.Width);
            });
        }
        var home = nav.Discovery.Current!;
        await home.Rows.Single(s => s.Section.Kind == DiscoveryKind.Playlists).Cards[0].OpenCommand.ExecuteAsync(null);
        Assert.Single(Assert.IsType<CatalogDetailViewModel>(nav.Current).Tracks);
        await nav.GoBackAsync();
        Assert.Same(library, nav.Current);
        Assert.Same(home, nav.Discovery.Current);
        await home.Banners[0].OpenCommand.ExecuteAsync(null);
        Assert.Equal(9, Assert.IsType<DiscoveryDetailViewModel>(nav.Current).Tracks.Count);
        providers[2].Expire();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(nav.IsLibrary);
        Assert.True(nav.ShowLoginReminder);
        Assert.Equal(2, nav.DiscoveryAccounts.Count);
        Assert.True(home.Account.Token.IsCancellationRequested);
        Assert.False(nav.CanGoForward);
        Assert.False(nav.CanGoBack);
        await nav.SignInAgainCommand.ExecuteAsync(null);
        Assert.Equal(providers[2].Id, Assert.IsType<AccountsViewModel>(nav.Current).SelectedService?.Id);
    });

    [Fact]
    public Task ManualSelectionIsSavedAndAutomaticFallbackDoesNotOverwriteIt() =>
        WithShell(async (window, shell, providers) =>
        {
            var nav = shell.Navigation;
            var context = shell.SharedContext;
            var service = nav.Discovery;
            Assert.True(service.ShowName);
            Assert.False(service.ShowSelector);
            Assert.Null(context.Settings.Get<LibraryPreferences>().PreferredDiscoveryProviderId);
            var first = service.Current;
            providers[1].SignIn("43");
            context.NotifyAuthenticationChanged(providers[1].Id);
            await service.Accounts[1].SelectCommand.ExecuteAsync(null);
            var second = service.Current!;
            var path = context.Host.Paths.GetEntityConfigurationFile(PackageNames.Desktop, nameof(LibraryPreferences));
            Assert.Contains(providers[1].Id, await File.ReadAllTextAsync(path));
            await nav.NavigateAsync(DesktopRoutes.Search);
            await nav.GoBackAsync();
            window.UpdateLayout();
            Assert.Same(second, service.Current);
            Assert.Contains(nav.Host.GetVisualDescendants().OfType<Button>(), b =>
                b.IsEffectivelyVisible && b.DataContext == second.Account && b.Classes.Contains("active"));
            providers[1].Expire();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
            Assert.True(nav.ShowLoginReminder);
            Assert.Same(first, service.Current);
            Assert.Equal(1, providers[0].NewSongCalls);
            Assert.Equal(providers[1].Id, context.Settings.Get<LibraryPreferences>().PreferredDiscoveryProviderId);
            providers[1].SignIn("44");
            context.NotifyAuthenticationChanged(providers[1].Id);
            Assert.Same(providers[1], service.Current!.Account.Provider);
            Assert.NotSame(second, service.Current);
            Assert.Equal(2, providers[1].NewSongCalls);
            Assert.False(nav.ShowLoginReminder);
        }, restored: true);

    [Fact]
    public Task StartupLoadsOnlyPreferredPlatformAndThirdPartyRadioCanFillTheRow() =>
        WithShell(async (window, shell, providers) =>
        {
            var nav = shell.Navigation;
            var home = nav.Discovery.Current!;
            Assert.Same(providers[2], home.Account.Provider);
            Assert.Equal([0, 0, 1], providers.Select(p => p.RadioCalls));
            Assert.Equal(DiscoveryKind.Radio, Assert.Single(home.Banners).Section.Kind);
            Assert.Empty(home.Rows);
            window.UpdateLayout();
            Assert.Contains(nav.Host.GetVisualDescendants().OfType<Button>(),
                b => b.IsEffectivelyVisible && b.Command == home.Banners[0].OpenCommand);
            await nav.DiscoveryAccounts[0].SelectCommand.ExecuteAsync(null);
            await home.Account.SelectCommand.ExecuteAsync(null);
            Assert.Same(home, nav.Discovery.Current);
            Assert.Equal(1, providers[2].RadioCalls);
        }, preferred: "custom");

    [Fact]
    public Task NoDiscoveryPluginKeepsLibraryActionsAndHidesPanel() =>
        WithShell((_, shell, _) =>
        {
            var home = Assert.IsType<LibraryHomeViewModel>(shell.Navigation.Current);
            Assert.False(home.Discovery.Available);
            Assert.False(home.Discovery.ShowSignIn);
            Assert.True(home.CanInteract);
            Assert.False(Assert.Single(shell.Navigation.Host.GetVisualDescendants().OfType<DiscoveryPanel>()).IsVisible);
            return Task.CompletedTask;
        }, noProviders: true);

    [Fact]
    public Task LateResponseFromInactivePlatformIsDiscarded() => WithShell(async (_, shell, providers) =>
    {
        var nav = shell.Navigation;
        var provider = providers[0];
        provider.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        provider.SignIn("42");
        shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
        var old = nav.Discovery.Current!;
        Assert.True(old.IsBusy);
        Assert.True(nav.Current.CanInteract);
        providers[1].SignIn("43");
        shell.SharedContext.NotifyAuthenticationChanged(providers[1].Id);
        try
        {
            await nav.DiscoveryAccounts[1].SelectCommand.ExecuteAsync(null);
            Assert.True(provider.SongToken.IsCancellationRequested);
            var current = nav.Discovery.Current!;
            provider.Pending.SetResult(new DiscoveryResult { Tracks = [provider.Song(99)] });
            await WaitUntilAsync(() => !old.IsBusy);
            Assert.Null(old.Rows[0].Result);
            Assert.Same(current, nav.Discovery.Current);
            Assert.Equal(providers[1].Id, current.Rows[0].Result!.Tracks[0].Id.ProviderId);
        }
        finally { provider.Pending.TrySetResult(new DiscoveryResult()); }
    });

    [Fact]
    public Task FailedSectionListStaysOnSelectedServiceAndCanRetry() => WithShell(async (_, shell, providers) =>
    {
        var service = shell.Navigation.Discovery;
        var provider = providers[1];
        provider.SignIn("42");
        provider.FailSections = true;
        shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
        await service.Accounts[1].SelectCommand.ExecuteAsync(null);
        var feed = service.Current!;
        Assert.Same(provider, feed.Account.Provider);
        Assert.True(feed.HasFailed);
        Assert.False(feed.ShowEmpty);
        Assert.True(shell.Navigation.Current.CanInteract);
        provider.FailSections = false;
        await feed.RefreshCommand.ExecuteAsync(null);
        Assert.False(feed.HasFailed);
        Assert.NotEmpty(feed.Sections);
    }, restored: true);

    [Fact]
    public Task DailyBannerRetriesAfterFailedRefreshWithCachedTracks() => WithShell(async (_, shell, providers) =>
    {
        var feed = shell.Navigation.Discovery.Current!;
        var daily = feed.Banners[0];
        providers[0].FailDaily = true;
        await feed.RefreshCommand.ExecuteAsync(null);
        Assert.True(daily.HasTracks && daily.HasFailed);
        providers[0].FailDaily = false;
        await daily.OpenCommand.ExecuteAsync(null);
        Assert.Equal(3, providers[0].DailyCalls);
        Assert.IsType<DiscoveryDetailViewModel>(shell.Navigation.Current);
    }, restored: true);

    [Fact]
    public Task StopSupersedesPendingRadioStart() => WithShell(async (_, shell, providers) =>
    {
        var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
        var provider = providers[0];
        var play = session.PlayTrackAsync(provider.Song(99));
        provider.RadioBatch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            provider.SignIn("42");
            shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
            var radio = shell.Navigation.Discovery.Current!.Banners[1];
            var opening = radio.OpenCommand.ExecuteAsync(null);
            Assert.False(opening.IsCompleted);
            await session.StopAsync();
            provider.RadioBatch.SetResult(new DiscoveryResult { Tracks = [provider.Song(1)] });
            await opening.WaitAsync(TimeSpan.FromSeconds(3));
            Assert.False(session.Snapshot.IsRadio);
            Assert.Equal(PlaybackState.Stopped, session.Snapshot.State);
        }
        finally
        {
            provider.RadioBatch.TrySetResult(new DiscoveryResult());
            await session.ClearQueueAsync();
            await ObserveAsync(play);
        }
    });

    [Fact]
    public Task ChartsUseFullCoversAndKeepSmallSongThumbnails() => WithShell(async (window, shell, providers) =>
    {
        var nav = shell.Navigation;
        foreach (var provider in providers)
        {
            if (!provider.State.IsAuthenticated)
            {
                provider.SignIn("42");
                shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
            }
            await nav.DiscoveryAccounts.Single(item => item.Provider == provider).SelectCommand.ExecuteAsync(null);
            window.UpdateLayout();
            var home = nav.Discovery.Current!;
            var artwork = nav.Host.GetVisualDescendants().OfType<Artwork>().Where(a => a.IsEffectivelyVisible).ToArray();
            Assert.Contains(artwork, a => a.Width == 48 && a.DecodeWidth == 128);
            Assert.Contains(artwork, a => a.DecodeWidth >= 400);
            await home.Sections.Single(s => s.Section.Kind == DiscoveryKind.Charts).OpenCommand.ExecuteAsync(null);
            window.UpdateLayout();
            var covers = nav.Host.GetVisualDescendants().OfType<Artwork>().Where(a => a.IsEffectivelyVisible).ToArray();
            Assert.NotEmpty(covers);
            Assert.All(covers, cover => Assert.True(cover.DecodeWidth >= 400));
            await nav.GoBackAsync();
        }
    }, restored: true);

    [Fact]
    public Task DiscoveryAutoPagesAndReusesFixedResponses() => WithShell(async (window, shell, providers) =>
    {
        var nav = shell.Navigation;
        var provider = providers[0];
        var home = nav.Discovery.Current!;
        var section = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs).Section;
        var initial = new DiscoveryResult { Tracks = Enumerable.Range(1, 50).Select(provider.Song).ToArray(), HasMore = true };
        provider.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        await nav.OpenSectionAsync(home.Account, section, initial);
        var detail = Assert.IsType<DiscoveryDetailViewModel>(nav.Current);
        window.UpdateLayout();
        var scroll = nav.Host.GetVisualDescendants().OfType<ScrollViewer>()
            .Single(v => v.TemplatedParent is ListBox { Name: "TrackList" });
        scroll.ScrollToEnd();
        window.UpdateLayout();
        await WaitUntilAsync(() => provider.LastSongPage == 2);
        var calls = provider.NewSongCalls;
        await detail.LoadMoreAsync();
        Assert.Equal(calls, provider.NewSongCalls);
        provider.Pending.SetResult(new DiscoveryResult { Tracks = [provider.Song(50), provider.Song(51)] });
        await WaitUntilAsync(() => detail.Tracks.Count == 51);
        Assert.False(detail.CanLoadMore);
        await nav.GoBackAsync();
        await nav.OpenSectionAsync(home.Account, section, new DiscoveryResult
            { Tracks = Enumerable.Range(1, 95).Select(provider.Song).ToArray(), LocalPageSize = 50 });
        var fixedList = Assert.IsType<DiscoveryDetailViewModel>(nav.Current);
        Assert.Equal(50, fixedList.Tracks.Count);
        await fixedList.LoadMoreAsync();
        Assert.Equal(95, fixedList.Tracks.Count);
        Assert.Equal(calls, provider.NewSongCalls);
    }, restored: true);

    [Fact]
    public Task OpeningPendingSectionReusesRequestAndShowsFullList() =>
        WithShell(async (_, shell, providers) =>
        {
            var nav = shell.Navigation;
            var provider = providers[0];
            var pending = provider.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.SignIn("42");
            shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
            var home = nav.Discovery.Current!;
            var songs = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs);
            var open = songs.OpenCommand.ExecuteAsync(null);
            pending.SetResult(new DiscoveryResult { Tracks = Enumerable.Range(1, 23).Select(provider.Song).ToArray() });
            await open;
            Assert.Equal(1, provider.NewSongCalls);
            Assert.Equal(6, songs.PreviewTracks.Count);
            Assert.Equal(23, Assert.IsType<DiscoveryDetailViewModel>(nav.Current).Tracks.Count);
        });

    [Fact]
    public Task CancelledRefreshRetainsPreviousRecommendations() => WithShell(async (_, shell, providers) =>
    {
        var nav = shell.Navigation;
        var home = nav.Discovery.Current!;
        var previous = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs).Result;
        Assert.NotNull(previous);
        var pending = providers[0].Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var refresh = home.RefreshCommand.ExecuteAsync(null);
        Assert.True(home.IsBusy);
        home.CancelOperationCommand.Execute(null);
        pending.SetResult(new DiscoveryResult());
        await refresh;

        Assert.False(home.IsBusy);
        var songs = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs);
        Assert.Same(previous, songs.Result);
        Assert.True(songs.HasTracks);
        Assert.False(songs.HasFailed);
    }, restored: true);

    [Fact]
    public Task FailedSectionCanRetryAndReloginCancelsOldLoad() => WithShell(async (_, shell, providers) =>
    {
        var nav = shell.Navigation;
        var provider = providers[0];
        provider.SignIn("42");
        provider.FailSongs = true;
        shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
        var account = Assert.Single(nav.DiscoveryAccounts);
        var home = nav.Discovery.Current!;
        var songs = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs);
        Assert.True(songs.HasFailed);
        Assert.True(home.Rows.Single(s => s.Section.Kind == DiscoveryKind.Playlists).HasCards);
        provider.FailSongs = false;
        await songs.RefreshCommand.ExecuteAsync(null);
        Assert.True(songs.HasTracks);
        Assert.False(songs.HasFailed);
        provider.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
        var slow = songs.RefreshCommand.ExecuteAsync(null);
        provider.SignIn("43");
        shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
        Assert.True(account.Token.IsCancellationRequested);
        provider.Pending.SetResult(new DiscoveryResult());
        await slow;
        Assert.True(songs.HasTracks);
        Assert.True(nav.IsLibrary);
        Assert.False(nav.ShowLoginReminder);
        Assert.NotSame(account, Assert.Single(nav.DiscoveryAccounts));
        provider.Expire();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.Empty(nav.DiscoveryAccounts);
        Assert.True(nav.ShowLoginReminder);
    });

    [Fact]
    public Task ExpiryInPlaylistDetailDoesNotLeaveDuplicateLibraryOrStaleForwardEntry() =>
        WithShell(async (_, shell, providers) =>
        {
            var nav = shell.Navigation;
            var home = nav.Discovery.Current!;
            await home.Rows.Single(s => s.Section.Kind == DiscoveryKind.Playlists).Cards[0].OpenCommand.ExecuteAsync(null);
            Assert.IsType<CatalogDetailViewModel>(nav.Current);
            providers[0].Expire();
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);

            Assert.True(nav.IsLibrary);
            Assert.True(nav.ShowLoginReminder);
            Assert.False(nav.CanGoBack);
            Assert.False(nav.CanGoForward);
            nav.DismissLoginReminderCommand.Execute(null);
            Assert.False(nav.ShowLoginReminder);
        }, restored: true);

    [Fact]
    public Task RestoredSessionsShowAtStartupAndSignOutLeavesOtherPlatformsOpen() =>
        WithShell(async (window, shell, providers) =>
        {
            var nav = shell.Navigation;
            var current = Assert.Single(nav.DiscoveryAccounts);
            Assert.Same(providers[0], current.Provider);
            providers[0].Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            var page = nav.Discovery.Current!;
            var refresh = page.RefreshCommand.ExecuteAsync(null);
            Assert.True(page.IsBusy);
            Assert.True(page.Rows.Single(s => s.Section.Kind == DiscoveryKind.Playlists).HasCards);
            providers[1].SignIn("70");
            shell.SharedContext.NotifyAuthenticationChanged(providers[1].Id);
            await providers[1].SignOutAsync(default);
            shell.SharedContext.NotifyAuthenticationChanged(providers[1].Id);
            Assert.Same(current, Assert.Single(nav.DiscoveryAccounts));
            Assert.Same(page, nav.Discovery.Current);
            Assert.False(nav.ShowLoginReminder);
            providers[0].Pending!.SetResult(new DiscoveryResult
            {
                Tracks = [new Track { Id = new("kugou", "42"), Title = "Late song" }]
            });
            await refresh;
            window.UpdateLayout();
            Assert.False(page.IsBusy);
            Assert.Contains(nav.Host.GetVisualDescendants().OfType<TextBlock>(),
                t => t.IsEffectivelyVisible && t.Text == "Late song");
        }, restored: true);

    [Fact]
    public Task OffscreenAndRapidlyReboundArtworkOnlyRequestsTheFinalVisibleCover() =>
        WithShell(async (_, _, _) =>
        {
            using var paths = new TestPaths();
            var handler = new CoverHandler();
            using var client = new HttpClient(handler);
            await using var cache = new ImageCache(() => paths.CacheDirectory, client, NullLogger<ImageCache>.Instance);
            await using var loader = new ArtworkService(cache, NullLogger<ArtworkService>.Instance);
            var art = new Artwork
            {
                Width = 168, Height = 168, DecodeWidth = 400, DeferOffscreen = true,
                Loader = loader, SourceUri = new Uri("https://example.invalid/initial")
            };
            var scroll = new ScrollViewer
            {
                Content = new StackPanel { Children = { new Border { Height = 1100 }, new Viewbox { Child = art } } }
            };
            var preview = new Window { Width = 300, Height = 320, Content = scroll };
            preview.Show();
            try
            {
                preview.UpdateLayout();
                await Task.Delay(140);
                Assert.Empty(handler.Calls);
                scroll.Offset = new Vector(0, 1100);
                preview.UpdateLayout();
                for (var i = 0; i < 40; i++) art.SourceUri = new Uri($"https://example.invalid/{i}");
                await WaitUntilAsync(() => !handler.Calls.IsEmpty);
                Assert.Equal("/39", Assert.Single(handler.Calls));
            }
            finally { preview.Close(); }
        });

    private sealed class CoverHandler : HttpMessageHandler
    {
        public readonly System.Collections.Concurrent.ConcurrentQueue<string> Calls = new();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls.Enqueue(request.RequestUri!.AbsolutePath);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.NotFound));
        }
    }

    [Fact]
    public Task RadioStartsFromCardAndCoalescesRefillWhenSkippingPastTheTail() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var provider = providers[0];
            var nav = shell.Navigation;
            var home = nav.Discovery.Current!;
            var shelf = home.Sections.Single(s => s.IsRadio);
            var refill = new TaskCompletionSource<DiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.RadioBatch = refill;
            var mode = session.Snapshot.Mode;
            var opening = shelf.OpenCommand.ExecuteAsync(null);
            try
            {
                Assert.Same(home, nav.Discovery.Current);
                Assert.True(session.Snapshot.IsRadio);
                Assert.Same(shelf.OpenCommand, shelf.PlayAllCommand);
                Assert.Equal("1", session.Snapshot.CurrentTrack?.Id.RemoteId);
                Assert.Equal(1, provider.RadioCalls);
                providers[1].SignIn("43");
                shell.SharedContext.NotifyAuthenticationChanged(providers[1].Id);
                await nav.DiscoveryAccounts[1].SelectCommand.ExecuteAsync(null);
                Assert.Same(providers[1], nav.Discovery.Current!.Account.Provider);
                Assert.Equal(home.Account.Token, session.Snapshot.RadioAccount);
                await nav.NavigateAsync(DesktopRoutes.Search);
                var skips = Enumerable.Range(0, 15).Select(_ => session.NextAsync()).ToArray();
                await provider.Refilling.Task.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.Same(skips[8], skips[^1]);
                Assert.Equal(2, provider.RadioCalls);
                Assert.Equal("9", session.Snapshot.CurrentTrack?.Id.RemoteId);
                refill.SetResult(new DiscoveryResult { Tracks = Enumerable.Range(8, 9).Select(provider.Song).ToArray() });
                await WaitUntilAsync(() => session.Snapshot.CurrentTrack?.Id.RemoteId == "10");
                Assert.Equal(16, session.Snapshot.QueueCount);
                Assert.Equal(2, provider.RadioCalls);
                Assert.Equal(mode, session.Snapshot.Mode);
                await session.ClearQueueAsync();
                await ObserveAsync(Task.WhenAll(skips));
                await opening;
                Assert.False(session.Snapshot.IsRadio);
            }
            finally
            {
                refill.TrySetResult(new DiscoveryResult());
                await session.ClearQueueAsync();
            }
        }, restored: true);

    [Fact]
    public Task RadioBoundsSkippedSongsAfterTryingAllQualities() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var provider = providers[0];
            var songs = Enumerable.Range(1, 12).Select(provider.Song).ToArray();
            provider.Unavailable = true;
            await session.PlayRadioAsync(songs, _ => Task.FromResult<IReadOnlyList<Track>>([]), default);
            Assert.Equal(6 * AudioQualities.Descending.Count, provider.PlaybackCalls);
            Assert.Equal("6", session.Snapshot.CurrentTrack?.Id.RemoteId);
            Assert.Equal(PlaybackResolver.NoPlayableSource, session.Snapshot.Error);

            // An explicit selection never skips ahead, even inside a radio queue.
            await Assert.ThrowsAsync<PlaybackSourceUnavailableException>(() => session.PreviousAsync());
            Assert.Equal("5", session.Snapshot.CurrentTrack?.Id.RemoteId);
            Assert.Equal(7 * AudioQualities.Descending.Count, provider.PlaybackCalls);
            Assert.Equal(PlaybackResolver.NoPlayableSource, session.Snapshot.Error);
        });

    [Fact]
    public Task LongRadioSessionBoundsHistoryAndCancelsRefillsOnSignOut() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var provider = providers[0];
            using var account = new CancellationTokenSource();
            var sequence = 0;
            Task<IReadOnlyList<Track>> Fetch(CancellationToken token)
            {
                token.ThrowIfCancellationRequested();
                var start = Interlocked.Add(ref sequence, 10) - 9;
                return Task.FromResult<IReadOnlyList<Track>>(Enumerable.Range(start, 10).Select(provider.Song).ToArray());
            }

            var requests = new List<Task>();
            try
            {
                requests.Add(session.PlayRadioAsync(await Fetch(default), Fetch, account.Token));
                for (var i = 2; i <= 70; i++)
                {
                    requests.Add(session.NextAsync());
                    await WaitUntilAsync(() => session.Snapshot.CurrentTrack?.Id.RemoteId == i.ToString());
                    Assert.InRange(session.Snapshot.QueueCount, 1, 48);
                }
                Assert.DoesNotContain(session.Snapshot.QueueItems, item => item.Track.Id.RemoteId == "1");
                await account.CancelAsync();
                await WaitUntilAsync(() => !session.Snapshot.IsRadio);
                Assert.Equal("70", session.Snapshot.CurrentTrack?.Id.RemoteId);
            }
            finally { await session.ClearQueueAsync(); }
            await ObserveAsync(Task.WhenAll(requests));
        });

    [Fact]
    public Task LateRadioAdvanceCannotOverrideExplicitReplayOfSameQueueItem() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var provider = providers[0];
            var refill = new TaskCompletionSource<IReadOnlyList<Track>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var radio = session.PlayRadioAsync([provider.Song(1)], _ => refill.Task, default);
            var advance = session.NextAsync();
            var replay = session.PlayQueueItemAsync(session.Snapshot.CurrentQueueItemId!.Value);
            var request = session.Snapshot.RequestId;
            try
            {
                refill.SetResult([provider.Song(2)]);
                await WaitUntilAsync(() => session.Snapshot.QueueCount == 2);
                await WaitUntilAsync(() => advance.IsCompleted || session.Snapshot.RequestId != request);
                Assert.Equal(request, session.Snapshot.RequestId);
                Assert.Equal("1", session.Snapshot.CurrentTrack?.Id.RemoteId);
            }
            finally
            {
                await session.ClearQueueAsync();
                await ObserveAsync(Task.WhenAll(radio, advance, replay));
            }
        });

    [Fact]
    public Task ReplacingRadioDiscardsLateBatchAndPreservesNewQueue() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var provider = providers[0];
            var requested = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
            var late = new TaskCompletionSource<IReadOnlyList<Track>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var radio = session.PlayRadioAsync([provider.Song(1)], ct =>
            {
                requested.TrySetResult(ct);
                return late.Task;
            }, default);
            try
            {
                var token = await requested.Task.WaitAsync(TimeSpan.FromSeconds(5));
                var pending = session.NextAsync();
                var replacement = session.PlayTrackAsync(provider.Song(98));
                await WaitUntilAsync(() => token.IsCancellationRequested);
                late.SetResult([provider.Song(2)]);
                await pending.WaitAsync(TimeSpan.FromSeconds(5));
                Assert.False(session.Snapshot.IsRadio);
                Assert.Equal("98", Assert.Single(session.Snapshot.QueueItems).Track.Id.RemoteId);
                await session.ClearQueueAsync();
                await ObserveAsync(replacement);
                await ObserveAsync(radio);
            }
            finally
            {
                late.TrySetResult([]);
                await session.ClearQueueAsync();
            }
        });

    [Fact]
    public Task AccountsOnlyShowListeningAndKeepSettingsSeparate() =>
        WithShell(async (window, shell, providers) =>
        {
            var nav = shell.Navigation;
            var source = providers[0];
            await nav.OpenAccountAsync(source.Id);
            window.UpdateLayout();
            var page = Assert.IsType<AccountsViewModel>(nav.Current);
            Assert.True(page.SupportsListening);
            Assert.False(page.Listening);
            var toggles = window.GetVisualDescendants().OfType<ToggleSwitch>()
                .Where(toggle => toggle.DataContext == page && toggle.IsEffectivelyVisible).ToArray();
            Assert.Single(toggles).IsChecked = true;
            Assert.True(page.Listening);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "PlatformFavoriteButton" or "RefreshFavoritesButton");

            var context = shell.SharedContext;
            providers[1].SignIn("42");
            context.NotifyAuthenticationChanged(providers[1].Id);
            await nav.OpenAccountAsync(providers[1].Id);
            Assert.False(Assert.IsType<AccountsViewModel>(nav.Current).Listening);
            await nav.OpenAccountAsync(source.Id);
            page = Assert.IsType<AccountsViewModel>(nav.Current);
            source.SignIn("43");
            context.NotifyAuthenticationChanged(source.Id);
            Assert.False(page.Listening);
            source.SignIn("42");
            context.NotifyAuthenticationChanged(source.Id);
            Assert.True(page.Listening);
            await context.Host.Settings.SaveAsync();
            var path = context.Host.Paths.GetEntityConfigurationFile(PackageNames.Desktop, nameof(FeedbackPreferences));
            Assert.Contains("\"userId\": \"42\"", await File.ReadAllTextAsync(path));
            page.Listening = false;
            await context.Host.Settings.SaveAsync();
            Assert.DoesNotContain("42", await File.ReadAllTextAsync(path));
        }, restored: true);

    [Fact]
    public Task RadioWithoutFeedbackShowsDisabledButtonOnlyForRecommendations() =>
        WithShell(async (window, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var account = shell.Navigation.DiscoveryAccounts.Single(a => a.Provider == providers[2]);
            var button = window.FindControl<Button>("DismissRadioButton")!;
            Assert.False(button.IsVisible);
            var song = providers[2].Song(1);
            var radio = session.PlayRadioAsync([song, providers[2].Song(2)],
                _ => Task.FromResult<IReadOnlyList<Track>>([]), account.Token);
            Task? next = null;
            try
            {
                await WaitUntilAsync(() => button.IsVisible);
                Assert.False(button.IsEffectivelyEnabled);
                Assert.False(button.Command!.CanExecute(null));
                Assert.Equal(shell.SharedContext.Text[LanguageManager.Keys.RadioDismissUnavailable], ToolTip.GetTip(button));
                await session.InsertQueueItemsAsync([new() { Track = song }], next: true);
                next = session.NextAsync();
                await WaitUntilAsync(() => !button.IsVisible);
                Assert.Equal(song.Id, session.Snapshot.CurrentTrack?.Id);
            }
            finally
            {
                await session.ClearQueueAsync();
                await ObserveAsync(radio);
                if (next is not null) await ObserveAsync(next);
            }
        }, preferred: "qqmusic");

    [Fact]
    public Task DismissalBelongsToOneRadioEntryAndCannotSkipAnInsertedCopy() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var account = Assert.Single(shell.Navigation.DiscoveryAccounts);
            var song = providers[0].Song(1);
            var radio = session.PlayRadioAsync([song, providers[0].Song(2)],
                _ => Task.FromResult<IReadOnlyList<Track>>([]), account.Token);
            Task? advance = null;
            try
            {
                await session.InsertQueueItemsAsync([new() { Track = song }], next: true);
                var shown = session.Snapshot;
                Assert.Equal(account.Token, shown.RadioAccount);
                advance = session.DismissRadioTrack(shown, default);
                Assert.NotNull(advance);
                Assert.Null(session.DismissRadioTrack(shown, default));
                Assert.Equal(song.Id, session.Snapshot.CurrentTrack?.Id);
                Assert.NotEqual(shown.CurrentQueueItemId, session.Snapshot.CurrentQueueItemId);
                Assert.False(session.Snapshot.RadioAccount.CanBeCanceled);
                Assert.Null(session.DismissRadioTrack(session.Snapshot, default));
            }
            finally
            {
                await session.ClearQueueAsync();
                await ObserveAsync(radio);
                if (advance is not null) await ObserveAsync(advance);
            }
        }, restored: true);

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (!condition()) await Task.Delay(15, timeout.Token);
    }

    // CI hosts may have no audio device. These tests exercise queue ownership without opening any media.
    private static async Task ObserveAsync(Task play)
    {
        try { await play.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (PlaybackResolutionException) { }
    }

    private async Task WithShell(Func<MainWindow, MainViewModel, DiscoveryProvider[], Task> test,
        bool restored = false, string? preferred = null, bool noProviders = false)
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await fixture.Session.Dispatch<bool>(async () =>
            {
                DiscoveryProvider[] providers = noProviders ? [] : [new("kugou"), new("netease"), new(preferred ?? "qqmusic")];
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths, providers);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                await host.Settings.LoadAsync();
                settings.Apply<AppearancePreferences>(value => value with { ReduceMotion = true, Theme = ThemePreference.Light });
                await host.Get<LibraryService>().EnsureCreatedAsync();
                await host.Get<PlaybackSessionService>().InitializeAsync();
                if (restored) providers[0].SignIn("42");
                if (preferred is not null)
                {
                    settings.Apply<LibraryPreferences>(p => p with { PreferredDiscoveryProviderId = preferred });
                    foreach (var provider in providers) provider.SignIn("42");
                }
                shell.SharedContext.IsInitialized = true;
                shell.SharedContext.RefreshLibrary();
                var window = new MainWindow { DataContext = shell };
                window.Show();
                try { await test(window, shell, providers); }
                finally { window.Close(); }
                return true;
            }, CancellationToken.None);
        }
        finally { HttpClient.DefaultProxy = proxy; }
    }

    private sealed class DiscoveryProvider(string id) : IDiscoveryProvider, IPlaylistProvider, IPlaybackProvider,
        IListeningHistoryProvider
    {
        public ConcurrentQueue<ListeningRecord> History { get; } = new();
        public string PlaybackProviderId => id + "-playback";

        public Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken cancellationToken)
        {
            History.Enqueue(record);
            return Task.CompletedTask;
        }

        public string Id => id;
        public ProviderDescriptor Descriptor => new(id, "Discovery tests");
        public AuthenticationState State { get; private set; } = new(false);
        public event Action? SessionExpired;
        public bool FailSongs { get; set; }
        public TaskCompletionSource<DiscoveryResult>? Pending { get; set; }
        public void SignIn(string userId) => State = new(true, "User", userId);
        public void Expire()
        {
            State = new(false);
            SessionExpired?.Invoke();
        }

        public Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken) =>
            FailSections ? throw new HttpRequestException() :
            Task.FromResult<IReadOnlyList<DiscoverySection>>(Id == "custom"
                ? [new(DiscoveryKind.Radio)]
                : [new(DiscoveryKind.Radio), new(DiscoveryKind.Daily), new(DiscoveryKind.Playlists),
                    new(DiscoveryKind.Charts), new(DiscoveryKind.NewSongs), new(DiscoveryKind.NewAlbums)]);

        public MusicIdScheme PrimaryIdScheme => new(Id, "track-id");
        public bool FailSections;
        public bool FailDaily;
        public int DailyCalls;
        public CancellationToken SongToken;
        public int RadioCalls;
        public int NewSongCalls;
        public int LastSongPage;
        public int PlaybackCalls;
        public bool Unavailable { get; set; }
        public TaskCompletionSource<DiscoveryResult>? RadioBatch { get; set; }
        public TaskCompletionSource Refilling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref PlaybackCalls);
            if (Unavailable) return null;
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        }

        public Track Song(int i) => new() { Id = new(Id, i.ToString()), Title = "午后漫游 " + i,
            Artists = [new ArtistRef { Name = "海盐乐队" }] };

        public Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken)
        {
            if (section.Kind == DiscoveryKind.Daily)
            {
                DailyCalls++;
                if (FailDaily) throw new HttpRequestException();
            }
            if (section.Kind == DiscoveryKind.Radio)
            {
                Interlocked.Increment(ref RadioCalls);
                if (RadioBatch is not null)
                {
                    Refilling.TrySetResult();
                    return RadioBatch.Task;
                }
            }
            if (section.Kind == DiscoveryKind.NewSongs)
            {
                NewSongCalls++;
                LastSongPage = section.Page;
                SongToken = cancellationToken;
                if (FailSongs) throw new HttpRequestException();
                if (Pending is not null) return Pending.Task;
            }
            return Task.FromResult(section.Kind switch
            {
                DiscoveryKind.Playlists or DiscoveryKind.Charts or DiscoveryKind.NewAlbums => new DiscoveryResult
                {
                    Playlists = Enumerable.Range(1, 8).Select(i =>
                        new RemotePlaylistSummary(i.ToString(), "日落时分的公路 " + i, 20)).ToArray()
                },
                _ => new DiscoveryResult { Tracks = Enumerable.Range(1, 9).Select(Song).ToArray() }
            });
        }

        public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken) =>
            Task.FromResult<RemotePlaylist?>(new RemotePlaylist { Id = playlistId, ProviderId = Id,
                Name = "List", Tracks = [Song(1)] });
        public IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
        public Task SignOutAsync(CancellationToken cancellationToken)
        {
            State = new(false);
            return Task.CompletedTask;
        }
    }
}
