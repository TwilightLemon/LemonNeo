using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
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
using LemonNeo.Desktop.Views.Shell;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class DiscoveryTests
{
    [Fact]
    public Task PlatformsAreIndependentAndExpiryPurgesHistory() => WithShell(async (window, shell, providers) =>
    {
        var nav = shell.Navigation;
        Assert.Empty(nav.DiscoveryAccounts);
        foreach (var provider in providers)
        {
            provider.SignIn("42");
            shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
        }
        Assert.Equal(3, nav.DiscoveryAccounts.Count);
        Assert.Equal(3, nav.DiscoveryAccounts.Select(a => a.Accent.Color).Distinct().Count());
        var library = window.FindControl<Button>("LibraryNavigationButton")!;
        var platforms = window.FindControl<ItemsControl>("DiscoveryPlatforms")!;
        Assert.False(platforms.IsVisible);
        Assert.Same(nav.OpenLibraryCommand, library.Command);
        await nav.OpenLibraryCommand.ExecuteAsync(null);
        window.UpdateLayout();
        Assert.True(platforms.IsEffectivelyVisible);
        var items = platforms.GetVisualDescendants().OfType<Button>().ToArray();
        Assert.Equal(3, items.Length);
        foreach (var account in nav.DiscoveryAccounts)
        {
            var entry = Assert.Single(items, button => button.DataContext == account);
            Assert.Same(account.OpenCommand, entry.Command);
            await account.OpenCommand.ExecuteAsync(null);
            window.UpdateLayout();
            var page = Assert.IsType<DiscoveryViewModel>(nav.Current);
            Assert.Same(account, page.Account);
            Assert.True(account.IsSelected);
            Assert.True(platforms.IsEffectivelyVisible);
            Assert.Same(account, Assert.Single(nav.DiscoveryAccounts, item => item.IsSelected));
            Assert.Contains("selected", entry.Classes);
            Assert.All(page.Sections, section =>
            {
                Assert.True(section.HasCards);
                Assert.False(section.HasFailed);
            });
            Assert.Contains(nav.Host.GetVisualDescendants().OfType<TextBlock>(),
                t => t.IsEffectivelyVisible && t.Text == account.Name);
            if (account.Provider.Id == "qqmusic")
                shell.SharedContext.Appearance.Colors.ApplyPreferences(new AppearancePreferences { Theme = ThemePreference.Dark }, false);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            window.UpdateLayout();
            var features = nav.Host.GetVisualDescendants().OfType<Button>()
                .Where(button => button.IsEffectivelyVisible && button.Classes.Contains("feature")).ToArray();
            Assert.Equal(account.Provider.Id switch { "kugou" => 5, "qqmusic" => 4, _ => 2 }, features.Length);
            Assert.All(features, button =>
            {
                Assert.True(button.Bounds.Width > 0);
                var position = button.TranslatePoint(default, nav.Host)!.Value;
                Assert.InRange(position.X, 0, nav.Host.Bounds.Width - button.Bounds.Width);
            });
            window.Width = 1180;
            window.Height = 790;
        }
        var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
        Assert.Empty(home.Playlists!.Featured.Intersect(home.Playlists.PreviewCovers));
        await home.Playlists.Cards[0].OpenCommand.ExecuteAsync(null);
        var detail = Assert.IsType<CatalogDetailViewModel>(nav.Current);
        Assert.Single(detail.Tracks);
        await nav.GoBackAsync();
        Assert.Same(home, nav.Current);
        await home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs).OpenCommand.ExecuteAsync(null);
        var tracks = Assert.IsType<DiscoveryDetailViewModel>(nav.Current);
        Assert.Equal(9, tracks.Tracks.Count);
        await home.Account.OpenCommand.ExecuteAsync(null);
        Assert.Same(home, nav.Current);
        await nav.GoBackAsync();
        Assert.Same(tracks, nav.Current);
        providers[2].Expire();
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        Assert.True(nav.IsLibrary);
        Assert.True(nav.ShowLoginReminder);
        Assert.Equal(2, nav.DiscoveryAccounts.Count);
        Assert.True(home.Account.Token.IsCancellationRequested);
        await nav.GoBackAsync();
        Assert.Same(providers[1], Assert.IsType<DiscoveryViewModel>(nav.Current).Account.Provider);
        await nav.GoForwardAsync();
        await nav.SignInAgainCommand.ExecuteAsync(null);
        Assert.Equal(providers[2].Id, Assert.IsType<AccountsViewModel>(nav.Current).SelectedService?.Id);
    });

    [Fact]
    public Task LibraryClickTogglesRestoredPlatformsWithoutCreatingHistory() =>
        WithShell(async (window, shell, providers) =>
        {
            var nav = shell.Navigation;
            var platforms = window.FindControl<ItemsControl>("DiscoveryPlatforms")!;
            Assert.False(platforms.IsVisible);
            await nav.OpenLibraryCommand.ExecuteAsync(null);
            Assert.True(platforms.IsVisible);
            await nav.OpenLibraryCommand.ExecuteAsync(null);
            Assert.False(platforms.IsVisible);
            Assert.False(nav.CanGoBack);
            await nav.OpenLibraryCommand.ExecuteAsync(null);
            await Assert.Single(nav.DiscoveryAccounts).OpenCommand.ExecuteAsync(null);
            await nav.NavigateAsync(DesktopRoutes.Search);
            Assert.False(platforms.IsVisible);
            await nav.NavigateAsync(DesktopRoutes.Library);
            Assert.False(platforms.IsVisible);
            await nav.OpenLibraryCommand.ExecuteAsync(null);
            Assert.True(platforms.IsVisible);
            await providers[0].SignOutAsync(default);
            shell.SharedContext.NotifyAuthenticationChanged(providers[0].Id);
            Assert.False(platforms.IsVisible);
            providers[0].SignIn("43");
            shell.SharedContext.NotifyAuthenticationChanged(providers[0].Id);
            Assert.False(platforms.IsVisible);
        }, restored: true);

    [Fact]
    public Task ChartsUseFullCoversAndKeepSmallSongThumbnails() => WithShell(async (window, shell, providers) =>
    {
        var nav = shell.Navigation;
        await nav.OpenLibraryCommand.ExecuteAsync(null);
        foreach (var provider in providers)
        {
            if (!provider.State.IsAuthenticated)
            {
                provider.SignIn("42");
                shell.SharedContext.NotifyAuthenticationChanged(provider.Id);
            }
            await nav.DiscoveryAccounts.Single(item => item.Provider == provider).OpenCommand.ExecuteAsync(null);
            window.UpdateLayout();
            var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
            var artwork = nav.Host.GetVisualDescendants().OfType<Artwork>().Where(a => a.IsEffectivelyVisible).ToArray();
            Assert.Contains(artwork, a => a.Width == 48 && a.DecodeWidth == 128);
            Assert.Contains(artwork, a => a.DecodeWidth >= 400);
            await home.Sections.Single(s => s.Section.Kind == DiscoveryKind.Charts).OpenCommand.ExecuteAsync(null);
            window.UpdateLayout();
            var covers = nav.Host.GetVisualDescendants().OfType<Artwork>().Where(a => a.IsEffectivelyVisible).ToArray();
            Assert.NotEmpty(covers);
            Assert.All(covers, cover => Assert.True(cover.DecodeWidth >= 400));
        }
    }, restored: true);

    [Fact]
    public Task OpeningPendingSectionReusesRequestAndShowsFullList() =>
        WithShell(async (_, shell, providers) =>
        {
            var nav = shell.Navigation;
            var provider = providers[0];
            var pending = provider.Pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
            await Assert.Single(nav.DiscoveryAccounts).OpenCommand.ExecuteAsync(null);
            var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
            var songs = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs);
            var open = songs.OpenCommand.ExecuteAsync(null);
            pending.SetResult(new DiscoveryResult { Tracks = Enumerable.Range(1, 23).Select(provider.Song).ToArray() });
            await open;
            Assert.Equal(1, provider.NewSongCalls);
            Assert.Equal(9, songs.PreviewTracks.Count);
            Assert.Equal(23, Assert.IsType<DiscoveryDetailViewModel>(nav.Current).Tracks.Count);
        }, restored: true);

    [Fact]
    public Task CancelledRefreshRetainsPreviousRecommendations() => WithShell(async (_, shell, providers) =>
    {
        var nav = shell.Navigation;
        await Assert.Single(nav.DiscoveryAccounts).OpenCommand.ExecuteAsync(null);
        var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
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
        await account.OpenCommand.ExecuteAsync(null);
        var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
        var songs = home.Sections.Single(s => s.Section.Kind == DiscoveryKind.NewSongs);
        Assert.True(songs.HasFailed);
        Assert.True(home.Playlists!.HasCards);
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
        Assert.False(nav.ShowLoginReminder);
    });

    [Fact]
    public Task ExpiryInPlaylistDetailDoesNotLeaveDuplicateLibraryOrStaleForwardEntry() =>
        WithShell(async (_, shell, providers) =>
        {
            var nav = shell.Navigation;
            await Assert.Single(nav.DiscoveryAccounts).OpenCommand.ExecuteAsync(null);
            var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
            await home.Playlists!.Cards[0].OpenCommand.ExecuteAsync(null);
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
            await current.OpenCommand.ExecuteAsync(null);
            var page = Assert.IsType<DiscoveryViewModel>(nav.Current);
            Assert.True(page.IsBusy);
            Assert.True(page.Playlists!.HasCards);
            providers[1].SignIn("70");
            shell.SharedContext.NotifyAuthenticationChanged(providers[1].Id);
            await providers[1].SignOutAsync(default);
            shell.SharedContext.NotifyAuthenticationChanged(providers[1].Id);
            Assert.Same(current, Assert.Single(nav.DiscoveryAccounts));
            Assert.Same(page, nav.Current);
            Assert.False(nav.ShowLoginReminder);
            providers[0].Pending!.SetResult(new DiscoveryResult
            {
                Tracks = [new Track { Id = new("kugou", "42"), Title = "Late song" }]
            });
            await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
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
            await Assert.Single(nav.DiscoveryAccounts).OpenCommand.ExecuteAsync(null);
            var home = Assert.IsType<DiscoveryViewModel>(nav.Current);
            var shelf = home.Sections.Single(s => s.IsRadio);
            var refill = new TaskCompletionSource<DiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            provider.RadioBatch = refill;
            var mode = session.Snapshot.Mode;
            var opening = shelf.OpenCommand.ExecuteAsync(null);
            try
            {
                Assert.Same(home, nav.Current);
                Assert.True(session.Snapshot.IsRadio);
                Assert.Same(shelf.OpenCommand, shelf.PlayAllCommand);
                Assert.Equal("1", session.Snapshot.CurrentTrack?.Id.RemoteId);
                Assert.Equal(1, provider.RadioCalls);
                await nav.NavigateAsync(DesktopRoutes.Library);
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
    public Task RadioBoundsSkippedSongsAndStopsOnServiceFailure() =>
        WithShell(async (_, shell, providers) =>
        {
            var session = shell.SharedContext.Host.Get<PlaybackSessionService>();
            var provider = providers[0];
            var songs = Enumerable.Range(1, 12).Select(provider.Song).ToArray();
            provider.Failure = PlaybackIssue.Membership;
            await session.PlayRadioAsync(songs, _ => Task.FromResult<IReadOnlyList<Track>>([]), default);
            Assert.Equal(6, provider.PlaybackCalls);
            Assert.Equal("6", session.Snapshot.CurrentTrack?.Id.RemoteId);
            Assert.Equal(PlaybackIssue.Membership, session.Snapshot.Issue);

            provider.Failure = PlaybackIssue.SourceError;
            await session.NextAsync();
            Assert.Equal(7, provider.PlaybackCalls);
            Assert.Equal(PlaybackIssue.SourceError, session.Snapshot.Issue);

            // An explicit selection never skips ahead, even inside a radio queue.
            provider.Failure = PlaybackIssue.Purchase;
            await Assert.ThrowsAsync<PlaybackSourceUnavailableException>(() => session.PreviousAsync());
            Assert.Equal("6", session.Snapshot.CurrentTrack?.Id.RemoteId);
            Assert.Equal(8, provider.PlaybackCalls);
            Assert.Equal(PlaybackIssue.Purchase, session.Snapshot.Issue);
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
            var feedback = Assert.Single(nav.DiscoveryAccounts).Feedback!;
            Assert.False(feedback.Listening);
            await nav.OpenAccountAsync(source.Id);
            window.UpdateLayout();
            Assert.Same(feedback, Assert.IsType<AccountsViewModel>(nav.Current).Feedback);
            var toggles = window.GetVisualDescendants().OfType<ToggleSwitch>()
                .Where(toggle => toggle.DataContext == feedback && toggle.IsEffectivelyVisible).ToArray();
            Assert.Single(toggles).IsChecked = true;
            Assert.True(feedback.Listening);
            Assert.DoesNotContain(window.GetVisualDescendants().OfType<Button>(),
                button => button.Name is "PlatformFavoriteButton" or "RefreshFavoritesButton");

            var context = shell.SharedContext;
            providers[1].SignIn("42");
            context.NotifyAuthenticationChanged(providers[1].Id);
            var other = nav.DiscoveryAccounts.Single(a => a.Provider == providers[1]).Feedback!;
            Assert.False(other.Listening);
            source.SignIn("43");
            context.NotifyAuthenticationChanged(source.Id);
            Assert.False(nav.DiscoveryAccounts.Single(a => a.Provider == source).Feedback!.Listening);
            source.SignIn("42");
            context.NotifyAuthenticationChanged(source.Id);
            Assert.True(nav.DiscoveryAccounts.Single(a => a.Provider == source).Feedback!.Listening);
        }, restored: true);

    [Fact]
    public Task ReportingRequiresTheActualSourceAndLogin() =>
        WithShell(async (_, shell, providers) =>
        {
            var source = providers[0];
            var feedback = Assert.Single(shell.Navigation.DiscoveryAccounts).Feedback!;
            var record = new ListeningRecord(new([new(source.Id, "1", "song-id")]), TimeSpan.FromSeconds(3), null, false);
            var segment = new ListeningSegment(source.PlaybackProviderId, Environment.TickCount64, record);
            feedback.Report(segment);
            feedback.Listening = true;
            feedback.Report(segment with { StartedAt = 0 });
            feedback.Report(segment with { ProviderId = providers[1].PlaybackProviderId });
            feedback.Report(segment with { StartedAt = Environment.TickCount64 });
            await WaitUntilAsync(() => !source.History.IsEmpty);
            Assert.Equal(record, Assert.Single(source.History));
            Assert.Empty(providers[1].History);
        }, restored: true);

    [Fact]
    public Task ChangingAccountsCancelsOldWorkEvenForTheSameUserAndNoEarlierListeningLeaks() =>
        WithShell(async (_, shell, providers) =>
        {
            var source = providers[0];
            var context = shell.SharedContext;
            var old = Assert.Single(shell.Navigation.DiscoveryAccounts).Feedback!;
            old.Listening = true;
            source.SignIn("42");
            context.NotifyAuthenticationChanged(source.Id);
            var current = Assert.Single(shell.Navigation.DiscoveryAccounts).Feedback!;
            Assert.NotSame(old, current);
            await old.PendingAsync();
            var record = new ListeningRecord(new([new(source.Id, "2", "song-id")]), TimeSpan.FromSeconds(5), null, false);
            current.Report(new ListeningSegment(source.PlaybackProviderId, 0, record));
            old.Report(new ListeningSegment(source.PlaybackProviderId, Environment.TickCount64, record));
            Assert.Empty(source.History);
            Assert.True(current.Listening);
        }, restored: true);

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

    private static async Task WithShell(Func<MainWindow, MainViewModel, DiscoveryProvider[], Task> test, bool restored = false)
    {
        using var paths = new TestPaths();
        var proxy = HttpClient.DefaultProxy;
        try
        {
            await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
            await session.Dispatch<bool>(async () =>
            {
                DiscoveryProvider[] providers = [new("kugou"), new("netease"), new("qqmusic")];
                await using var host = new DesktopHost(paths, paths.MusicLibraryDirectory, paths.CacheDirectory, paths, providers);
                var settings = host.Settings.ForPackage(PackageNames.Desktop);
                DesktopPreferences.Register(settings);
                using var text = new LocalizationService(settings);
                using var appearance = new AppearanceService(App.Current!, settings);
                await using var shell = new MainViewModel(host, text, appearance, host.Get<ArtworkService>());
                await host.Settings.LoadAsync();
                settings.Apply<AppearancePreferences>(value => value with { ReduceMotion = true, Theme = ThemePreference.Light });
                text.Apply(LanguagePreference.Chinese);
                await host.Get<LibraryService>().EnsureCreatedAsync();
                await host.Get<PlaybackSessionService>().InitializeAsync();
                if (restored) providers[0].SignIn("42");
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
            Task.FromResult<IReadOnlyList<DiscoverySection>>(Id == "qqmusic"
                ? [new(DiscoveryKind.PersonalMix), new(DiscoveryKind.Playlists), new(DiscoveryKind.NewSongs),
                    new(DiscoveryKind.Charts), new(DiscoveryKind.NewAlbums)]
                : [new(DiscoveryKind.Daily), new(DiscoveryKind.Radio), new(DiscoveryKind.Playlists),
                    new(DiscoveryKind.Charts), new(DiscoveryKind.NewSongs), new(DiscoveryKind.NewAlbums)]);

        public MusicIdScheme PrimaryIdScheme => new(Id, "track-id");
        public int RadioCalls;
        public int NewSongCalls;
        public int PlaybackCalls;
        public PlaybackIssue? Failure { get; set; }
        public TaskCompletionSource<DiscoveryResult>? RadioBatch { get; set; }
        public TaskCompletionSource Refilling { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public async Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref PlaybackCalls);
            if (Failure is { } issue) throw new PlaybackSourceUnavailableException("Unavailable") { Issue = issue };
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return null;
        }

        public Track Song(int i) => new() { Id = new(Id, i.ToString()), Title = "午后漫游 " + i,
            Artists = [new ArtistRef { Name = "海盐乐队" }] };

        public Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken)
        {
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
