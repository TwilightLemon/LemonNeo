using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Config;
using LemonNeo.Desktop.ViewModels.Library;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public class PlaylistPreferencesTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void GroupReorderOnlyMovesMembersInTheirOriginalSlots(bool after)
    {
        var ids = Enumerable.Range(0, 5).Select(_ => Guid.NewGuid()).ToArray();
        var group = new HashSet<Guid> { ids[0], ids[2], ids[4] };
        var result = LibraryPreferences.ReorderGroup(ids, group, ids[0], ids[4], after);
        Assert.Equal(after
            ? new[] { ids[2], ids[1], ids[4], ids[3], ids[0] }
            : new[] { ids[2], ids[1], ids[0], ids[3], ids[4] }, result);
        Assert.Equal(ids, LibraryPreferences.ReorderGroup(result, group, ids[0], ids[2], false));
    }

    [Fact]
    public void GroupReorderIgnoresForeignOrMissingEntriesAndSelfDrops()
    {
        var ids = Enumerable.Range(0, 4).Select(_ => Guid.NewGuid()).ToArray();
        var group = ids.Take(3).ToHashSet();
        Assert.Equal(ids, LibraryPreferences.ReorderGroup(ids, group, ids[0], ids[3], false));
        Assert.Equal(ids, LibraryPreferences.ReorderGroup(ids, group, ids[3], ids[0], true));
        Assert.Equal(ids, LibraryPreferences.ReorderGroup(ids, group, ids[0], ids[0], true));
        Assert.Equal(ids, LibraryPreferences.ReorderGroup(ids, group, Guid.NewGuid(), ids[0], false));
    }

    [Fact]
    public void FolderAssignmentsAreIndependentAndNormalizeNestedPaths()
    {
        var id = Guid.NewGuid();
        var original = new LibraryPreferences();
        var changed = original.WithFolder(id, "  Travel / / Car / ");
        Assert.Empty(original.PlaylistFolders);
        Assert.Equal("Travel / Car", changed.PlaylistFolders[id]);
        Assert.Equal(PlaylistGrouping.Folder, changed.Grouping);
        Assert.Empty(changed.WithFolder(id, "").PlaylistFolders);
    }

    [Theory]
    [InlineData(TrackSort.Manual, "BAC")]
    [InlineData(TrackSort.Newest, "CBA")]
    [InlineData(TrackSort.Oldest, "ABC")]
    [InlineData(TrackSort.Title, "ABC")]
    [InlineData(TrackSort.Artist, "CBA")]
    [InlineData(TrackSort.Album, "BAC")]
    [InlineData(TrackSort.Duration, "ABC")]
    public void SortingLeavesSourceIntactAndKeepsManualOrderOnTies(TrackSort sort, string expected)
    {
        PlaylistItem Item(string name, int day, string key, string artist, int? seconds) => new()
        {
            AddedAt = DateTimeOffset.UnixEpoch.AddDays(day), SortKey = key,
            Track = new Track { Title = name, Id = new("test", name), Artists = [new ArtistRef { Name = artist }],
                Duration = seconds is { } duration ? TimeSpan.FromSeconds(duration) : null }
        };
        var p = new Playlist { Name = "test", Items = [Item("A", 1, "20", "Z", 5),
            Item("B", 2, "10", "Y", 6), Item("C", 3, "30", "X", null)] };
        Assert.Equal(expected, string.Concat(TrackSorting.Order(p, sort).Select(i => i.Track.Title)));
        Assert.Equal(["20", "10", "30"], p.Items.Select(i => i.SortKey));
    }

    [Fact]
    public void RecentDestinationsMoveToFrontAndStayUniqueAndBounded()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var p = new LibraryPreferences { FavoritePlaylistId = ids[2] }.Remember(ids).Remember([ids[4], ids[5]]);
        Assert.Equal(new[] { ids[4], ids[5], ids[0], ids[1], ids[2] }, p.RecentPlaylists);
        Assert.Equal(ids[2], p.FavoritePlaylistId);
    }
}
