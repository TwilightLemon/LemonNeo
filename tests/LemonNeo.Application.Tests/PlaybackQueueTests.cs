using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaybackQueueTests
{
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
