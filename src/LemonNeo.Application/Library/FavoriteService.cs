using LemonNeo.Application.Playback;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

public enum FavoriteStatus { NoTarget, Unavailable, NotFavorite, Favorite, Ambiguous }

public sealed record FavoriteState(FavoriteStatus Status, Playlist? Target, IReadOnlyList<PlaylistItem> Members)
{
    public bool IsFavorite => Members.Count != 0;
}

/// <summary>Capture the song and its actual playing identity together, before opening menus or awaiting IO.</summary>
public sealed record FavoriteRequest(Track Track, ExternalMusicIdentity? Preferred = null)
{
    public static FavoriteRequest? FromPlayback(PlaybackSessionSnapshot snapshot)
    {
        if (snapshot.CurrentTrack is not { } track) return null;
        if (snapshot.SourceDetails is not { } source) return new(track);
        var identity = source.Identity;
        if (identity is null || !identity.Ids.Contains(source.SourceId))
            identity = new ExternalMusicIdentity([source.SourceId]);
        return new(track, identity);
    }
}

public sealed record FavoriteChange(PlaylistEditOutcome Outcome, bool Removed, bool Created = false);

/// <summary>The desktop stores a single target ID. This service owns the membership and toggle decisions.</summary>
public sealed class FavoriteService(LibraryService library, PlaylistService playlists,
    PlaylistSyncService sync, PlaylistEditingService editing)
{
    public Playlist? Target(Guid? targetId) => targetId is { } id && sync.CanEditMembership(id)
        ? library.Current.Playlists.FirstOrDefault(p => p.Id == id) : null;

    public int CountMatches(Playlist playlist, IReadOnlyList<Track> incoming)
    {
        var index = new TrackIdentity.Index(incoming, sync.MembershipProvider(playlist.Id));
        return playlist.Items.Count(item => index.Contains(item.Track));
    }

    public FavoriteState Inspect(Guid? targetId, Track track)
    {
        if (targetId is not { } id) return new(FavoriteStatus.NoTarget, null, []);
        var target = library.Current.Playlists.FirstOrDefault(p => p.Id == id);
        if (target is null) return new(FavoriteStatus.NoTarget, null, []);
        if (!sync.CanEditMembership(id)) return new(FavoriteStatus.Unavailable, target, []);
        var matches = TrackIdentity.FindMembers(target, track, sync.MembershipProvider(id));
        return new(matches.Count switch
        {
            0 => FavoriteStatus.NotFavorite,
            1 => FavoriteStatus.Favorite,
            _ => FavoriteStatus.Ambiguous
        }, target, matches);
    }

    public async Task<FavoriteChange?> ChangeAsync(FavoriteState state, FavoriteRequest request, bool? add,
        string defaultName, bool insertAtStart, Func<IReadOnlyList<PlaylistItem>, Task<Guid?>>? chooseMember,
        Func<Playlist?, Track, Task<bool>>? confirmLocalAdd, CancellationToken ct)
    {
        if (state.Status == FavoriteStatus.Unavailable || add == state.IsFavorite) return null;
        var target = state.Target;
        if (target is null)
        {
            if (add.HasValue) return null; // A menu action must never create a new target.
            if (confirmLocalAdd is not null && !await confirmLocalAdd(null, request.Track)) return null;
            using var lease = await sync.AcquireLibraryChangeAsync(ct);
            var created = playlists.Create(defaultName);
            try
            {
                playlists.Add(created.Id, request.Track);
                await library.SaveAsync(ct);
            }
            catch
            {
                playlists.Delete(created.Id);
                throw;
            }
            return new(new(true, created, Modified: 1), Removed: false, Created: true);
        }

        if (state.IsFavorite)
        {
            Guid? selected = state.Members.Count == 1 ? state.Members[0].Id :
                chooseMember is null ? null : await chooseMember(state.Members);
            if (selected is not { } id || !state.Members.Any(item => item.Id == id)) return null;
            if (!Inspect(target.Id, request.Track).Members.Any(item => item.Id == id)) return null;
            return new(await editing.RemoveItemsAsync(target.Id, [id], ct), Removed: true);
        }

        if (sync.GetMirror(target.Id) is not null)
            return new(await editing.AddTracksAsync(target.Id, [request.Track], ct, request.Preferred), Removed: false);

        if (confirmLocalAdd is not null && !await confirmLocalAdd(target, request.Track)) return null;
        using var localLease = await sync.AcquireLibraryChangeAsync(ct);
        if (Inspect(target.Id, request.Track).Status != FavoriteStatus.NotFavorite) return null;
        var added = playlists.AddRange(target.Id, [request.Track], insertAtStart).Single();
        try { await library.SaveAsync(ct); }
        catch
        {
            playlists.Remove(target.Id, added.Id);
            throw;
        }
        return new(new(true, target, Modified: 1), Removed: false);
    }
}
