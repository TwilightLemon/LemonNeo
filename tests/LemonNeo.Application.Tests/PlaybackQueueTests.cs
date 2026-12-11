using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaybackQueueTests
{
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
