using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class ListeningTrackerTests
{
    private static PlaybackSessionSnapshot Playing(string provider = "qqmusic", string id = "23") =>
        new(PlaybackState.Playing, new Track { Id = new("netease", "1"), Title = "Queue item" },
            new(TimeSpan.Zero, TimeSpan.FromSeconds(120)), PlaybackMode.RepeatAll, 0, 1, null,
            SourceDetails: new PlaybackSourceDetails(new HttpPlaybackSource { Uri = new("https://example.test/") },
                provider + "-playback", new(provider, id, "song-id"), false), RequestId: 1);

    private static PlaybackSessionSnapshot At(PlaybackSessionSnapshot snapshot, double seconds) =>
        snapshot with { Timeline = snapshot.Timeline with { Position = TimeSpan.FromSeconds(seconds) } };

    [Fact]
    public void OnlyAdvancingPlaybackCountsAndQualityDoesNotSplitTheActualRecording()
    {
        var tracker = new ListeningTracker();
        var start = Playing();
        var paused = At(start, 3) with { State = PlaybackState.Paused };
        var seek = At(start, 90);
        var quality = At(start, 92) with { PlaybackSpeed = 2 };
        var last = At(quality, 96);
        Assert.Null(tracker.Update(start with { State = PlaybackState.Loading }, start, 100));
        Assert.Null(tracker.Update(start, paused, 3100));
        Assert.Null(tracker.Update(paused, seek, 40000));
        Assert.Null(tracker.Update(seek, seek, 43000));
        Assert.Null(tracker.Update(seek, quality, 45000));
        Assert.Null(tracker.Update(quality, last, 47000));
        var segment = Assert.IsType<ListeningSegment>(tracker.Update(last, Playing("kugou"), 47000));
        Assert.Equal("qqmusic-playback", segment.ProviderId);
        Assert.Equal("23", segment.Record.Recording.GetValue("song-id"));
        Assert.Equal(TimeSpan.FromSeconds(7), segment.Record.Played);
        Assert.False(segment.Record.Completed);
        Assert.Equal(100, segment.StartedAt);
    }

    [Fact]
    public void ASeekDoesNotCreditSkippedTimeAndReplayStartsANewSegment()
    {
        var tracker = new ListeningTracker();
        var start = Playing();
        var seek = At(start, 116);
        var end = At(start, 120);
        var replay = start with { RequestId = 2 };
        Assert.Null(tracker.Update(start, seek, 2000));
        Assert.Null(tracker.Update(seek, end, 6000));
        var play = Assert.IsType<ListeningSegment>(tracker.Update(end, replay, 6000));
        Assert.True(play.Record.Completed);
        Assert.Equal(TimeSpan.FromSeconds(4), play.Record.Played);
        Assert.Null(tracker.Update(replay, At(replay, .3), 6300));
        Assert.Null(tracker.Update(At(replay, .3), replay with { State = PlaybackState.Failed }, 6400));
    }

    [Fact]
    public void UnknownLocalAndCachedSourcesNeverProduceHistory()
    {
        var source = Playing().SourceDetails!;
        foreach (var unavailable in new[]
                 {
                     source with { ProviderId = null }, source with { IsCached = true },
                     source with { Source = new FilePlaybackSource("file.flac") }
                 })
        {
            var tracker = new ListeningTracker();
            var current = Playing() with { SourceDetails = unavailable };
            Assert.Null(tracker.Update(current, At(current, 30), 30000));
            Assert.Null(tracker.Update(At(current, 30), current with { State = PlaybackState.Stopped }, 30000));
        }
    }
}
