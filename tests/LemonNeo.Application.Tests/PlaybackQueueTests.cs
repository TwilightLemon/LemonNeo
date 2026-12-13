using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaybackQueueTests
{
    [Theory]
    [InlineData(PlaybackMode.Shuffle)]
    [InlineData(PlaybackMode.RepeatAll)]
    [InlineData(PlaybackMode.RepeatOne)]
    public void InsertNextKeepsCurrentAndSurvivesRestore(PlaybackMode mode)
    {
        var queue = new PlaybackQueue();
        var track = new Track { Id = new("local", "1"), Title = "song" };
        queue.Replace([track, track], 1);
        queue.SetMode(mode);
        var current = queue.CurrentItem!;
        var first = new PlaybackQueueItem { Track = track };
        var second = new PlaybackQueueItem { Track = track };
        queue.InsertItems([first, second], true);
        queue.InsertItems([current], false);
        queue.Restore(queue.Snapshot());
        Assert.Equal(current, queue.CurrentItem);
        Assert.Equal(5, queue.Items.DistinctBy(i => i.Id).Count());
        Assert.Equal(first, queue.GetNextCandidates()[0]);
        Assert.Equal(first, queue.MoveNext());
        Assert.Equal(second, queue.GetNextCandidates()[0]);
        queue.Select(second.Id);
        if (mode == PlaybackMode.RepeatOne) Assert.Equal(second, Assert.Single(queue.GetNextCandidates()));
    }

    [Fact]
    public void SnapshotsShareArraysDuringPlaybackAndKeepOldContentsAfterEdits()
    {
        var queue = new PlaybackQueue();
        var track = new Track { Id = new MusicItemId("local", "song"), Title = "Song" };
        queue.Replace([track, track]);
        queue.SetMode(PlaybackMode.Shuffle);
        var first = queue.Snapshot();
        queue.MoveNext();
        var next = queue.Snapshot();
        Assert.True(first.Items == next.Items);
        Assert.True(first.ShuffleOrder == next.ShuffleOrder);
        Assert.NotEqual(first.CurrentItemId, next.CurrentItemId);

        queue.UpdateTrack(first.Items[0].Id, track with { Title = "New" });
        Assert.Equal("New", queue.Snapshot().Items[0].Track.Title);
        Assert.Equal("Song", first.Items[0].Track.Title);
        var entry = queue.Enqueue(track);
        Assert.Contains(entry.Id, queue.Snapshot().ShuffleOrder);
        queue.Remove(entry.Id);
        Assert.DoesNotContain(entry.Id, queue.Snapshot().ShuffleOrder);
        queue.Clear();
        Assert.Empty(queue.Snapshot().Items);
        queue.Restore(first);
        Assert.Equal(first.ShuffleOrder.ToArray(), queue.Snapshot().ShuffleOrder.ToArray());
        Assert.Equal(2, queue.Snapshot().Items.Length);
    }

    [Fact]
    public void RepeatOneReplaysTheSelectedQueueEntryAfterManualNavigation()
    {
        var queue = new PlaybackQueue();
        var track = new Track { Id = new MusicItemId("local", "song"), Title = "Song" };
        queue.Replace([track, track]);
        queue.SetMode(PlaybackMode.RepeatOne);

        var entries = queue.Items;
        Assert.Equal(entries[0], Assert.Single(queue.GetNextCandidates()));
        Assert.Equal(entries[1], queue.MoveNext());
        Assert.Equal(entries[1], Assert.Single(queue.GetNextCandidates()));
        Assert.Equal(entries[0], queue.MovePrevious());
        Assert.Equal(entries[0], Assert.Single(queue.GetNextCandidates()));
    }
}
