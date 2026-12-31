using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Core.Library;

public sealed class Playlist
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public required string Name { get; set; }
    public bool IsDefaultImportPlaylist { get; set; }
    public string? Description { get; set; }
    public Uri? ArtworkUri { get; set; }
    public DecodeProfile? DecodeProfile { get; set; }
    public List<PlaylistItem> Items { get; init; } = [];
    public DateTimeOffset CreatedAt { get; init; } = DateTimeOffset.UtcNow;
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}

public sealed class PlaylistItem
{
    public Guid Id { get; init; } = Guid.NewGuid();
    public DecodeProfile? DecodeProfile { get; set; }
    public required Track Track { get; set; }
    public required string SortKey { get; set; }
    public DateTimeOffset AddedAt { get; init; } = DateTimeOffset.UtcNow;
    public bool HasMetadataOverride { get; set; }
}

public enum PlaylistSourceKind { Provider, Folder }

public sealed record PlaylistMirror
{
    public required Guid PlaylistId { get; init; }
    public PlaylistSourceKind SourceKind { get; init; }
    public string ProviderId { get; init; } = "";
    public string RemotePlaylistId { get; init; } = "";
    public string? AccountId { get; init; }
    public string? DirectoryPath { get; init; }
    public bool Recursive { get; init; } = true;
    public bool IsPaused { get; init; }
    public DateTimeOffset? LastSynchronizedAt { get; init; }
    public string? LastError { get; init; }
    public string? ContentFingerprint { get; init; }
    /// <summary>Source entry identity in manual order, from the same read as the revision.</summary>
    public IReadOnlyList<string>? EntryKeys { get; init; }
    public string? OrderRevision { get; init; }
    /// <summary>Locally appended items awaiting the provider's assigned IDs and insertion positions.</summary>
    public IReadOnlyList<Guid>? PendingAdditions { get; init; }
    /// <summary>An owned online playlist can be edited in LemonNeo and written back to its provider.</summary>
    public bool IsEditable { get; init; }
    /// <summary>Personal likes allow track changes but never remote rename or deletion.</summary>
    public bool IsFavorites { get; init; }
}

public sealed class MusicLibrary
{
    public int FormatVersion { get; init; } = 1;
    public List<Playlist> Playlists { get; init; } = [];
    public List<PlaylistMirror> Mirrors { get; init; } = [];
    public bool IsPlaylistSyncPaused { get; set; }
    public DateTimeOffset UpdatedAt { get; set; } = DateTimeOffset.UtcNow;
}
