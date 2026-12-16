using Avalonia.Controls;
using Avalonia.Headless;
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
public sealed class LyricsSearchDialogTests
{
    [Fact]
    public async Task SwitchingPreviewCancelsOldDownloadAndOnlyAppliesTheVisibleResult()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch(async () =>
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
                Assert.Equal(2, matches.ItemCount);
                matches.SelectedIndex = 1;
                await source.Cancelled.Task.WaitAsync(timeout.Token);
                while (!apply.IsEnabled) await Task.Delay(10, timeout.Token);
                Assert.Equal("0:02.35    second", preview.Text);
                dialog.UpdateLayout();
                Assert.Contains(matches.GetVisualDescendants().OfType<TextBlock>(), t => t.Text == "Song");
                Assert.True(preview.Bounds.Width > 0);

                query.Text = "not found";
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
                return true;
            }
            finally { owner.Close(); }
        }, timeout.Token);
    }

    [Fact]
    public async Task SavedEditionIsVisibleAndSourceFilterDoesNotRepeatSearch()
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        await session.Dispatch(async () =>
        {
            var source = new Source();
            var service = new LyricsService(source, new MetadataService(source, new TrackLookupService(source)));
            var owner = new Window();
            owner.Show();
            try
            {
                var saved = new LyricsLookupResult(new("saved", SourceId: new("OTHER", "second", "LYRICS-ID")),
                    "test", new Dictionary<string, string>()) { IsManual = true };
                var dialog = new LyricsSearchDialog(service, Source.Track, saved);
                var outcome = dialog.ShowDialog<LyricsChoice?>(owner);
                var filter = dialog.FindControl<ComboBox>("SourceFilter")!;
                var matches = dialog.FindControl<ListBox>("Matches")!;
                var preview = dialog.FindControl<TextBlock>("PreviewText")!;
                while (matches.SelectedItem is null) await Task.Delay(10, timeout.Token);
                Assert.True(filter.IsVisible);
                Assert.Equal(3, filter.ItemCount);
                Assert.Equal(1, matches.SelectedIndex);
                Assert.True(Assert.IsType<LyricsSearchRow>(matches.SelectedItem).IsCurrent);
                Assert.Equal("saved", preview.Text);
                Assert.False(source.Started.Task.IsCompleted);
                filter.SelectedIndex = 1;
                await source.Started.Task.WaitAsync(timeout.Token);
                Assert.Equal(1, matches.ItemCount);
                filter.SelectedIndex = 2;
                await source.Cancelled.Task.WaitAsync(timeout.Token);
                Assert.Equal("saved", preview.Text);
                Assert.Equal(1, source.SearchCount);
                var reset = dialog.FindControl<Button>("AutomaticButton")!;
                Assert.True(reset.IsVisible);
                reset.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Null(Assert.IsType<LyricsChoice>(await outcome.WaitAsync(timeout.Token)).Selection);
                return true;
            }
            finally { owner.Close(); }
        }, timeout.Token);
    }

    private sealed class Source : IProviderRegistry, IMusicProvider, ILyricsSearchProvider
    {
        public static Track Track { get; } = new()
        {
            Id = new("local", "song"), Title = "Song", Artists = [new() { Name = "Artist" }]
        };

        public string Id => "test";
        public ProviderDescriptor Descriptor => new("Test", "");
        public IReadOnlyCollection<IMusicProvider> Providers => [this];
        public IMusicProvider? Get(string providerId) => providerId == Id ? this : null;
        public TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public int SearchCount { get; private set; }

        public Task<IReadOnlyList<LyricsSearchHit>> SearchLyricsAsync(string keyword, TimeSpan? duration,
            CancellationToken cancellationToken = default)
        {
            SearchCount++;
            return Task.FromResult<IReadOnlyList<LyricsSearchHit>>(keyword switch
            {
                "not found" => [],
                "new" => [Hit("new")],
                _ => [Hit("first"), Hit("second")]
            });
        }

        private LyricsSearchHit Hit(string text) => new(Track, new(text == "second" ? "other" : Id, text, "lyrics-id"), async token =>
        {
            if (text == "first")
            {
                Started.TrySetResult();
                using var registration = token.Register(() => Cancelled.TrySetResult());
                await Task.Delay(Timeout.Infinite, token);
            }
            return new(text, IsSynchronized: true, Lines: [new(text, 2350)]);
        });
    }
}
