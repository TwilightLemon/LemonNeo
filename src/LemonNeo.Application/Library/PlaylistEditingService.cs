using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

/// <summary>Plans membership writes against a stable mirror and verifies the subsequent sync.</summary>
public sealed class PlaylistEditingService(PlaylistSyncService sync, LibraryService library,
    PlaylistService playlists, PlaylistRecordingResolver resolver)
{
    public async Task<PlaylistEditOutcome> AddTracksAsync(Guid playlistId, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default, ExternalMusicIdentity? preferred = null)
    {
        using var lease = await sync.AcquireLibraryChangeAsync(cancellationToken);
        var context = sync.RequireEditable(playlistId, membership: true);
        var provider = context.Provider;
        var playlist = context.Playlist;
        var known = new TrackIdentity.Index(playlist.Items.Select(item => item.Track), provider);
        var linked = new List<(Track Source, MusicItemId Native)>();
        var pending = new List<(Track Source, ExternalMusicIdentity Recording)>();
        var unique = new TrackIdentity.PendingRecordings(provider);
        var additions = new List<ExternalMusicIdentity>();
        foreach (var track in tracks.DistinctBy(track => track.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            // Keep the actual matching member (possibly the second identity), not the first candidate.
            var existing = known.Find(track).Take(2).ToArray();
            if (existing.Length > 0)
            {
                if (existing.Length == 1) linked.Add((track, existing[0]));
                continue;
            }
            var recording = await resolver.ResolveAsync(provider, playlist, track,
                tracks.Count == 1 ? preferred : null, cancellationToken);
            pending.Add((track, recording));
            if (!known.Find(recording).Any() && unique.TryAdd(recording)) additions.Add(recording);
        }

        var outcome = new PlaylistEditOutcome(true, playlist);
        if (additions.Count > 0)
        {
            await provider.AddTracksAsync(context.AccountId, context.Mirror.RemotePlaylistId, additions, cancellationToken);
            outcome = await sync.RefreshAsync(playlistId, cancellationToken, additions.Count);
        }
        if (!outcome.LocalRefreshed) return outcome;
        if (pending.Count > 0)
        {
            var refreshed = new TrackIdentity.Index(playlist.Items.Select(item => item.Track), provider);
            foreach (var (source, recording) in pending)
            {
                var matches = refreshed.Find(recording).Take(2).ToArray();
                if (matches.Length == 0) return outcome with { LocalRefreshed = false };
                if (matches.Length == 1) linked.Add((source, matches[0]));
            }
        }
        await RememberAliasesAsync(playlist, linked, cancellationToken);
        return outcome;
    }

    public async Task<PlaylistEditOutcome> RemoveItemsAsync(Guid playlistId, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        using var lease = await sync.AcquireLibraryChangeAsync(cancellationToken);
        if (sync.GetMirror(playlistId) is null)
        {
            var local = playlists.GetRequired(playlistId);
            var selected = itemIds.ToHashSet();
            var count = local.Items.Count(item => selected.Contains(item.Id));
            await playlists.RemoveItemsAsync(playlistId, selected, cancellationToken);
            return new PlaylistEditOutcome(true, local, Modified: count);
        }
        var context = sync.RequireEditable(playlistId, membership: true);
        var ids = itemIds.ToHashSet();
        var removed = context.Playlist.Items.Where(item => ids.Contains(item.Id)).Select(item => item.Track).ToArray();
        if (removed.Length == 0) return new PlaylistEditOutcome(true, context.Playlist);
        // The write contract addresses recordings. It cannot distinguish two remote occurrences of one ID.
        var selectedIds = removed.Select(track => track.Id).ToHashSet();
        if (context.Playlist.Items.Any(item => !ids.Contains(item.Id) && selectedIds.Contains(item.Track.Id)))
            throw new ProviderException("This remote playlist cannot remove only one occurrence of the same recording.");
        var recordings = removed.Select(track => PlaylistRecordingResolver.ForMember(context.Provider, track))
            .Distinct().ToArray();
        await context.Provider.RemoveTracksAsync(context.AccountId, context.Mirror.RemotePlaylistId, recordings, cancellationToken);
        var outcome = await sync.RefreshAsync(playlistId, cancellationToken, removed.Length);
        if (outcome.LocalRefreshed && context.Playlist.Items.Any(item => ids.Contains(item.Id)))
            return outcome with { LocalRefreshed = false };
        return outcome;
    }

    // Keep the original recording identity beside the provider-native entry so cross-service favorites
    // (and later removals) can find the local mirror item. Provider sync preserves these extra groups.
    private async Task RememberAliasesAsync(Playlist playlist, IReadOnlyList<(Track Source, MusicItemId Native)> pairs,
        CancellationToken cancellationToken)
    {
        if (pairs.All(pair => pair.Source.Id.ProviderId.Equals(pair.Native.ProviderId, StringComparison.OrdinalIgnoreCase)))
            return;
        var changed = false;
        using (library.BeginMutation())
        {
            var members = playlist.Items.ToLookup(item => item.Track.Id);
            foreach (var (source, native) in pairs)
            {
                if (source.Id.ProviderId.Equals(native.ProviderId, StringComparison.OrdinalIgnoreCase)) continue;
                var aliases = TrackIdentity.Aliases(source);
                foreach (var item in members[native])
                {
                    var groups = item.Track.ExternalIdentities.ToList();
                    var updated = false;
                    foreach (var alias in aliases)
                    {
                        if (groups.Contains(alias)) continue;
                        groups.Add(alias);
                        updated = true;
                    }
                    if (!updated) continue;
                    item.Track = item.Track with { ExternalIdentities = groups };
                    changed = true;
                }
            }
            if (changed)
            {
                playlist.UpdatedAt = DateTimeOffset.UtcNow;
                library.Touch(playlist.Id);
            }
        }
        if (changed) await library.SaveAsync(cancellationToken);
    }
}
