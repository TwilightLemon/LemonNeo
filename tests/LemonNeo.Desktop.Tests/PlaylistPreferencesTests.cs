using LemonNeo.Desktop.Config;
using Xunit;

namespace LemonNeo.Desktop.Tests;

public class PlaylistPreferencesTests
{
    [Fact]
    public void RecentDestinationsMoveToFrontAndStayUniqueAndBounded()
    {
        var ids = Enumerable.Range(0, 6).Select(_ => Guid.NewGuid()).ToArray();
        var p = new LibraryPreferences { FavoritePlaylistId = ids[2] }.Remember(ids).Remember([ids[4], ids[5]]);
        Assert.Equal(new[] { ids[4], ids[5], ids[0], ids[1], ids[2] }, p.RecentPlaylists);
        Assert.Equal(ids[2], p.FavoritePlaylistId);
    }
}
