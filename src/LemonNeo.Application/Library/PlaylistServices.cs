using System.Globalization;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

public sealed class FractionalPlaylistOrderingService : IPlaylistOrderingService
{
    private const decimal Step = 1000m;
    private const decimal MinimumGap = 0.000001m;

    public string GetKeyForEnd(IReadOnlyCollection<PlaylistItem> items)
    {
        var last = items.Count == 0
            ? 0m
            : items.Max(item => Parse(item.SortKey));
        return Format(last + Step);
    }

    public string GetKeyBetween(PlaylistItem? before, PlaylistItem? after)
    {
        var lower = before is null ? 0m : Parse(before.SortKey);
        var upper = after is null ? lower + Step * 2 : Parse(after.SortKey);
        if (upper - lower <= MinimumGap)
            throw new InvalidOperationException(
                "The playlist must be normalized before inserting between these items.");

        return Format((lower + upper) / 2m);
    }

    public void Normalize(Playlist playlist)
    {
        var index = 1;
        foreach (var item in playlist.Items.OrderBy(item => Parse(item.SortKey)).ThenBy(item => item.Id))
            item.SortKey = Format(Step * index++);
    }

    public static decimal Parse(string value)
    {
        return decimal.Parse(value, CultureInfo.InvariantCulture);
    }

    private static string Format(decimal value)
    {
        return value.ToString("0.######", CultureInfo.InvariantCulture);
    }
}

