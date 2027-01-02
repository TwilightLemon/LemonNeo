namespace LemonNeo.Desktop.Config;

public enum PlaylistGrouping { Manual, Source, Folder }
public enum TrackSort { Manual, Newest, Oldest, Title, Artist, Album, Duration }

public sealed record LibraryPreferences
{
    public string? PreferredDiscoveryProviderId { get; init; }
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

    // Only permute slots belonging to the visible group. Other groups may be interleaved in manual order.
    internal static Guid[] ReorderGroup(Guid[] order, IReadOnlySet<Guid> members, Guid source, Guid target, bool after)
    {
        var group = order.Where(members.Contains).ToList();
        if (!group.Remove(source)) return order;
        var destination = group.IndexOf(target);
        if (destination < 0) return order;
        group.Insert(destination + (after ? 1 : 0), source);
        var index = 0;
        return order.Select(id => members.Contains(id) ? group[index++] : id).ToArray();
    }

    public Guid? FavoritePlaylistId { get; init; }
    public Guid[] RecentPlaylists { get; init; } = [];

    public LibraryPreferences Remember(IEnumerable<Guid> targets) => this with
    {
        RecentPlaylists = targets.Concat(RecentPlaylists).Distinct().Take(5).ToArray()
    };

    public bool InsertAtStart { get; init; }
    public Guid[] PlaylistOrder { get; init; } = [];
    public Dictionary<Guid, TrackSort> PlaylistSortModes { get; init; } = [];

    public TrackSort SortFor(Guid playlistId) =>
        PlaylistSortModes.TryGetValue(playlistId, out var sort) && Enum.IsDefined(sort) ? sort : TrackSort.Manual;

    public LibraryPreferences WithSort(Guid playlistId, TrackSort sort)
    {
        var normalized = Enum.IsDefined(sort) ? sort : TrackSort.Manual;
        var hasSort = PlaylistSortModes.TryGetValue(playlistId, out var current);
        if (normalized == TrackSort.Manual ? !hasSort : hasSort && current == normalized) return this;
        var modes = new Dictionary<Guid, TrackSort>(PlaylistSortModes);
        if (normalized == TrackSort.Manual) modes.Remove(playlistId);
        else modes[playlistId] = normalized;
        return this with { PlaylistSortModes = modes };
    }
}
