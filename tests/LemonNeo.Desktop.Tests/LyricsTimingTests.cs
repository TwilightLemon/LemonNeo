using LemonNeo.Application.Lyrics;
using LemonNeo.Core.Lyrics;
using LemonNeo.Desktop.ViewModels.Lyrics;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public sealed class LyricsTimingTests
{
    [Fact]
    public void RepeatedAdjustmentsUseTheCurrentAudioTimeWithoutAccumulatingLineRounding()
    {
        var now = TimeSpan.FromMilliseconds(1750);
        var timing = new LyricsTimingViewModel(() => now, () => { });
        var lyrics = new Lyrics("", Lines: [
            new("Before", 0),
            new("ABC", Words: [new("A", 2000, 2200), new("B", 2200, 2600), new("C", 2600, 3000)])
        ]);
        timing.AdvanceCommand.Execute(null);
        var frame = LyricsTimeline.CreateFrame(lyrics, timing.ToLyricsMilliseconds(now));
        Assert.Equal([true, true, false], frame.Main.Segments.Select(word => word.Reached));
        for (var i = 0; i < 100; i++)
        {
            now += TimeSpan.FromMilliseconds(2175);
            timing.DelayCommand.Execute(null);
            timing.AdvanceCommand.Execute(null);
            Assert.Equal(now.TotalMilliseconds + 500, timing.ToLyricsMilliseconds(now));
        }
    }

    [Fact]
    public void RateCorrectionKeepsTheCurrentWordAndProjectsFutureTimesAndSeeks()
    {
        var now = TimeSpan.FromMilliseconds(35125);
        var timing = new LyricsTimingViewModel(() => now, () => { });
        timing.AdvanceCommand.Execute(null);
        timing.RatePercent = 101;
        Assert.Equal(35625, timing.ToLyricsMilliseconds(now), 6);
        now += TimeSpan.FromMinutes(1);
        Assert.Equal(96225, timing.ToLyricsMilliseconds(now), 6);
        Assert.Equal(now.TotalSeconds, timing.ToPlaybackSeconds(96225), 6);
        timing.RatePercent = 99.5m;
        Assert.Equal(96225, timing.ToLyricsMilliseconds(now), 6);
        timing.DelayCommand.Execute(null);
        Assert.Equal(now.TotalSeconds + .5, timing.ToPlaybackSeconds(96225), 6);
        timing.ResetCommand.Execute(null);
        Assert.Equal(100m, timing.RatePercent);
        Assert.Equal(now.TotalMilliseconds, timing.ToLyricsMilliseconds(now));
    }

    [Fact]
    public void AdjustmentsAccumulateAndSeekingInvertsTheDisplayOffset()
    {
        var timing = new LyricsTimingViewModel(() => TimeSpan.Zero, () => { });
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
        var timing = new LyricsTimingViewModel(() => TimeSpan.Zero, () => { });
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
        var timing = new LyricsTimingViewModel(() => TimeSpan.Zero, () => { });
        timing.SetTrack(new("local", "one"));
        timing.DelayCommand.Execute(null);
        timing.SetTrack(new("local", "one"));
        Assert.Equal(0.5, timing.ToPlaybackSeconds(0));
        timing.RatePercent = 102;
        timing.SetTrack(new("local", "two"));
        Assert.Equal(100m, timing.RatePercent);
        Assert.Equal(0, timing.ToPlaybackSeconds(0));
    }
}