public sealed partial class PlaylistService(
    LibraryService library,
    IPlaylistOrderingService ordering)
{
    public Playlist? DefaultImportPlaylist => library.Current.Playlists.FirstOrDefault(playlist =>
        playlist.IsDefaultImportPlaylist && !IsReadOnly(playlist.Id));

    public Playlist GetOrCreateDefaultImportPlaylist(string name)
    {
        using var mutation = library.BeginMutation();
        if (DefaultImportPlaylist is { } existing) return existing;
        var playlist = Create(name);
        playlist.IsDefaultImportPlaylist = true;
        return playlist;
    }

    public Playlist Create(string name, string? description = null, Uri? artworkUri = null)
    {
        using var mutation = library.BeginMutation();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var playlist = new Playlist { Name = name.Trim(), Description = description, ArtworkUri = artworkUri };
        library.Current.Playlists.Add(playlist);
        library.Touch(playlist.Id);
        return playlist;
    }

    public PlaylistItem Add(Guid playlistId, Track track)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        ValidateTrack(track);
        var playlist = GetRequired(playlistId);
        var item = new PlaylistItem
        {
            Track = InheritPreference(playlist, track),
            SortKey = ordering.GetKeyForEnd(playlist.Items)
        };
        playlist.Items.Add(item);
        playlist.UpdatedAt = DateTimeOffset.UtcNow;
        library.Touch(playlist.Id);
        return item;
    }

    public bool Remove(Guid playlistId, Guid itemId)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        var playlist = GetRequired(playlistId);
        var removed = playlist.Items.RemoveAll(item => item.Id == itemId) > 0;
        if (removed)
        {
            playlist.UpdatedAt = DateTimeOffset.UtcNow;
            library.Touch(playlist.Id);
        }

        return removed;
    }

    public IReadOnlyList<PlaylistItem> AddRange(Guid playlistId, IEnumerable<Track> tracks, bool insertAtStart = false) =>
        InsertRange(playlistId, tracks, null, after: !insertAtStart);

    /// <summary>Inserts relative to an item in playback order, or at the start/end when no item is specified.</summary>
    public IReadOnlyList<PlaylistItem> InsertRange(Guid playlistId, IEnumerable<Track> tracks, Guid? targetId, bool after)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        var values = tracks.ToArray();
        foreach (var track in values) ValidateTrack(track);
        var playlist = GetRequired(playlistId);
        var existing = playlist.Items.OrderBy(item => FractionalPlaylistOrderingService.Parse(item.SortKey))
            .ThenBy(item => item.Id).ToList();
        var index = after ? existing.Count : 0;
        if (targetId is { } id)
        {
            var target = GetItemRequired(playlistId, id);
            index = existing.IndexOf(target) + (after ? 1 : 0);
        }
        var preferences = PreferredTracks(playlist);
        var added = values.Select(track => new PlaylistItem
        {
            Track = InheritPreference(track, preferences.GetValueOrDefault(track.Id)), SortKey = "0"
        }).ToArray();
        if (added.Length == 0) return added;
        playlist.Items.AddRange(added);
        existing.InsertRange(index, added);
        SetOrder(playlist, existing);
        return added;
    }

    public async Task TransferAsync(Guid sourceId, Guid destinationId, IReadOnlyList<Guid> ids, bool atStart,
        CancellationToken cancellationToken = default)
    {
        if (sourceId == destinationId || ids.Count == 0) return;
        EnsureEditable(sourceId);
        EnsureEditable(destinationId);
        var source = GetRequired(sourceId);
        var destination = GetRequired(destinationId);
        var original = source.Items.ToArray();
        var keys = original.Concat(destination.Items).ToDictionary(i => i, i => i.SortKey);
        var moving = ids.Distinct().Select(id => GetItemRequired(sourceId, id)).ToArray();
        var originals = moving.ToDictionary(i => i, i => i.Track);
        var retained = destination.Items.OrderBy(i => FractionalPlaylistOrderingService.Parse(i.SortKey))
            .ThenBy(i => i.Id).ToArray();
        var selected = moving.ToHashSet();
        using (library.BeginMutation())
        {
            source.Items.RemoveAll(selected.Contains);
            var preferences = PreferredTracks(destination);
            foreach (var item in moving)
                item.Track = InheritPreference(item.Track, preferences.GetValueOrDefault(item.Track.Id));
            destination.Items.AddRange(moving);
            SetOrder(destination, atStart ? moving.Concat(retained) : retained.Concat(moving));
            Touch(source);
        }
        try { await library.SaveAsync(cancellationToken); }
        catch
        {
            using var mutation = library.BeginMutation();
            destination.Items.RemoveAll(selected.Contains);
            foreach (var item in moving) item.Track = originals[item];
            source.Items.AddRange(moving);
            foreach (var (entry, key) in keys) entry.SortKey = key;
            Touch(source);
            Touch(destination);
            throw;
        }
    }

    public void Reorder(Guid playlistId, IReadOnlyCollection<Guid> itemIds, Guid targetId, bool after)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        var playlist = GetRequired(playlistId);
        var items = playlist.Items.OrderBy(item => FractionalPlaylistOrderingService.Parse(item.SortKey))
            .ThenBy(item => item.Id).ToList();
        var moving = items.Where(item => itemIds.Contains(item.Id)).ToArray();
        if (moving.Length != itemIds.Distinct().Count()) throw new ArgumentException("A playlist item was not found.");
        var target = GetItemRequired(playlistId, targetId);
        if (moving.Length == 0 || moving.Contains(target)) return;
        items.RemoveAll(item => itemIds.Contains(item.Id));
        items.InsertRange(items.IndexOf(target) + (after ? 1 : 0), moving);
        SetOrder(playlist, items);
    }

    public void SaveOrder(Guid playlistId, IReadOnlyList<Guid> ids)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        var playlist = GetRequired(playlistId);
        var items = playlist.Items.ToDictionary(i => i.Id);
        if (ids.Count != items.Count || !items.Keys.ToHashSet().SetEquals(ids))
            throw new ArgumentException("The playlist changed. Refresh and try again.");
        SetOrder(playlist, ids.Select(id => items[id]));
    }

    private void SetOrder(Playlist playlist, IEnumerable<PlaylistItem> items)
    {
        var index = 0;
        foreach (var item in items) item.SortKey = (++index).ToString(CultureInfo.InvariantCulture);
        ordering.Normalize(playlist);
        Touch(playlist);
    }

    public Playlist Update(Guid playlistId, string name, string? description)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var playlist = GetRequired(playlistId);
        playlist.Name = name.Trim();
        playlist.Description = description;
        Touch(playlist);
        return playlist;
    }

    public bool Delete(Guid playlistId)
    {
        using var mutation = library.BeginMutation();
        if (library.Current.Playlists.RemoveAll(playlist => playlist.Id == playlistId) == 0) return false;

        library.Current.Mirrors.RemoveAll(mirror => mirror.PlaylistId == playlistId);
        library.TouchDeleted(playlistId);
        return true;
    }

    public PlaylistItem GetItemRequired(Guid playlistId, Guid itemId)
    {
        return GetRequired(playlistId).Items.FirstOrDefault(item => item.Id == itemId)
               ?? throw new ArgumentException($"Playlist item '{itemId}' was not found.");
    }

    public PlaylistItem UpdateTrack(Guid playlistId, Guid itemId, Track track)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        ValidateTrack(track);
        var playlist = GetRequired(playlistId);
        var item = GetItemRequired(playlistId, itemId);
        ReplaceTrack(playlist, item, track);
        Touch(playlist);
        return item;
    }

    /// <summary>Commit the reviewed occurrences together, only if their snapshots are still current.</summary>
    public async Task<bool> SaveMetadataChangesAsync(Guid playlistId,
        IReadOnlyList<(Guid ItemId, Track Original, Track Updated)> changes, CancellationToken cancellationToken = default)
    {
        if (changes.Count == 0) return true;
        cancellationToken.ThrowIfCancellationRequested();
        var pending = new List<(PlaylistItem Item, Track Original, Track Updated, bool HadOverride)>(changes.Count);
        Playlist? playlist;
        DateTimeOffset before, after, libraryBefore, libraryAfter;
        using (library.BeginMutation())
        {
            playlist = library.Current.Playlists.FirstOrDefault(p => p.Id == playlistId);
            if (playlist is null) return false;
            var entries = playlist.Items.ToDictionary(item => item.Id);
            foreach (var (itemId, original, updated) in changes)
            {
                if (!entries.Remove(itemId, out var item) || !ReferenceEquals(item.Track, original)) return false;
                ValidateTrack(updated);
                if (updated.Id != original.Id) throw new ArgumentException("Track identity changed.");
                foreach (var id in updated.ExternalIds) ValidateExternalId(id);
                pending.Add((item, original, updated, item.HasMetadataOverride));
            }
            // A reviewed batch may also remove a selected source on one duplicate.
            var reset = pending.Where(c => c.Updated.PreferredLyricsId is { } id && !HasId(c.Updated, id))
                .Select(c => c.Updated.Id).ToHashSet();
            if (reset.Count > 0)
            {
                foreach (var item in entries.Values.Where(i => reset.Contains(i.Track.Id)))
                    pending.Add((item, item.Track, item.Track, item.HasMetadataOverride));
                for (var i = 0; i < pending.Count; i++)
                {
                    var change = pending[i];
                    if (reset.Contains(change.Updated.Id))
                        pending[i] = change with { Updated = change.Updated with { PreferredLyricsId = null } };
                }
            }
            var mirrored = IsReadOnly(playlistId);
            foreach (var (item, original, updated, _) in pending)
            {
                item.Track = updated;
                if (mirrored && (original.Title != updated.Title || !original.Artists.SequenceEqual(updated.Artists) ||
                    original.Duration != updated.Duration || original.Album != updated.Album ||
                    original.ArtworkUri != updated.ArtworkUri)) item.HasMetadataOverride = true;
            }
            before = playlist.UpdatedAt;
            libraryBefore = library.Current.UpdatedAt;
            Touch(playlist);
            after = playlist.UpdatedAt;
            libraryAfter = library.Current.UpdatedAt;
        }
        try { await library.SaveAsync(cancellationToken); }
        catch
        {
            using var mutation = library.BeginMutation();
            foreach (var (item, original, updated, hadOverride) in pending)
            {
                if (!ReferenceEquals(item.Track, updated)) continue;
                item.Track = original;
                item.HasMetadataOverride = hadOverride;
            }
            if (playlist.UpdatedAt == after) playlist.UpdatedAt = before;
            if (library.Current.UpdatedAt == libraryAfter) library.Current.UpdatedAt = libraryBefore;
            throw;
        }
        return true;
    }

    /// <summary>Matching can update local metadata while preserving source identity and playlist membership.</summary>
    public PlaylistItem UpdateMetadata(Guid playlistId, Guid itemId, Track track)
    {
        using var mutation = library.BeginMutation();
        ValidateTrack(track);
        var item = GetItemRequired(playlistId, itemId);
        if (track.Id != item.Track.Id)
            throw new ArgumentException("Metadata matching cannot change the source track identity.");
        foreach (var id in track.ExternalIds) ValidateExternalId(id);
        ReplaceTrack(GetRequired(playlistId), item, track);
        if (IsReadOnly(playlistId)) item.HasMetadataOverride = true;
        Touch(GetRequired(playlistId));
        return item;
    }

    public void UpdateExternalIds(Guid playlistId, Guid itemId, IReadOnlyList<ExternalMusicId> ids) =>
        UpdateExternalIdentities(playlistId, itemId, ExternalMusicIdentity.FromFlat(ids));

    public void UpdateExternalIdentities(Guid playlistId, Guid itemId, IReadOnlyList<ExternalMusicIdentity> identities)
    {
        using var mutation = library.BeginMutation();
        foreach (var id in identities.SelectMany(group => group.Ids)) ValidateExternalId(id);
        var item = GetItemRequired(playlistId, itemId);
        ReplaceTrack(GetRequired(playlistId), item, item.Track with { ExternalIdentities = identities });
        Touch(GetRequired(playlistId));
    }

    public void Move(Guid playlistId, Guid itemId, int position)
    {
        using var mutation = library.BeginMutation();
        EnsureEditable(playlistId);
        var playlist = GetRequired(playlistId);
        var item = GetItemRequired(playlistId, itemId);
        if (position < 1 || position > playlist.Items.Count)
            throw new ArgumentOutOfRangeException(nameof(position),
                $"Position must be between 1 and {playlist.Items.Count}.");

        var items = playlist.Items.OrderBy(value => FractionalPlaylistOrderingService.Parse(value.SortKey))
            .ThenBy(value => value.Id).ToList();
        items.Remove(item);
        items.Insert(position - 1, item);
        // Assign temporary distinct keys in the requested order before normalizing.
        for (var index = 0; index < items.Count; index++)
            items[index].SortKey = (index + 1).ToString(CultureInfo.InvariantCulture);

        ordering.Normalize(playlist);
        Touch(playlist);
    }

    public IReadOnlyList<ExternalMusicId> GetExternalIds(Guid playlistId, Guid itemId)
    {
        return GetItemRequired(playlistId, itemId).Track.ExternalIds;
    }

    public void AddExternalId(Guid playlistId, Guid itemId, ExternalMusicId id)
    {
        using var mutation = library.BeginMutation();
        ValidateExternalId(id);
        var item = GetItemRequired(playlistId, itemId);
        if (item.Track.ExternalIds.Any(value => SameScheme(value, id)))
            throw new ArgumentException(
                $"External ID scheme '{id.Namespace}:{id.Kind ?? "-"}' already exists. Use update.");

        EnsureUnambiguous(item.Track, id.Namespace);
        UpdateExternalIdentities(playlistId, itemId, ExternalMusicIdentity.Enrich(item.Track.ExternalIdentities, [id]));
    }

    public void UpdateExternalId(Guid playlistId, Guid itemId, ExternalMusicId id)
    {
        using var mutation = library.BeginMutation();
        ValidateExternalId(id);
        var item = GetItemRequired(playlistId, itemId);
        if (!item.Track.ExternalIds.Any(value => SameScheme(value, id)))
            throw new ArgumentException($"External ID scheme '{id.Namespace}:{id.Kind ?? "-"}' was not found.");

        EnsureUnambiguous(item.Track, id.Namespace);
        UpdateExternalIdentities(playlistId, itemId, item.Track.ExternalIdentities.Select(group =>
            new ExternalMusicIdentity(group.Ids.Select(value => SameScheme(value, id) ? id : value).ToArray())).ToArray());
    }

    public bool RemoveExternalId(Guid playlistId, Guid itemId, string namespaceName, string? kind)
    {
        using var mutation = library.BeginMutation();
        ArgumentException.ThrowIfNullOrWhiteSpace(namespaceName);
        var item = GetItemRequired(playlistId, itemId);
        var scheme = new MusicIdScheme(namespaceName, kind);
        if (!item.Track.ExternalIds.Any(scheme.Accepts)) return false;
        EnsureUnambiguous(item.Track, namespaceName);
        var remaining = item.Track.ExternalIdentities.Select(group => group.Ids.Where(id => !scheme.Accepts(id)).ToArray());
        UpdateExternalIdentities(playlistId, itemId, remaining.Where(ids => ids.Length > 0)
            .Select(ids => new ExternalMusicIdentity(ids)).ToArray());
        return true;
    }

    private static void EnsureUnambiguous(Track track, string ns)
    {
        if (track.ExternalIdentities.Count(g => ns.Equals(g.Namespace, StringComparison.OrdinalIgnoreCase)) > 1)
            throw new ArgumentException($"Multiple recordings for '{ns}'. Edit the group in the track editor.");
    }

    private static bool SameScheme(ExternalMusicId left, ExternalMusicId right)
    {
        return new MusicIdScheme(left.Namespace, left.Kind).Accepts(right);
    }

    private static void ValidateExternalId(ExternalMusicId id)
    {
        ArgumentNullException.ThrowIfNull(id);
        ArgumentException.ThrowIfNullOrWhiteSpace(id.Namespace);
        ArgumentException.ThrowIfNullOrWhiteSpace(id.Value);
        if (id.Kind is not null) ArgumentException.ThrowIfNullOrWhiteSpace(id.Kind);
    }

    private static void ValidateTrack(Track track)
    {
        ArgumentNullException.ThrowIfNull(track);
        ArgumentException.ThrowIfNullOrWhiteSpace(track.Title);
        ArgumentException.ThrowIfNullOrWhiteSpace(track.Id.ProviderId);
        ArgumentException.ThrowIfNullOrWhiteSpace(track.Id.RemoteId);
        if (track.Duration < TimeSpan.Zero) throw new ArgumentException("Track duration cannot be negative.");
    }

    private void Touch(Playlist playlist)
    {
        playlist.UpdatedAt = DateTimeOffset.UtcNow;
        library.Touch(playlist.Id);
    }

    public Playlist GetRequired(Guid playlistId)
    {
        return library.Current.Playlists.FirstOrDefault(playlist => playlist.Id == playlistId)
               ?? throw new ArgumentException($"Playlist '{playlistId}' was not found.");
    }

    public bool IsReadOnly(Guid playlistId) => library.Current.Mirrors.Any(mirror => mirror.PlaylistId == playlistId);

    /// <summary>Playback may enrich IDs without editing source-owned metadata or membership.</summary>
    public bool EnrichExternalIds(Track original, Track updated)
    {
        if (original.Id != updated.Id || original.ExternalIdentities.SequenceEqual(updated.ExternalIdentities) ||
            !original.ExternalIdentities.All(group => updated.ExternalIdentities.Any(group.IsSubsetOf))) return false;

        using var mutation = library.BeginMutation();
        var changed = false;
        foreach (var playlist in library.Current.Playlists)
        foreach (var item in playlist.Items.Where(item => item.Track.Id == original.Id))
        {
            var current = item.Track;
            // A search may complete after an edit or sync. Do not spread a match to another
            // version, or extend an independently curated list on a duplicate playlist entry.
            if (current.Title != original.Title || current.Duration != original.Duration ||
                current.Album != original.Album || !current.Artists.SequenceEqual(original.Artists)) continue;
            if (!original.ExternalIdentities.All(group => current.ExternalIdentities.Any(group.IsSubsetOf)) ||
                !current.ExternalIdentities.All(group => updated.ExternalIdentities.Any(group.IsSubsetOf))) continue;
            // Keep the existing spelling and order of every unchanged group.
            var groups = current.ExternalIdentities.ToList();
            foreach (var group in updated.ExternalIdentities)
            {
                if (groups.Contains(group)) continue;
                var index = groups.FindIndex(existing => existing.IsSubsetOf(group));
                if (index < 0) groups.Add(group);
                else groups[index] = group;
            }
            if (groups.SequenceEqual(current.ExternalIdentities)) continue;
            item.Track = current with { ExternalIdentities = groups };
            Touch(playlist);
            changed = true;
        }

        return changed;
    }

    public void EnrichExternalIds(Guid playlistId, Guid itemId, IReadOnlyList<ExternalMusicId> ids)
    {
        using var mutation = library.BeginMutation();
        var item = GetItemRequired(playlistId, itemId);
        EnrichExternalIds(GetRequired(playlistId), item, ids);
    }

    private bool EnrichExternalIds(Playlist playlist, PlaylistItem item, IReadOnlyList<ExternalMusicId> ids)
    {
        var known = item.Track.ExternalIds.Select(MusicCacheIdentity.Normalize).ToHashSet();
        var added = ids.GroupBy(id => id.Namespace, StringComparer.OrdinalIgnoreCase)
            .Where(group => !group.Any(id =>
                item.Track.ExternalIds.Any(other => SameScheme(id, other) && id.Value != other.Value)))
            .SelectMany(group => group).Where(id => known.Add(MusicCacheIdentity.Normalize(id))).ToArray();
        if (added.Length == 0) return false;

        var enriched = ExternalMusicIdentity.Enrich(item.Track.ExternalIdentities, added);
        if (item.Track.ExternalIdentities.SequenceEqual(enriched)) return false;
        item.Track = item.Track with { ExternalIdentities = enriched };
        Touch(playlist);
        return true;
    }

    public bool IsArtworkReadOnly(Guid playlistId) => library.Current.Mirrors.Any(mirror =>
        mirror.PlaylistId == playlistId && mirror.SourceKind == PlaylistSourceKind.Provider);

    public void UpdateArtwork(Guid playlistId, Uri? artworkUri)
    {
        using var mutation = library.BeginMutation();
        if (IsArtworkReadOnly(playlistId))
            throw new InvalidOperationException("This playlist's artwork follows its remote source.");

        var playlist = GetRequired(playlistId);
        if (Equals(playlist.ArtworkUri, artworkUri)) return;
        playlist.ArtworkUri = artworkUri;
        Touch(playlist);
    }

    public void EnsureEditable(Guid playlistId)
    {
        if (IsReadOnly(playlistId))
            throw new InvalidOperationException("This playlist follows its source. Create an editable copy or detach it first.");
    }

    public Playlist CreateEditableCopy(Guid playlistId)
    {
        using var mutation = library.BeginMutation();
        var source = GetRequired(playlistId);
        var copy = Create(source.Name, source.Description, source.ArtworkUri);
        copy.DecodeProfile = source.DecodeProfile;
        var sourceItems = source.Items.OrderBy(item => FractionalPlaylistOrderingService.Parse(item.SortKey))
            .ThenBy(item => item.Id).ToArray();
        var copyItems = AddRange(copy.Id, sourceItems.Select(item => item.Track));
        for (var index = 0; index < copyItems.Count; index++)
            copyItems[index].DecodeProfile = sourceItems[index].DecodeProfile;
        return copy;
    }
}

