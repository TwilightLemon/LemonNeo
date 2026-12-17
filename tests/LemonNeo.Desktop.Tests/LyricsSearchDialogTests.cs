using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Lyrics;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Views.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class LyricsSearchDialogTests(AvaloniaFixture fixture)
{
    [Fact]
    public async Task SwitchingPreviewCancelsOldDownloadAndOnlyAppliesTheVisibleResult()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await fixture.Session.Dispatch(async () =>
        {
            var source = new Source();
            var service = new LyricsService(source, new MetadataService(source, new TrackLookupService(source)));
            var owner = new Window();
            owner.Show();
            try
            {
                var dialog = new LyricsSearchDialog(service, Source.Track, null);
                var outcome = dialog.ShowDialog<LyricsChoice?>(owner);
                var query = dialog.FindControl<TextBox>("Query")!;
                var matches = dialog.FindControl<ListBox>("Matches")!;
                var apply = dialog.FindControl<Button>("ApplyButton")!;
                var preview = dialog.FindControl<TextBlock>("PreviewText")!;
                await source.Started.Task.WaitAsync(timeout.Token);
                Assert.Equal("Song Artist", query.Text);
                Assert.False(apply.IsEnabled);
                Assert.False(dialog.FindControl<Button>("AutomaticButton")!.IsVisible);
                Assert.Equal(0, source.SearchCount);
                Assert.Equal(2, matches.ItemCount);
                matches.SelectedIndex = 1;
                await source.Cancelled.Task.WaitAsync(timeout.Token);
                while (!apply.IsEnabled) await Task.Delay(10, timeout.Token);
                Assert.Equal("0:02.35    second", preview.Text);
                dialog.UpdateLayout();
                Assert.Contains(matches.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "zz");
                Assert.True(preview.Bounds.Width > 0);

                query.Text = "not found";
                dialog.FindControl<TabControl>("SourceTabs")!.SelectedIndex = 1;
                query.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                Assert.False(apply.IsEnabled);
                Assert.Empty(preview.Text!);
                Assert.Equal(0, matches.ItemCount);
                query.Text = "new";
                query.RaiseEvent(new KeyEventArgs { RoutedEvent = InputElement.KeyDownEvent, Key = Key.Enter });
                while (!apply.IsEnabled) await Task.Delay(10, timeout.Token);
                apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var choice = await outcome.WaitAsync(timeout.Token);
                Assert.Equal("new", choice?.Selection?.Lyrics?.Text);
                Assert.Equal("new", choice?.Selection?.ResolvedId?.Value);
                Assert.Equal(1, matches.ItemCount);
                Assert.Equal(["first", "second"], Source.Track.ExternalIds.Select(i => i.Value));
                return true;
            }
            finally { owner.Close(); }
        }, timeout.Token);
    }

    [Fact]
    public async Task FallbackShowsPreferredAndCurrentSeparatelyWithoutSearching()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await fixture.Session.Dispatch(async () =>
        {
            var source = new Source();
            var service = new LyricsService(source, new MetadataService(source, new TrackLookupService(source)));
            var owner = new Window();
            owner.Show();
            try
            {
                var saved = new LyricsLookupResult(new("saved", SourceId: new("ZZ", "second", "LYRICS-ID")),
                    "test", new Dictionary<string, string>());
                var track = Source.Track with { PreferredLyricsId = Source.Track.ExternalIds[0] };
                var dialog = new LyricsSearchDialog(service, track, saved);
                var outcome = dialog.ShowDialog<LyricsChoice?>(owner);
                var filter = dialog.FindControl<ComboBox>("SourceFilter")!;
                var matches = dialog.FindControl<ListBox>("Matches")!;
                var preview = dialog.FindControl<TextBlock>("PreviewText")!;
                while (matches.SelectedItem is null) await Task.Delay(10, timeout.Token);
                Assert.True(filter.IsVisible);
                Assert.Equal(3, filter.ItemCount);
                Assert.Equal(1, matches.SelectedIndex);
                var current = Assert.IsType<LyricsSearchRow>(matches.SelectedItem);
                Assert.True(current.IsCurrent);
                Assert.False(current.IsPreferred);
                Assert.True(Assert.IsType<LyricsSearchRow>(matches.Items[0]).IsPreferred);
                Assert.Equal("saved", preview.Text);
                Assert.False(source.Started.Task.IsCompleted);
                filter.SelectedIndex = 1;
                await source.Started.Task.WaitAsync(timeout.Token);
                Assert.Equal(1, matches.ItemCount);
                filter.SelectedIndex = 2;
                await source.Cancelled.Task.WaitAsync(timeout.Token);
                Assert.Equal("saved", preview.Text);
                Assert.Equal(0, source.SearchCount);
                var reset = dialog.FindControl<Button>("AutomaticButton")!;
                Assert.True(reset.IsVisible);
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(Assert.IsType<LyricsChoice>(await outcome.WaitAsync(timeout.Token)).Selection);
                return true;
            }
            finally { owner.Close(); }
        }, timeout.Token);
    }

    [Fact]
    public async Task EmptyTrackWaitsForExplicitSearchAndCancelsPreviewWhenReturningToMatchedSources()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await fixture.Session.Dispatch(async () =>
        {
            var source = new Source();
            var service = new LyricsService(source, new MetadataService(source, new TrackLookupService(source)));
            var owner = new Window();
            owner.Show();
            try
            {
                var track = Source.Track with { ExternalIds = [] };
                var dialog = new LyricsSearchDialog(service, track, null, linked: true);
                var outcome = dialog.ShowDialog<LyricsChoice?>(owner);
                var tabs = dialog.FindControl<TabControl>("SourceTabs")!;
                var matches = dialog.FindControl<ListBox>("Matches")!;
                var apply = dialog.FindControl<Button>("ApplyButton")!;
                Assert.Equal(0, matches.ItemCount);
                Assert.False(apply.IsEnabled);
                Assert.Equal(0, source.SearchCount);
                tabs.SelectedIndex = 1;
                await source.Started.Task.WaitAsync(timeout.Token);
                Assert.Equal(2, source.SearchCount);
                Assert.Equal(2, matches.ItemCount);
                tabs.SelectedIndex = 0;
                await source.Cancelled.Task.WaitAsync(timeout.Token);
                Assert.Equal(0, matches.ItemCount);
                Assert.False(apply.IsEnabled);
                dialog.Close();
                Assert.Null(await outcome.WaitAsync(timeout.Token));
                Assert.Empty(track.ExternalIds);
                return true;
            }
            finally { owner.Close(); }
        }, timeout.Token);
    }

    private sealed class Source : IProviderRegistry, IMusicProvider, ISearchProvider, ICatalogProvider, ILyricsProvider
    {
        public static Track Track { get; } = new()
        {
            ExternalIds = [new("test", "first", "lyrics-id"), new("zz", "second", "lyrics-id")],
            Id = new("local", "song"), Title = "Song", Artists = [new() { Name = "Artist" }]
        };

        public string Id => "test";
        public ProviderDescriptor Descriptor => new("Test", "");
        public IReadOnlyCollection<IMusicProvider> Providers => [this];
        public IMusicProvider? Get(string providerId) => providerId == Id ? this : null;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SearchCount { get; private set; }

        public IReadOnlyCollection<string> SearchNamespaces => [Id, "zz"];
        public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes => [new(Id, "lyrics-id"), new("zz", "lyrics-id")];

        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken token = default)
        {
            SearchCount++;
            var ns = request.SourceNamespace!;
            string? hit = request.Keyword switch
            {
                "not found" => null,
                "new" => ns == Id ? "new" : "second",
                _ => ns == Id ? "first" : "second"
            };
            return Task.FromResult(new SearchResult(Id, hit is null ? [] :
                [Track with { Id = new(ns, hit), ExternalIds = [new(ns, hit, "lyrics-id")] }]));
        }

        public async Task<LemonNeo.Core.Lyrics.Lyrics?> GetLyricsAsync(ExternalMusicId id, CancellationToken token = default)
        {
            var text = id.Value;
            if (text == "first")
            {
                Started.TrySetResult();
                using var registration = token.Register(() => Cancelled.TrySetResult());
                await Task.Delay(Timeout.Infinite, token);
            }
            return new(text, IsSynchronized: true, Lines: [new(text, 2350)], SourceId: id);
        }

        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
