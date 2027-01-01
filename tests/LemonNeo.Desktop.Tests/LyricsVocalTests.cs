using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media;
using Avalonia.VisualTree;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.Controls.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class LyricsVocalTests(AvaloniaFixture fixture)
{
    private static readonly Core.Lyrics.Lyrics Duet = new("", Lines:
    [
        new LyricsLine("First", 1000, 3400) { Alignment = LyricsLineAlignment.Left },
        new LyricsLine("Second", 3000, 4600, new Dictionary<string, string> { ["zh"] = "主唱" },
            Romanization: "Reading", BackgroundLine: new LyricsLine("Echo",
                Translations: new Dictionary<string, string> { ["zh"] = "和声" },
                Words: [new("E", 3900, 4500), new("cho", 4500, 5800)]))
            { Alignment = LyricsLineAlignment.Right },
        new LyricsLine("Third", 5000, 7200) { Alignment = LyricsLineAlignment.Left }
    ]);

    private static LyricText Line(LyricsPresenter presenter, string value) =>
        Assert.Single(presenter.GetVisualDescendants().OfType<LyricText>(), text => text.Text == value);

    private Task WithDuet(Action<Window, LyricsPresenter> check) => fixture.Session.Dispatch(() =>
    {
        var presenter = new LyricsPresenter
        {
            IsStopped = false, ReduceMotion = true, FontSize = 24, Document = Duet, PositionMilliseconds = 4100
        };
        var window = new Window { Width = 760, Height = 610, Content = presenter };
        window.Show();
        try
        {
            window.UpdateLayout();
            check(window, presenter);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Fact]
    public Task OnlyLeftPreferenceFollowsVocalSidesIncludingAuxiliaryText() => WithDuet((window, presenter) =>
    {
        var voices = new[] { "First", "Second", "主唱", "Reading", "Echo", "和声", "Third" }
            .Select(value => Line(presenter, value)).ToArray();
        Assert.All(voices, text => Assert.Equal(TextAlignment.Center, text.TextAlignment));
        presenter.TextAlignment = TextAlignment.Left;
        window.UpdateLayout();
        Assert.Equal(TextAlignment.Left, voices[0].TextAlignment);
        Assert.All(voices[1..^1], text => Assert.Equal(TextAlignment.Right, text.TextAlignment));
        Assert.Equal(TextAlignment.Left, voices[^1].TextAlignment);
        Assert.True(voices[4].FontSize < voices[1].FontSize);
        Assert.True(voices[4].TranslatePoint(default, voices[2])!.Value.Y >= voices[2].Bounds.Height);
        presenter.ShowTranslation = false;
        Assert.False(voices[2].IsVisible);
        Assert.False(voices[5].IsVisible);
        Assert.True(voices[4].IsVisible);
        presenter.TextAlignment = TextAlignment.Center;
        Assert.All(voices, text => Assert.Equal(TextAlignment.Center, text.TextAlignment));
        Assert.Equal(1, presenter.CurrentIndex);
    });

    [Fact]
    public Task VocalIntervalsSurviveOverlapsBackwardSeeksAndStop() => WithDuet((_, presenter) =>
    {
        var first = Line(presenter, "First");
        var second = Line(presenter, "Second");
        var echo = Line(presenter, "Echo");
        var third = Line(presenter, "Third");
        presenter.PositionMilliseconds = 3100;
        Assert.True(first.IsHighlighted && second.IsHighlighted);
        Assert.False(echo.IsHighlighted);
        presenter.PositionMilliseconds = 3900;
        Assert.False(first.IsHighlighted);
        Assert.True(second.IsHighlighted && echo.IsHighlighted);
        presenter.PositionMilliseconds = 5200;
        Assert.Equal(2, presenter.CurrentIndex);
        Assert.False(second.IsHighlighted);
        Assert.True(third.IsHighlighted && echo.IsHighlighted);
        Assert.Equal(5200, echo.PositionMilliseconds);
        Assert.Null(((Control)second.Parent!).Effect);
        presenter.PositionMilliseconds = 5800;
        Assert.False(echo.IsHighlighted);
        Assert.NotNull(((Control)second.Parent!).Effect);
        presenter.PositionMilliseconds = 4300;
        Assert.True(second.IsHighlighted && echo.IsHighlighted);
        presenter.IsStopped = true;
        Assert.False(second.IsHighlighted || echo.IsHighlighted);
        presenter.IsStopped = false;
        Assert.True(second.IsHighlighted && echo.IsHighlighted);
    });

    [Fact]
    public Task LeadHoldsItsHighlightUntilTheNextLyric() => WithDuet((_, presenter) =>
    {
        presenter.ReduceMotion = false;
        presenter.PositionMilliseconds = 4999;
        var lead = Line(presenter, "Second");
        Assert.True(lead.IsHighlighted);
        Assert.True(Line(presenter, "Reading").IsHighlighted);
        Assert.Equal(1, lead.LineProgress);
        presenter.PositionMilliseconds = 5000;
        Assert.False(lead.IsHighlighted);
        Assert.True(Line(presenter, "Third").IsHighlighted);
        Assert.True(Line(presenter, "Echo").IsHighlighted);
        presenter.PositionMilliseconds = 8000;
        Assert.True(Line(presenter, "Third").IsHighlighted);
    });

    [Fact]
    public Task EchoAndTranslationExpandAndCollapseOnTheirOwnClock() => WithDuet((window, presenter) =>
    {
        presenter.ReduceMotion = false;
        var echo = Line(presenter, "Echo");
        var translation = Line(presenter, "和声");
        var group = Assert.IsAssignableFrom<StackPanel>(echo.Parent);
        var row = Assert.IsType<StackPanel>(group.Parent);
        double HeightAt(double position)
        {
            presenter.PositionMilliseconds = position;
            window.UpdateLayout();
            Assert.Equal(echo.IsEffectivelyVisible, translation.IsEffectivelyVisible);
            return row.Bounds.Height;
        }

        var collapsed = HeightAt(3500);
        Assert.False(echo.IsEffectivelyVisible);
        var reserving = HeightAt(3740);
        Assert.Equal(0, group.Opacity);
        Assert.False(group.IsHitTestVisible || echo.IsHighlighted);
        var expanded = HeightAt(3900);
        Assert.True(collapsed < reserving && reserving < expanded);
        Assert.Equal(0, group.Opacity);
        Assert.Equal(expanded, HeightAt(3960));
        Assert.True(echo.IsEffectivelyVisible);
        Assert.True(group.IsHitTestVisible && echo.IsHighlighted);
        Assert.InRange(group.Opacity, .01, .99);
        Assert.IsAssignableFrom<IBlurEffect>(group.Effect);
        Assert.Equal(expanded, HeightAt(4400));
        Assert.Equal(1, group.Opacity);
        Assert.Null(group.Effect);
        Assert.Equal(expanded, HeightAt(5800));
        Assert.Equal(expanded, HeightAt(5940));
        Assert.InRange(group.Opacity, .01, .99);
        Assert.IsAssignableFrom<IBlurEffect>(group.Effect);
        Assert.Equal(expanded, HeightAt(6040));
        Assert.Equal(0, group.Opacity);
        Assert.False(group.IsHitTestVisible || echo.IsHighlighted);
        Assert.Equal(reserving, HeightAt(6200));
        Assert.Equal(0, group.Opacity);
        Assert.Equal(collapsed, HeightAt(6360));
        Assert.False(echo.IsEffectivelyVisible);
        Assert.Equal(expanded, HeightAt(5940));
        presenter.ReduceMotion = true;
        Assert.False(echo.IsEffectivelyVisible);
        presenter.ReduceMotion = false;
        Assert.Equal(expanded, HeightAt(5940));
        presenter.ReduceMotion = true;
        Assert.Equal(collapsed, HeightAt(3899));
        Assert.Equal(expanded, HeightAt(3900));
        Assert.Null(group.Effect);
        presenter.IsStopped = true;
        Assert.False(echo.IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DesktopReservesSpaceBeforeFadingBackingTextInAndReleasesItAfterFadeOut(bool vertical) =>
        WithDuet((window, presenter) =>
        {
            presenter.Document = new("", Lines: [
                new LyricsLine("Lead", 1000, 6200, BackgroundLine: new("Echo", 3000, 4000))
            ]);
            presenter.VisibleLineCount = 1;
            presenter.IsVertical = vertical;
            presenter.ReduceMotion = false;
            var viewport = Assert.IsType<LyricLineViewport>(Line(presenter, "Echo").Parent);
            var group = Assert.IsAssignableFrom<StackPanel>(viewport.Parent);
            var row = Assert.IsType<StackPanel>(group.Parent);
            double SizeAt(double position)
            {
                presenter.PositionMilliseconds = position;
                window.UpdateLayout();
                return vertical ? row.Bounds.Width : row.Bounds.Height;
            }

            var collapsed = SizeAt(2600);
            var half = SizeAt(2840);
            Assert.Equal(0, group.Opacity);
            Assert.False(viewport.IsActive);
            var expanded = SizeAt(3100);
            Assert.InRange(group.Opacity, .01, .99);
            Assert.True(viewport.IsActive);
            Assert.True(collapsed < half && half < expanded);
            Assert.Equal(expanded, SizeAt(3500));
            Assert.Equal(expanded, SizeAt(4120));
            Assert.InRange(group.Opacity, .01, .99);
            Assert.Equal(half, SizeAt(4400));
            Assert.Equal(0, group.Opacity);
            Assert.False(viewport.IsActive);
            Assert.Equal(collapsed, SizeAt(4600));
        });

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public Task DesktopFadesALateBackingVocalTogetherWithTheLead(int count) => WithDuet((window, presenter) =>
    {
        presenter.Document = new("", Lines: [
            new LyricsLine("Lead", 1000, 2600, BackgroundLine: new("Echo", 2100, 3000)),
            new LyricsLine("Next", 5000, 6600)
        ]);
        presenter.VisibleLineCount = count;
        presenter.ReduceMotion = false;
        var scroll = Assert.Single(presenter.GetVisualDescendants().OfType<ScrollViewer>());
        presenter.PositionMilliseconds = 2800;
        window.UpdateLayout();
        var size = scroll.Bounds.Size;
        Assert.Equal(1, scroll.Opacity);
        Assert.True(Line(presenter, "Lead").IsHighlighted);
        foreach (var time in new[] { 3180, 3330 })
        {
            presenter.PositionMilliseconds = time;
            window.UpdateLayout();
            Assert.Equal(size, scroll.Bounds.Size);
            Assert.InRange(scroll.Opacity, .001, .99);
            Assert.True(Line(presenter, "Echo").IsEffectivelyVisible);
            Assert.Equal(0, presenter.CurrentIndex);
        }
        presenter.PositionMilliseconds = 3460;
        Assert.Equal(0, scroll.Opacity);
        Assert.Equal(1, presenter.CurrentIndex);
        Assert.False(Line(presenter, "Echo").IsEffectivelyVisible);
    });

    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    public Task DesktopKeepsTheOutgoingViewportUntilTheBlockIsTransparent(int count, bool vertical) =>
        WithDuet((window, presenter) =>
        {
            presenter.Document = new("", Lines: [
                new LyricsLine(new string('W', 100), 1000, 3000) { Alignment = LyricsLineAlignment.Right },
                new LyricsLine("Next", 5000, 6600, BackgroundLine: new("Early", 2800, 5400))
            ]);
            presenter.VisibleLineCount = count;
            presenter.IsVertical = vertical;
            presenter.ReduceMotion = false;
            var scroll = Assert.Single(presenter.GetVisualDescendants().OfType<ScrollViewer>());
            var lead = Line(presenter, new string('W', 100));
            var viewport = Assert.IsType<LyricLineViewport>(lead.Parent);
            double Offset() => vertical ? viewport.VerticalOffset : viewport.HorizontalOffset;
            presenter.PositionMilliseconds = 3000;
            window.UpdateLayout();
            var end = Offset();
            Assert.True(end > 0);
            presenter.PositionMilliseconds = 3180;
            window.UpdateLayout();
            Assert.Equal(0, presenter.CurrentIndex);
            Assert.True(lead.IsHighlighted && viewport.IsActive);
            Assert.Equal(end, Offset());
            Assert.False(Line(presenter, "Early").IsEffectivelyVisible);
            Assert.InRange(scroll.Opacity, .49, .51);
            presenter.PositionMilliseconds = 3360;
            Assert.Equal(0, scroll.Opacity);
            Assert.Equal(0, presenter.CurrentIndex);
            presenter.PositionMilliseconds = 3460;
            Assert.Equal(0, scroll.Opacity);
            Assert.Equal(1, presenter.CurrentIndex);
            presenter.PositionMilliseconds = 3620;
            Assert.InRange(scroll.Opacity, .01, .99);
            Assert.False(lead.IsEffectivelyVisible);
            Assert.False(Line(presenter, "Next").IsHighlighted);
            presenter.PositionMilliseconds = 5000;
            Assert.Equal(1, scroll.Opacity);
            Assert.True(Line(presenter, "Next").IsHighlighted);
        });

    [Fact]
    public Task BackgroundTapSeeksToItsOwnFirstWord() => WithDuet((window, presenter) =>
    {
        var seeks = new List<double>();
        presenter.SeekCommand = new RelayCommand<double>(seeks.Add);
        presenter.CanSeek = true;
        var echo = Line(presenter, "Echo");
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        window.UpdateLayout();
        AvaloniaHeadlessPlatform.ForceRenderTimerTick();
        Assert.True(echo.Focusable);
        var point = echo.TranslatePoint(new Point(echo.Bounds.Width / 2, echo.Bounds.Height / 2), window)!.Value;
        window.MouseMove(point);
        window.MouseDown(point, MouseButton.Left);
        window.MouseUp(point, MouseButton.Left);
        Avalonia.Threading.Dispatcher.UIThread.RunJobs();
        Assert.Equal([3900d], seeks);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CompactLyricsKeepBackingVocalsInTheirOwnViewport(bool vertical) => WithDuet((window, presenter) =>
    {
        presenter.VisibleLineCount = 1;
        presenter.IsVertical = vertical;
        window.UpdateLayout();
        var echo = Line(presenter, "Echo");
        var viewport = Assert.IsType<LyricLineViewport>(echo.Parent);
        Assert.Equal(vertical, viewport.IsVertical);
        Assert.True(viewport.IsActive);
        Assert.Equal(3900, viewport.StartTimeMilliseconds);
        Assert.Equal(5800, viewport.EndTimeMilliseconds);
        presenter.PositionMilliseconds = 3800;
        Assert.False(viewport.IsActive);
    });
}
