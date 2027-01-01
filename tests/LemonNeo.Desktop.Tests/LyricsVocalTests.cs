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
        Assert.True(voices[4].Bounds.Top >= voices[2].Bounds.Bottom);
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
        Assert.Null(((Control)echo.Parent!).Effect);
        presenter.PositionMilliseconds = 5800;
        Assert.False(echo.IsHighlighted);
        Assert.NotNull(((Control)echo.Parent!).Effect);
        presenter.PositionMilliseconds = 4300;
        Assert.True(second.IsHighlighted && echo.IsHighlighted);
        presenter.IsStopped = true;
        Assert.False(second.IsHighlighted || echo.IsHighlighted);
        presenter.IsStopped = false;
        Assert.True(second.IsHighlighted && echo.IsHighlighted);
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
