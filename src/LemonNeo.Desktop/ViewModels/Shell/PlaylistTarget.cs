using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Library;

namespace LemonNeo.Desktop.ViewModels.Shell;

/// <summary>A playlist that can receive tracks. Unlinked online targets have no local Playlist yet.</summary>
public sealed record PlaylistTarget(Playlist? Playlist, bool IsOnline, string? ProviderId = null,
    RemotePlaylistSummary? Remote = null, string? AccountId = null)
{
    public Guid? Id => Playlist?.Id;
    public string Name => Playlist?.Name ?? Remote?.Name ?? "";
}
