using System.Globalization;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

/// <summary>Plans writes against a stable mirror and applies acknowledged edits locally.</summary>
public sealed class PlaylistEditingService(PlaylistSyncService sync, LibraryService library,
    PlaylistService playlists, PlaylistRecordingResolver resolver)
{
    public async Task<PlaylistEditOutcome> SaveLocalOrderAsync(Guid playlistId, IReadOnlyList<Guid> original,
        IReadOnlyList<Guid> target, CancellationToken cancellationToken = default)
    {
        using var lease = await sync.AcquireLibraryChangeAsync(cancellationToken);
        var playlist = playlists.GetRequired(playlistId);
        if (!CurrentOrder(playlist).SequenceEqual(original))
            throw new InvalidOperationException("The playlist changed. Refresh and try again.");
        if (original.SequenceEqual(target)) return new(true, playlist);
        playlists.SaveOrder(playlistId, target);
        try { await library.SaveAsync(cancellationToken); }
        catch
        {
            playlists.SaveOrder(playlistId, original);
            throw;
        }
        return new(true, playlist, Modified: 1);
    }

    private static IEnumerable<Guid> CurrentOrder(Playlist playlist) =>
        playlist.Items.OrderBy(item => FractionalPlaylistOrderingService.Parse(item.SortKey))
            .ThenBy(item => item.Id).Select(item => item.Id);

    public async Task<PlaylistEditOutcome> SaveOnlineOrderAsync(Guid playlistId, IReadOnlyList<Guid> original,
        IReadOnlyList<Guid> target, CancellationToken cancellationToken = default)
    {
        using var lease = await sync.AcquireLibraryChangeAsync(cancellationToken);
        var context = sync.RequireEditable(playlistId, membership: true);
        var pending = context.Mirror.PendingAdditions?.ToHashSet();
        // Mirrors imported before entry keys were stored need one complete read before the first drag.
        if (context.Mirror.EntryKeys is null || context.Mirror.LastError is not null)
        {
            var read = await sync.RefreshAsync(playlistId, cancellationToken);
            if (!read.LocalRefreshed) throw new ProviderException(read.Error ?? "Could not refresh the playlist.");
            context = sync.RequireEditable(playlistId, membership: true);
        }
        var keys = context.Mirror.EntryKeys ??
            throw new ProviderException("The service cannot distinguish all entries in this playlist.");
        var current = CurrentOrder(context.Playlist).ToArray();
        // Some services prepend new songs. Accept only insertion-position differences for our
        // own additions, never a concurrent change to the old members or their relative order.
        var sameOrder = original.SequenceEqual(current) || pending is not null &&
            original.Count == current.Length && current.ToHashSet().SetEquals(original) &&
            original.Where(id => !pending.Contains(id)).SequenceEqual(current.Where(id => !pending.Contains(id)));
        if (!sameOrder || keys.Count != current.Length ||
            target.Count != current.Length || !current.ToHashSet().SetEquals(target))
            throw new ProviderException("The playlist changed. Refresh and try again.");

        var lookup = current.Zip(keys).ToDictionary(pair => pair.First, pair => pair.Second);
        var change = new PlaylistOrderChange(new(keys, context.Mirror.OrderRevision), target.Select(id => lookup[id]).ToArray());
        if (change.IsNoOp) return new(true, context.Playlist);
        var result = await context.Provider.ReorderTracksAsync(context.AccountId, context.Mirror.RemotePlaylistId,
            change, cancellationToken);
        if (result == PlaylistReorderResult.ReadOnly) return new(false, context.Playlist, OrderReadOnly: true);
        if (result == PlaylistReorderResult.Accepted)
        {
            var items = context.Playlist.Items.ToDictionary(item => item.Id);
            var ordered = target.Select(id => items[id]).ToArray();
            return await sync.CommitEditAsync(context.Mirror, context.Playlist, change.OrderedEntryKeys, 1, playlist =>
            {
                for (var i = 0; i < ordered.Length; i++)
                    ordered[i].SortKey = ((i + 1) * 1000m).ToString(CultureInfo.InvariantCulture);
                playlist.Items.Clear();
                playlist.Items.AddRange(ordered);
            }, orderOnly: true);
        }
        // A cancelled or interrupted write might have reached the server. Only repeat the read.
        var outcome = await sync.RefreshAsync(playlistId, CancellationToken.None);
        if (result == PlaylistReorderResult.Conflict)
            throw new ProviderException("The remote playlist changed. Check the latest order and try again.");
        if (!outcome.LocalRefreshed) return outcome with { Succeeded = false };
        var refreshed = sync.GetMirror(playlistId);
        if (refreshed?.EntryKeys is not { } actual || !change.HasTargetOrder(new(actual, refreshed.OrderRevision)))
            throw new ProviderException("The service did not confirm the requested order. The current playlist was reloaded.");
        return outcome with { Modified = 1 };
    }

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
        var nativeTracks = new List<Track>();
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
            if (!known.Find(recording).Any() && unique.TryAdd(recording))
            {
                additions.Add(recording);
                if (track.Id.ProviderId == provider.Id && provider.GetNativePlaylistId(track.Id.RemoteId) is { } native &&
                    recording.Ids.Contains(native))
                    nativeTracks.Add(track);
            }
        }

        var outcome = new PlaylistEditOutcome(true, playlist);
        if (additions.Count > 0)
        {
            await provider.AddTracksAsync(context.AccountId, context.Mirror.RemotePlaylistId, additions, cancellationToken);
            // A foreign recording may map to a different native ID. Only the provider can supply that row.
            if (nativeTracks.Count != additions.Count)
                outcome = await sync.RefreshAsync(playlistId, CancellationToken.None, additions.Count);
            else
            {
                var end = playlist.Items.Select(i => FractionalPlaylistOrderingService.Parse(i.SortKey)).DefaultIfEmpty().Max();
                var added = nativeTracks.Select((track, i) => new PlaylistItem
                {
                    Track = track, SortKey = (end + (i + 1) * 1000m).ToString(CultureInfo.InvariantCulture)
                }).ToArray();
                PlaylistService.RestoreSyncedPreferences(playlist, added);
                // Library and file IDs may be assigned only after insertion. Resolve them on the next sync.
                outcome = await sync.CommitEditAsync(context.Mirror, playlist, null, added.Length,
                    local => local.Items.AddRange(added), added.Select(item => item.Id).ToArray());
            }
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
        var keys = context.Mirror.EntryKeys;
        if (keys is not null)
            keys = context.Playlist.Items.OrderBy(item => FractionalPlaylistOrderingService.Parse(item.SortKey))
                .ThenBy(item => item.Id).Zip(keys).Where(pair => !ids.Contains(pair.First.Id))
                .Select(pair => pair.Second).ToArray();
        return await sync.CommitEditAsync(context.Mirror, context.Playlist, keys, removed.Length,
            playlist => playlist.Items.RemoveAll(item => ids.Contains(item.Id)));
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
