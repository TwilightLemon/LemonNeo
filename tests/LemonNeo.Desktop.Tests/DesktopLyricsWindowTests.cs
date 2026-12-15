using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.Controls.Lyrics;
using LemonNeo.Desktop.ViewModels.Lyrics;
using LemonNeo.Desktop.Views.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class DesktopLyricsWindowTests
{
    [Fact]
    public void MissingToolbarSizeDefaultsToTwentyAndSavedValuesAreBounded()
    {
        var legacy = System.Text.Json.JsonSerializer.Deserialize<DesktopLyricsPreferences>("{}")!;
        Assert.Equal(20, legacy.ToolbarSize);
        Assert.Equal(20, DesktopLyricsPreferences.NormalizeToolbarSize(double.NaN));
        Assert.Equal(16, DesktopLyricsPreferences.NormalizeToolbarSize(2));
        Assert.Equal(40, DesktopLyricsPreferences.NormalizeToolbarSize(75));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ToolbarResizesInPlaceWithoutChangingTheLyricFontSetting(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            var toolbar = window.FindControl<Border>("Toolbar")!;
            var buttons = toolbar.GetVisualDescendants().OfType<Button>().Where(b => b.Classes.Contains("icon")).ToList();
            Assert.Equal(8, buttons.Count);
            var initialFont = lyrics.FontSize;
            foreach (var size in new[] { 20, 16, 40, 24 })
            {
                if (size != 20) window.ApplyToolbarSize(size);
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                Layout(window);
                Assert.All(buttons, button => Assert.Equal(new Size(size, size), button.Bounds.Size));
                Assert.Equal(size + 6, vertical ? toolbar.Bounds.Width : toolbar.Bounds.Height);
                Assert.Equal(initialFont, lyrics.FontSize);
                var timing = window.FindControl<LayoutTransformControl>("ToolbarTiming")!;
                var actions = window.FindControl<StackPanel>("ToolbarActions")!;
                Assert.True(vertical ? timing.Bounds.Bottom <= actions.Bounds.Top : timing.Bounds.Right <= actions.Bounds.Left);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task HoverShowsTimingNextToPlaybackAndClicksUpdatePausedLyrics(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            var toolbar = window.FindControl<Border>("Toolbar")!;
            var controls = toolbar.GetVisualDescendants().OfType<LyricsTimingControls>().Single();
            var playback = window.FindControl<StackPanel>("ToolbarButtons")!;
            var actions = window.FindControl<StackPanel>("ToolbarActions")!;
            controls.DataContext = new LyricsTimingViewModel(() => TimeSpan.FromSeconds(1), () =>
            {
                var timing = Assert.IsType<LyricsTimingViewModel>(controls.DataContext);
                lyrics.Timing = timing.Mapping;
            });
            window.UpdateLayout();

            Point Center(Control button) => button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), window)!.Value;
            double AlongToolbar(Control button) => vertical ? Center(button).Y : Center(button).X;
            var center = (vertical ? window.Bounds.Height : window.Bounds.Width) / 2;
            Assert.True(AlongToolbar(playback) < center);
            Assert.True(AlongToolbar(controls) > center);
            Assert.True(AlongToolbar(controls) + controls.Bounds.Width / 2 <= AlongToolbar(actions) -
                (vertical ? actions.Bounds.Height : actions.Bounds.Width) / 2);

            window.MouseMove(new Point(1, 1));
            Assert.False(toolbar.IsHitTestVisible);
            window.MouseMove(Center(lyrics));
            Assert.True(toolbar.IsHitTestVisible);
            Assert.Equal(1, toolbar.Opacity);
            var background = window.FindControl<Border>("HoverCard")!.Background;
            Assert.Equal(0x60, Assert.IsAssignableFrom<ISolidColorBrush>(background).Color.A);

            void Click(Button button)
            {
                var point = Center(button);
                window.MouseMove(point);
                window.MouseDown(point, MouseButton.Left);
                window.MouseUp(point, MouseButton.Left);
            }

            // Exercise the visible order, including the rotated vertical toolbar.
            var buttons = controls.GetVisualDescendants().OfType<Button>().OrderBy(AlongToolbar).ToArray();
            Assert.Equal(3, buttons.Length);
            var label = buttons[1].GetVisualDescendants().OfType<TextBlock>().Single();
            var initial = label.Text;
            Assert.Equal(1, lyrics.CurrentIndex);
            Click(buttons[2]);
            Assert.Equal(2, lyrics.CurrentIndex);
            Assert.StartsWith("+", label.Text);
            Click(buttons[0]);
            Assert.Equal(initial, label.Text);
            Assert.Equal(1, lyrics.CurrentIndex);
            Click(buttons[0]);
            Assert.Equal(0, lyrics.CurrentIndex);
            Assert.StartsWith("−", label.Text);
            Click(buttons[1]);
            Assert.Equal(initial, label.Text);
            Assert.Equal(1, lyrics.CurrentIndex);
            window.MouseMove(new Point(1, 1));
            Assert.Equal(0, toolbar.Opacity);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CorrectionDuringAChangeOfLineShowsTheTargetWordImmediately(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            lyrics.Document = new("", Lines: [
                new("Before", 0), new("Now", 1200), new("AB", Words: [new("A", 1700, 1800), new("B", 1800, 2400)])
            ]);
            Layout(window);
            lyrics.ReduceMotion = false;
            lyrics.PositionMilliseconds = 1400;
            Assert.Equal(1, lyrics.CurrentIndex);
            lyrics.Timing = new LyricTiming(-500);
            Assert.Equal(2, lyrics.CurrentIndex);
            var wordLine = lyrics.GetVisualDescendants().OfType<LyricText>().Single(text => text.Text == "AB");
            Assert.True(wordLine.IsHighlighted);
            Assert.Equal(1900, wordLine.PositionMilliseconds);
            Assert.Equal(1900, Assert.IsType<LyricLineViewport>(wordLine.Parent).PositionMilliseconds);

            lyrics.Timing = new LyricTiming();
            Assert.Equal(1, lyrics.CurrentIndex);
            var line = lyrics.GetVisualDescendants().OfType<LyricText>().Single(text => text.Text == "Now");
            Assert.Equal(.4, line.LineProgress);
            lyrics.PositionMilliseconds = 1450;
            Assert.Equal(.5, line.LineProgress);
            lyrics.PositionMilliseconds = 1750;
            Assert.Equal(2, lyrics.CurrentIndex);
            Assert.Equal(1750, wordLine.PositionMilliseconds);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ResizingScalesBothLinesAndKeepsTranslationInsideTheWindow(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            double EffectiveSize() => lyrics.FontSize * lyrics.TransformToVisual(window)!.Value.M11;
            lyrics.Document = new("", Lines: [new("One", 0, Romanization: "one"), new("Two", 2000, Romanization: "two")],
                Translation: "First\nSecond");
            Layout(window);
            var small = EffectiveSize();
            Assert.True(small >= 15.9, $"Minimum size was {small}.");
            window.Width = vertical ? 420 : 900;
            window.Height = vertical ? 900 : 420;
            Layout(window);
            Assert.True(EffectiveSize() > small);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Layout(window);
            Assert.InRange(EffectiveSize(), 15.9, small + 0.1);
            var viewports = lyrics.GetVisualDescendants().OfType<LyricLineViewport>().Where(v => v.IsEffectivelyVisible).ToList();
            Assert.Equal(6, viewports.Count);
            var toolbar = window.FindControl<Border>("Toolbar")!;
            var toolbarEnd = toolbar.TranslatePoint(new Point(toolbar.Bounds.Width, toolbar.Bounds.Height), window)!.Value;
            foreach (var viewport in viewports)
            {
                var start = viewport.TranslatePoint(default, window)!.Value;
                var end = viewport.TranslatePoint(new Point(viewport.Bounds.Width, viewport.Bounds.Height), window)!.Value;
                Assert.True(start.X >= (vertical ? toolbarEnd.X : 22) - 1 && start.Y >= (vertical ? 12 : toolbarEnd.Y) - 1);
                Assert.True(end.X <= window.Bounds.Width - 21 && end.Y <= window.Bounds.Height - 19);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LongLyricsScrollAtTheMinimumSizeWhenExtraRowsAppear(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            lyrics.VisibleLineCount = 1;
            lyrics.FontSize = 48;
            Layout(window);
            window.Width = window.MinWidth;
            window.Height = window.MinHeight;
            Layout(window);
            var longLine = new string('歌', 120);
            lyrics.VisibleLineCount = 2;
            lyrics.Document = new("", Lines: [new(longLine, 0, 2000, Romanization: "one"), new("Two", 2000, Romanization: "two")],
                Translation: "First\nSecond");
            Layout(window);

            var size = lyrics.FontSize * lyrics.TransformToVisual(window)!.Value.M11;
            Assert.InRange(size, 15.9, 16.1);
            var line = lyrics.GetVisualDescendants().OfType<LyricLineViewport>()
                .Single(v => v.Child is TextBlock text && text.Text == longLine);
            Assert.True((vertical ? line.VerticalOffset : line.HorizontalOffset) > 0);
            Assert.True(window.Bounds.Height >= window.MinHeight && window.Bounds.Width >= window.MinWidth);
        });

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private static async Task WithWindow(bool vertical, Action<DesktopLyricsWindow, LyricsPresenter> verify)
    {
        await using var session = HeadlessUnitTestSession.StartNew(typeof(App));
        await session.Dispatch(() =>
        {
            var window = new DesktopLyricsWindow();
            window.ApplyDisplayMode(vertical, false);
            window.Width = vertical ? 240 : 480;
            window.Height = vertical ? 480 : 240;
            window.FindControl<LayoutTransformControl>("ToolbarTiming")!.IsVisible = true;
            var lyrics = window.FindControl<LyricsPresenter>("DesktopLyricsTimeline")!;
            lyrics.ReduceMotion = true;
            lyrics.IsVertical = vertical;
            lyrics.VisibleLineCount = 2;
            lyrics.FontSize = 28;
            lyrics.IsStopped = false;
            lyrics.PositionMilliseconds = 1000;
            lyrics.Document = new("", Lines: [new("One", 500), new("Two", 1000), new("Three", 1500)]);
            window.Show();
            try { verify(window, lyrics); }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
