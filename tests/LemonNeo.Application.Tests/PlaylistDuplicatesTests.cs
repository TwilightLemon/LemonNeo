using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Application.Tests;

public class PlaylistDuplicatesTests
{
    private static Track Song(string id) => new()
    {
        Id = new("test", id), Title = "Hello", Artists = [new ArtistRef { Name = "A" }],
        Duration = TimeSpan.FromSeconds(180)
    };

    [Fact]
    public void SeparatesVersionsAndDoesNotTreatAlbumIdsAsSongIds()
    {
        var original = Song("1") with { ExternalIds = [new("qq", "1", "song-id"), new("qq", "2", "album-id")] };
        var live = Song("4") with { Title = "Hello (Live)", ExternalIds = [new("qq", "2", "album-id")] };
        var matches = PlaylistDuplicates.Incoming([original],
            [original, Song("2") with { ExternalIds = [new("QQ", "1", "song-id")] },
                Song("3") with { Title = "HELLO!", Duration = TimeSpan.FromSeconds(182) }, live, live]);
        Assert.Equal(new[] { DuplicateKind.Native, DuplicateKind.External, DuplicateKind.Similar, DuplicateKind.Native },
            matches.Select(m => m.Kind));
        Assert.Equal(4, matches.Last().Index);
    }

    [Fact]
    public void ExactCopiesOfSimilarVersionsAreStillIdentified()
    {
        var other = Song("other");
        var matches = PlaylistDuplicates.Incoming([Song("original")], [other, other]);
        Assert.Equal([DuplicateKind.Similar, DuplicateKind.Native], matches.Select(m => m.Kind));
        Assert.Same(other, matches[1].Existing);
    }

    [Theory]
    [InlineData(KeepTrack.Oldest, 1)]
    [InlineData(KeepTrack.Newest, 0)]
    [InlineData(KeepTrack.Richest, 0)]
    public void ReviewReturnsOnlyDiscardableIndices(KeepTrack strategy, int index)
    {
        var playlist = new Playlist
        {
            Name = "list", Items =
            [
                new() { Track = Song("a"), SortKey = "2", AddedAt = DateTimeOffset.UnixEpoch },
                new() { Track = Song("a") with { ExternalIds = [new("qq","1","song-id")] }, SortKey = "1" }
            ]
        };
        Assert.Equal(index, Assert.Single(PlaylistDuplicates.Review(playlist, strategy)).Index);
    }
}
