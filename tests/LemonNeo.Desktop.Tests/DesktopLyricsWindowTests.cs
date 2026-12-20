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
public sealed class DesktopLyricsWindowTests(AvaloniaFixture fixture)
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LockBarCanUnlockOrCloseWithoutEnablingTheLyricsSurface(bool vertical) =>
        WithWindow(vertical, (window, _) =>
        {
            window.Position = new PixelPoint(300, 250);
            var card = window.FindControl<Border>("HoverCard")!;
            var changes = 0;
            void Hover(bool inside)
            {
                window.MouseMove(inside ? new Point(35, 35) : new Point(-15, -15));
                window.UpdateLockBarHover();
            }

            Hover(true);
            Assert.Empty(window.OwnedWindows);
            window.LockChanged += (_, _) => changes++;
            window.SetLocked(true);
            Layout(window);
            Hover(true);
            Assert.Empty(window.OwnedWindows);
            Hover(false);
            Hover(true);
            var bar = Assert.IsType<DesktopLyricsLockBar>(Assert.Single(window.OwnedWindows));
            Assert.True(bar.IsVisible);
            Assert.False(card.IsHitTestVisible);
            Assert.False(window.CanResize);
            Assert.False(bar.ShowActivated);
            Assert.False(bar.ShowInTaskbar);
            Assert.True(bar.Position.Y + bar.Bounds.Height <= window.Position.Y);

            Hover(false);
            Assert.True(bar.IsVisible);
            Hover(false);
            Hover(false);
            Assert.False(bar.IsVisible);
            Hover(true);
            Assert.True(bar.IsVisible);

            void Click(DesktopLyricsLockBar target, string name)
            {
                Layout(target);
                var button = target.FindControl<Button>(name)!;
                var center = button.TranslatePoint(new Point(button.Bounds.Width / 2, button.Bounds.Height / 2), target)!.Value;
                Assert.IsType<Avalonia.Controls.Shapes.Path>(button.Content);
                Hover(false);
                target.MouseMove(center);
                for (var i = 0; i < 4; i++) window.UpdateLockBarHover();
                Assert.True(target.IsVisible);
                target.MouseDown(center, MouseButton.Left);
                target.MouseUp(center, MouseButton.Left);
            }

            Click(bar, "UnlockButton");
            Assert.Empty(window.OwnedWindows);
            Assert.True(card.IsHitTestVisible);
            Assert.True(window.CanResize);
            Assert.Equal(2, changes);
            window.SetLocked(true);
            Hover(false);
            Hover(true);
            Click(Assert.IsType<DesktopLyricsLockBar>(Assert.Single(window.OwnedWindows)), "CloseButton");
            Assert.False(window.IsVisible);
            Assert.Empty(window.OwnedWindows);
        });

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
    [InlineData(28, null, 28)]
    [InlineData(16, 2.5, 40)]
    [InlineData(48, 0.2, 16)]
    [InlineData(64, 2d, 100)]
    public void SavedZoomIsFoldedIntoTheFontSizeOnlyOnce(double size, double? zoom, double expected)
    {
        var saved = new DesktopLyricsPreferences(FontSize: size, WindowScale: zoom);
        var normalized = saved.NormalizeFont();
        Assert.Equal(expected, normalized.FontSize);
        Assert.Null(normalized.WindowScale);
        Assert.Equal(normalized, normalized.NormalizeFont());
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
            controls.DataContext = new LyricsTimingViewModel(() =>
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
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public Task ResizingAlongTheLineChangesOnlyTheViewport(bool vertical, bool longLine) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            var text = longLine ? new string('歌', 120) : "One";
            // Use enough rows to keep both frame sizes within the supported font range.
            lyrics.Document = new("", Lines: [new(text, 0, 2000, Romanization: "one"), new("Two", 2000, Romanization: "two")],
                Translation: "First\nSecond");
            Layout(window);
            DragFrame(window, vertical, 420);
            double EffectiveSize() => lyrics.FontSize * lyrics.TransformToVisual(window)!.Value.M11;
            var initial = EffectiveSize();
            var viewport = lyrics.GetVisualDescendants().OfType<LyricLineViewport>()
                .Single(v => v.Child is TextBlock block && block.Text == text);
            double Offset() => vertical ? viewport.VerticalOffset : viewport.HorizontalOffset;
            var offset = Offset();
            foreach (var length in new[] { 760, 1040, 600, 480 })
            {
                if (vertical) window.Height = length;
                else window.Width = length;
                Layout(window);
                Assert.Equal(initial, EffectiveSize(), 5);
                if (longLine && length > 480) Assert.InRange(Offset(), 0.01, offset - 1);
            }

            DragFrame(window, vertical, 300);
            Assert.True(EffectiveSize() < initial);
            Assert.Equal(window.FindControl<Slider>("DesktopLyricFontSizeSlider")!.Value, EffectiveSize(), 3);
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FontSliderTracksTheRenderedSizeBeforeAndAfterOpeningSettings(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            var slider = window.FindControl<Slider>("DesktopLyricFontSizeSlider")!;
            var label = window.FindControl<TextBlock>("DesktopLyricFontSizeLabel")!;
            var settings = window.FindControl<Button>("DesktopLyricsSettingsButton")!;
            double EffectiveSize() => lyrics.FontSize * lyrics.TransformToVisual(window)!.Value.M11;
            double Thickness() => vertical ? window.Bounds.Width : window.Bounds.Height;
            lyrics.VisibleLineCount = 1;
            Layout(window);
            Assert.Equal(28, slider.Value);
            var grip = vertical ? new Point(Thickness() - 2, 120) : new Point(120, Thickness() - 2);
            var end = grip + (vertical ? new Vector(30, 0) : new Vector(0, 30));
            window.MouseDown(grip, MouseButton.Left);
            window.MouseMove(end);
            Layout(window);
            Assert.True(slider.Value > 28);
            Assert.Equal(slider.Value, EffectiveSize(), 3);
            window.MouseUp(end, MouseButton.Left);

            settings.Flyout!.ShowAt(settings);
            Layout(window);
            Assert.Equal(slider.Value.ToString("0"), label.Text);
            foreach (var size in new[] { 16, 43, 100, 28 })
            {
                slider.Value = size;
                Layout(window);
                Assert.Equal(size, EffectiveSize(), 3);
                Assert.Equal(size.ToString(), label.Text);
            }
            settings.Flyout.Hide();
            Layout(window);
            Assert.Equal(28, EffectiveSize(), 3);
            DragFrame(window, vertical, 420);
            Assert.Equal(slider.Maximum, slider.Value);
            Assert.Equal(slider.Value, EffectiveSize(), 3);
            DragFrame(window, vertical, 40);
            Assert.Equal(slider.Minimum, slider.Value);
            Assert.Equal(slider.Value, EffectiveSize(), 3);
        });

    [Fact]
    public Task SwitchingOrientationSwapsTheResizeAxisAndKeepsLyricsCentered() =>
        WithWindow(false, (window, lyrics) =>
        {
            window.Width = 560;
            Layout(window);
            DragFrame(window, false, 250);
            var scale = lyrics.TransformToVisual(window)!.Value.M11;
            foreach (var vertical in new[] { true, false })
            {
                window.ApplyDisplayMode(vertical, true);
                lyrics.IsVertical = vertical;
                Layout(window);
                if (vertical) window.Height = 800;
                else window.Width = 940;
                Layout(window);

                Assert.Equal(scale, lyrics.TransformToVisual(window)!.Value.M11, 5);
                var layout = window.FindControl<Grid>("DesktopLayout")!;
                var center = lyrics.TranslatePoint(new Rect(lyrics.Bounds.Size).Center, layout)!.Value;
                var left = vertical ? layout.ColumnDefinitions[0].ActualWidth : 0;
                var top = vertical ? 0 : layout.RowDefinitions[0].ActualHeight;
                Assert.InRange(Math.Abs(center.X - (layout.Bounds.Width + left) / 2), 0, 1);
                Assert.InRange(Math.Abs(center.Y - (layout.Bounds.Height + top) / 2), 0, 1);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task FrameFitsVisibleLinesWithoutChangingTheFont(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            double Thickness() => vertical ? window.Bounds.Width : window.Bounds.Height;
            double Length() => vertical ? window.Bounds.Height : window.Bounds.Width;
            var frame = window.FindControl<Border>("HoverCard")!;
            Layout(window);
            var length = Length();
            var scale = lyrics.TransformToVisual(window)!.Value.M11;
            var twoLines = Thickness();
            foreach (var count in new[] { 1, 2, 1, 2 })
            {
                lyrics.VisibleLineCount = count;
                Layout(window);
                Assert.Equal(length, Length());
                Assert.Equal(scale, lyrics.TransformToVisual(window)!.Value.M11, 5);
                if (count == 1) Assert.True(Thickness() < twoLines - 10, $"Single {Thickness()}, double {twoLines}");
                else Assert.Equal(twoLines, Thickness());

                var lastEdge = lyrics.GetVisualDescendants().OfType<LyricLineViewport>()
                    .Where(v => v.IsEffectivelyVisible)
                    .Max(v =>
                    {
                        var end = v.TranslatePoint(new Point(v.Bounds.Width, v.Bounds.Height), frame)!.Value;
                        return vertical ? end.X : end.Y;
                    });
                var gap = (vertical ? frame.Bounds.Width : frame.Bounds.Height) - lastEdge;
                Assert.InRange(gap, 4, 9);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AuxiliaryRowsFitTheFrameAtTheManuallyResizedScale(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            double Thickness() => vertical ? window.Bounds.Width : window.Bounds.Height;
            double Scale() => lyrics.TransformToVisual(window)!.Value.M11;
            lyrics.Document = new("", Lines: [new("One", 0, Romanization: "one"), new("Two", 2000, Romanization: "two")],
                Translation: "First\nSecond");
            Layout(window);
            var initial = Scale();
            DragFrame(window, vertical, Thickness() + 36);
            var resized = Scale();
            var full = Thickness();
            Assert.True(resized > initial);

            lyrics.ShowTranslation = false;
            Layout(window);
            var translatedOff = Thickness();
            Assert.True(translatedOff < full);
            lyrics.ShowRomanization = false;
            Layout(window);
            Assert.True(Thickness() < translatedOff);
            Assert.Equal(resized, Scale(), 5);
            lyrics.ShowTranslation = lyrics.ShowRomanization = true;
            Layout(window);
            Assert.Equal(full, Thickness());
            Assert.Equal(resized, Scale(), 5);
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
            if (vertical) window.Height = 900;
            else window.Width = 900;
            DragFrame(window, vertical, 420);
            Assert.True(EffectiveSize() > small);
            if (vertical) window.Height = window.MinHeight;
            else window.Width = window.MinWidth;
            DragFrame(window, vertical, vertical ? window.MinWidth : window.MinHeight);
            Assert.InRange(EffectiveSize(), 15.9, small + 0.1);
            var viewports = lyrics.GetVisualDescendants().OfType<LyricLineViewport>().Where(v => v.IsEffectivelyVisible).ToList();
            Assert.Equal(6, viewports.Count);
            var toolbar = window.FindControl<Border>("Toolbar")!;
            var toolbarEnd = toolbar.TranslatePoint(new Point(toolbar.Bounds.Width, toolbar.Bounds.Height), window)!.Value;
            foreach (var viewport in viewports)
            {
                var start = viewport.TranslatePoint(default, window)!.Value;
                var end = viewport.TranslatePoint(new Point(viewport.Bounds.Width, viewport.Bounds.Height), window)!.Value;
                Assert.True(start.X >= (vertical ? toolbarEnd.X : 22) - 1 && start.Y >= (vertical ? 22 : toolbarEnd.Y) - 1);
                Assert.True(end.X <= window.Bounds.Width - (vertical ? 12 : 22) + 1);
                Assert.True(end.Y <= window.Bounds.Height - (vertical ? 22 : 12) + 1);
            }
        });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task LongLyricsScrollAtTheMinimumSizeWhenExtraRowsAppear(bool vertical) =>
        WithWindow(vertical, (window, lyrics) =>
        {
            lyrics.VisibleLineCount = 1;
            window.FindControl<Slider>("DesktopLyricFontSizeSlider")!.Value = 48;
            Layout(window);
            if (vertical) window.Height = window.MinHeight;
            else window.Width = window.MinWidth;
            DragFrame(window, vertical, vertical ? window.MinWidth : window.MinHeight);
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

    private static void DragFrame(Window window, bool vertical, double thickness)
    {
        var grip = vertical ? new Point(window.Bounds.Width - 2, 120) : new Point(120, window.Bounds.Height - 2);
        var end = vertical ? new Point(thickness - 2, 120) : new Point(120, thickness - 2);
        window.MouseDown(grip, MouseButton.Left);
        window.MouseMove(end);
        window.MouseUp(end, MouseButton.Left);
        Layout(window);
    }

    private static void Layout(Window window)
    {
        window.UpdateLayout();
        Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
    }

    private async Task WithWindow(bool vertical, Action<DesktopLyricsWindow, LyricsPresenter> verify)
    {
        await fixture.Session.Dispatch(() =>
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
            lyrics.IsStopped = false;
            lyrics.PositionMilliseconds = 1000;
            lyrics.Document = new("", Lines: [new("One", 500), new("Two", 1000), new("Three", 1500)]);
            window.Show();
            try { verify(window, lyrics); }
            finally { window.Close(); }
        }, CancellationToken.None);
    }
}
