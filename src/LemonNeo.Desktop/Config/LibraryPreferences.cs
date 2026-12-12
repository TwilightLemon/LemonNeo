namespace LemonNeo.Desktop.Config;

public sealed record LibraryPreferences
{
    public Guid? FavoritePlaylistId { get; init; }
    public Guid[] RecentPlaylists { get; init; } = [];

    public LibraryPreferences Remember(IEnumerable<Guid> targets) => this with
    {
        RecentPlaylists = targets.Concat(RecentPlaylists).Distinct().Take(5).ToArray()
    };

    public bool InsertAtStart { get; init; }
    public Guid[] PlaylistOrder { get; init; } = [];
}