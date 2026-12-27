namespace LemonNeo.Desktop.Services;

public static class DesktopRoutes
{
    public const string Library = "Library",
        Discovery = "Discovery",
        Search = "Search",
        Album = "AlbumDetail",
        Playlist = "PlaylistDetail",
        Artist = "ArtistDetail",
        Accounts = "Accounts",
        Online = "Online",
        Queue = "Queue",
        Lyrics = "Lyrics",
        Editor = "Editor",
        Tools = "Tools",
        Settings = "Settings";

    public static IReadOnlyList<string> All { get; } =
        [Library, Search, Accounts, Online, Queue, Lyrics, Editor, Tools, Settings];
}
