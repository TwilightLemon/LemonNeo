using LemonNeo.Application.Lyrics;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.ViewModels.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class LyricsTimingTests
{
    [Fact]
    public void AdjustmentsAccumulateAndSeekingInvertsTheDisplayOffset()
    {
        var timing = new LyricsTimingViewModel(() => { });
        var position = TimeSpan.FromSeconds(10);
        timing.AdvanceCommand.Execute(null);
        timing.AdvanceCommand.Execute(null);
        Assert.Equal(11000, timing.ToLyricsMilliseconds(position));
        Assert.Equal(9, timing.ToPlaybackSeconds(10000));

        timing.ResetCommand.Execute(null);
        timing.DelayCommand.Execute(null);
        Assert.Equal(9500, timing.ToLyricsMilliseconds(position));
        Assert.Equal(10.5, timing.ToPlaybackSeconds(10000));
    }

    [Fact]
    public void DelayingTheFirstWordKeepsItUnhighlightedAtPlaybackStart()
    {
        var timing = new LyricsTimingViewModel(() => { });
        var lyrics = new Lyrics("First", Lines: [new("First", Words: [new("First", 0, 1000)])]);
        timing.DelayCommand.Execute(null);

        bool Reached(int milliseconds) => LyricsTimeline.CreateFrame(lyrics,
            timing.ToLyricsMilliseconds(TimeSpan.FromMilliseconds(milliseconds))).Main.Segments.Single().Reached;

        Assert.False(Reached(0));
        Assert.False(Reached(499));
        Assert.True(Reached(500));
    }

    [Fact]
    public void OnlyChangingTracksClearsTheAdjustment()
    {
        var timing = new LyricsTimingViewModel(() => { });
        timing.SetTrack(new("local", "one"));
        timing.DelayCommand.Execute(null);
        timing.SetTrack(new("local", "one"));
        Assert.Equal(0.5, timing.ToPlaybackSeconds(0));
        timing.SetTrack(new("local", "two"));
        Assert.Equal(0, timing.ToPlaybackSeconds(0));
    }
}
