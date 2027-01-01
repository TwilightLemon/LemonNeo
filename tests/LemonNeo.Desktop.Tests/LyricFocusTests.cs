using Avalonia;
using Avalonia.Animation;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Media;
using Avalonia.VisualTree;
using LemonNeo.Desktop.Controls.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class LyricFocusTests(AvaloniaFixture fixture)
{
    [Fact]
    public Task BrowsingKeepsAllRowsSharpUntilFollowingResumes() => fixture.Session.Dispatch(() =>
    {
        var lyrics = new LyricsPresenter
        {
            IsStopped = false, FontSize = 28, PositionMilliseconds = 1000,
            Document = new("", Lines: [new("One", 500), new("Two", 1000), new("Three", 1500), new("Four", 2000)])
        };
        var window = new Window { Width = 520, Height = 340, Content = lyrics };
        window.Show();
        try
        {
            var rows = lyrics.GetVisualDescendants().OfType<StackPanel>()
                .Single(panel => panel.Name == "LyricsLines").Children.OfType<StackPanel>().ToArray();
            Assert.Equal(4, rows.Length);
            Assert.All(rows, row => Assert.Contains(row.Transitions!, t => t is EffectTransition));
            double[] Targets() => rows.Select(row =>
                (row.GetBaseValue(Visual.EffectProperty).GetValueOrDefault() as IBlurEffect)?.Radius ?? 0).ToArray();
            var blur = Targets()[0];
            Assert.True(blur > 0);
            Assert.Equal(new[] { blur, 0, blur, blur }, Targets());
            lyrics.PositionMilliseconds = 1550;
            Assert.Equal(new[] { blur, blur, 0, blur }, Targets());
            window.MouseWheel(new Point(240, 130), new Vector(0, -1));
            Assert.False(lyrics.IsFollowing);
            lyrics.PositionMilliseconds = 2100;
            Assert.All(Targets(), radius => Assert.Equal(0, radius));
            lyrics.FollowCurrentLine();
            Assert.Equal(new[] { blur, blur, blur, 0 }, Targets());
            lyrics.IsStopped = true;
            Assert.All(Targets(), radius => Assert.Equal(0, radius));
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(false, 1)]
    [InlineData(false, 2)]
    [InlineData(true, 1)]
    [InlineData(true, 2)]
    public Task DesktopLinesPreviewInGapsAndHighlightOnlyAtTheirTimestamps(bool vertical, int count) =>
        fixture.Session.Dispatch(() =>
        {
            var lyrics = new LyricsPresenter
            {
                IsStopped = false, FontSize = 28, VisibleLineCount = count, IsVertical = vertical,
                Document = new("", Lines: [
                    new("One", Words: [new("One", 500, 2500)]),
                    new("Two", 4000, 6000), new("Three", 8000)
                ])
            };
            var window = new Window { Width = 480, Height = 360, Content = lyrics };
            window.Show();
            try
            {
                var live = Assert.Single(lyrics.GetVisualDescendants().OfType<ScrollViewer>());
                double At(double position)
                {
                    lyrics.PositionMilliseconds = position;
                    window.UpdateLayout();
                    if (live.Opacity is > 0 and < 1)
                        Assert.True(Assert.IsAssignableFrom<IBlurEffect>(live.Effect).Radius > 0);
                    else Assert.Null(live.Effect);
                    return live.Opacity;
                }

                Assert.Equal(0, At(200));
                Assert.Equal(1, At(2500));
                var size = live.Bounds.Size;
                var fading = At(2680);
                Assert.InRange(fading, .01, .99);
                Assert.Equal(0, At(2900));
                Assert.Equal(0, lyrics.CurrentIndex);
                Assert.Equal(size, live.Bounds.Size);
                var incoming = At(3060);
                Assert.InRange(incoming, .01, .99);
                Assert.Equal(1, lyrics.CurrentIndex);
                var preview = live.GetVisualDescendants().OfType<LyricText>().Single(t => t.Text == "Two");
                Assert.True(preview.IsEffectivelyVisible);
                Assert.False(preview.IsHighlighted);
                Assert.False(Assert.IsType<LyricLineViewport>(preview.Parent).IsActive);
                Assert.Equal(1, At(3400));
                Assert.Equal(1, At(3999));
                Assert.Equal(1, At(4000));
                Assert.True(preview.IsHighlighted);
                Assert.True(Assert.IsType<LyricLineViewport>(preview.Parent).IsActive);
                Assert.Equal(1, At(4100));
                var active = Assert.Single(live.GetVisualDescendants().OfType<LyricText>(), t => t.IsHighlighted);
                Assert.Equal(4100, active.PositionMilliseconds);
                Assert.Equal("Two", active.Text);
                Assert.Equal(1, At(4600));
                Assert.InRange(At(6180), .01, .99);
                Assert.Equal(1, At(7040));
                Assert.Equal(2, lyrics.CurrentIndex);

                // Seeking back samples the same point in the fade, without replaying a transition.
                Assert.Equal(fading, At(2680));
                lyrics.Timing = new LyricTiming(-380);
                Assert.Equal(incoming, live.Opacity);
                lyrics.ReduceMotion = true;
                Assert.Equal(1, live.Opacity);
                Assert.Null(live.Effect);
                lyrics.ReduceMotion = false;
                Assert.Equal(incoming, live.Opacity);
                lyrics.VisibleLineCount = 0;
                Assert.Equal(1, live.Opacity);
                Assert.Null(live.Effect);
            }
            finally { window.Close(); }
        }, CancellationToken.None);

    [Fact]
    public Task EmptyEndCuesProvideTimingWithoutReplacingThePreview() => fixture.Session.Dispatch(() =>
    {
        var lyrics = new LyricsPresenter
        {
            IsStopped = false, VisibleLineCount = 1, PositionMilliseconds = 2180,
            Document = new("", Lines: [new("One", 0), new("", 2000), new(" ", 2500), new("Two", 9000)])
        };
        var window = new Window { Content = lyrics };
        window.Show();
        try
        {
            var live = Assert.Single(lyrics.GetVisualDescendants().OfType<ScrollViewer>());
            Assert.InRange(live.Opacity, .49, .51);
            lyrics.PositionMilliseconds = 3000;
            Assert.Equal(1, live.Opacity);
            var next = live.GetVisualDescendants().OfType<LyricText>().Single(t => t.Text == "Two");
            Assert.True(next.IsEffectivelyVisible);
            Assert.False(next.IsHighlighted);
            lyrics.PositionMilliseconds = 9000;
            Assert.True(next.IsHighlighted);
            lyrics.VisibleLineCount = 0;
            lyrics.PositionMilliseconds = 3200;
            var previous = live.GetVisualDescendants().OfType<LyricText>().Single(text => text.Text == "One");
            Assert.True(previous.IsHighlighted);
            Assert.Equal(1, previous.LineProgress);
            lyrics.PositionMilliseconds = 9000;
            Assert.False(previous.IsHighlighted);
        }
        finally { window.Close(); }
    }, CancellationToken.None);

    [Theory]
    [InlineData(null)]
    [InlineData(1950)]
    [InlineData(2000)]
    [InlineData(2300)]
    public void DesktopFadeFinishesBeforeTheNextLineEvenWithNoGap(int? end)
    {
        double At(double position) => LyricLineTransition.Opacity(position, 0, end, 2000);
        Assert.Equal(1, At(1500));
        Assert.True(At(1700) > At(1800));
        Assert.True(At(1800) > At(1900));
        Assert.InRange(At(1999), 0, .001);
        Assert.Equal(0, At(2000));
    }

    [Theory]
    [InlineData(2100, 2100)]
    [InlineData(2500, 2360)]
    [InlineData(2800, 2460)]
    [InlineData(14000, 2460)]
    public void ShortRestsSkipThePauseAndLongRestsKeepItFixed(int nextStart, int expected)
    {
        var preview = LyricLineTransition.PreviewStart(0, 2000, nextStart);
        Assert.Equal(expected, preview);
        Assert.Equal(0, LyricLineTransition.Opacity(preview, 0, 2000, nextStart));
        Assert.True(LyricLineTransition.Opacity(preview + 1, nextStart, null, nextStart + 2000, preview) > 0);
    }

    [Fact]
    public void ShortLinesHaveAClearMiddleAndTheLastLineCanFadeWithoutASuccessor()
    {
        Assert.Equal(1, LyricLineTransition.Opacity(100, 0, 200, 200));
        Assert.Equal(0, LyricLineTransition.Opacity(3600, 500, 3000, double.PositiveInfinity));
        Assert.Equal(1, LyricLineTransition.Opacity(3600, 500, null, double.PositiveInfinity));
    }
}
