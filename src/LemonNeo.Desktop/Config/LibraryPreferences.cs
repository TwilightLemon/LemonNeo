namespace LemonNeo.Desktop.Config;

public enum PlaylistGrouping { Manual, Source, Folder }

public sealed record LibraryPreferences
{
    public Guid[] PinnedPlaylists { get; init; } = [];
    public PlaylistGrouping Grouping { get; init; }
    public Dictionary<Guid, string> PlaylistFolders { get; init; } = [];

    public static string FolderPath(string path) => string.Join(" / ",
        path.Split('/', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries));

    public LibraryPreferences WithFolder(Guid id, string path)
    {
        var folders = new Dictionary<Guid, string>(PlaylistFolders);
        var normalized = FolderPath(path);
        if (normalized.Length == 0) folders.Remove(id);
        else folders[id] = normalized;
        return this with { PlaylistFolders = folders, Grouping = PlaylistGrouping.Folder };
    }

    public Guid? FavoritePlaylistId { get; init; }
    public Guid[] RecentPlaylists { get; init; } = [];

    public LibraryPreferences Remember(IEnumerable<Guid> targets) => this with
    {
        RecentPlaylists = targets.Concat(RecentPlaylists).Distinct().Take(5).ToArray()
    };

    public bool InsertAtStart { get; init; }
    public Guid[] PlaylistOrder { get; init; } = [];
}