public sealed class ImportService(
    IProviderRegistry registry,
    PlaylistService playlists)
{
    public async Task<Playlist> ImportAsync(
        string providerId,
        string remotePlaylistId,
        CancellationToken cancellationToken = default)
    {
        var remote = await GetRemotePlaylistAsync(providerId, remotePlaylistId, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        return ImportRemote(remote);
    }

    /// <summary>Reads provider data without changing the shared library.</summary>
    public async Task<RemotePlaylist> GetRemotePlaylistAsync(
        string providerId,
        string remotePlaylistId,
        CancellationToken cancellationToken = default)
    {
        var provider = registry.Get(providerId)
                       ?? throw new ProviderException($"Provider '{providerId}' was not found.");
        if (provider is not IPlaylistProvider playlistProvider)
            throw new ProviderException($"Provider '{providerId}' does not support playlists.");

        RemotePlaylist remote;
        try
        {
            remote = await playlistProvider.GetPlaylistAsync(remotePlaylistId, cancellationToken)
                     ?? throw new ProviderException(
                         $"Remote playlist '{remotePlaylistId}' was not found on provider '{providerId}'.");
        }
        catch (Exception exception) when (exception is not OperationCanceledException and not ProviderException)
        {
            throw new ProviderException($"Could not import playlist '{remotePlaylistId}'.", exception);
        }

        return remote;
    }

    public Playlist ImportRemote(RemotePlaylist remote)
    {
        var local = playlists.Create(remote.Name, remote.Description, remote.ArtworkUri);
        foreach (var track in remote.Tracks) playlists.Add(local.Id, track);

        return local;
    }
}
