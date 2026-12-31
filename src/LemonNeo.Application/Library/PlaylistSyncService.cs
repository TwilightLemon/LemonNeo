using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

public sealed record PlaylistSyncResult(Guid PlaylistId, bool Succeeded, bool Changed = false, string? Error = null,
    bool Skipped = false);

/// <summary>
/// Source reads run in the background; library mutations resume on the caller's context, like other library commands.
/// Desktop callers must use the UI context. A single gate also serializes requests to providers.
/// </summary>
public sealed partial class PlaylistSyncService(
    LibraryService library,
    PlaylistService playlists,
    ImportService importer,
    FolderImportService folders,
    IProviderRegistry registry)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private long _pauseVersion;
    public event EventHandler? Changed;

    /// <summary>Prevents a sync commit while the host changes the repository's backing directory.</summary>
    public async Task<IDisposable> AcquireLibraryChangeAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        return new GateLease(_gate);
    }

    private sealed class GateLease(SemaphoreSlim gate) : IDisposable
    {
        private int _released;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0) gate.Release();
        }
    }

    public PlaylistMirror? GetMirror(Guid playlistId)
    {
        lock (library.SyncRoot)
            return library.Current.Mirrors.FirstOrDefault(mirror => mirror.PlaylistId == playlistId);
    }

    public string? GetAccountId(string providerId)
    {
        var provider = registry.Get(providerId)
                       ?? throw new InvalidOperationException($"Provider '{providerId}' is unavailable.");
        if (provider is not IAuthenticationProvider authentication) return null;
        if (!authentication.State.IsAuthenticated || string.IsNullOrWhiteSpace(authentication.State.UserId))
            throw new InvalidOperationException("Sign in to the source account before synchronizing this playlist.");
        return authentication.State.UserId;
    }

    public Playlist ImportRemote(RemotePlaylist remote, string? accountId)
    {
        using var mutation = library.BeginMutation();
        Validate(remote);
        if (GetAccountId(remote.ProviderId) != accountId)
            throw new InvalidOperationException("The source account changed. Import this playlist again.");
        var existing = library.Current.Mirrors.FirstOrDefault(mirror =>
            mirror.SourceKind == PlaylistSourceKind.Provider && mirror.ProviderId == remote.ProviderId &&
            mirror.RemotePlaylistId == remote.Id && mirror.AccountId == accountId);
        if (existing is not null) return playlists.GetRequired(existing.PlaylistId);
        var playlist = importer.ImportRemote(remote);
        library.Current.Mirrors.Add(new PlaylistMirror
        {
            PlaylistId = playlist.Id,
            ProviderId = remote.ProviderId,
            RemotePlaylistId = remote.Id,
            AccountId = accountId,
            LastSynchronizedAt = DateTimeOffset.UtcNow,
            ContentFingerprint = Fingerprint(remote),
            EntryKeys = OrderKeys(remote),
            OrderRevision = remote.OrderRevision,
            IsEditable = remote.IsEditable && !remote.IsFavorites && remote.ProviderId != "local",
            IsFavorites = remote.IsFavorites && remote.ProviderId != "local"
        });
        library.TouchIndex();
        return playlist;
    }

    public Playlist ImportFolder(FolderScanResult scan, string name, string? description)
    {
        using var mutation = library.BeginMutation();
        if (!scan.IsComplete) throw new InvalidOperationException("The folder scan is incomplete. No sync playlist was created.");
        var existing = library.Current.Mirrors.FirstOrDefault(mirror =>
            mirror.SourceKind == PlaylistSourceKind.Folder && mirror.Recursive == scan.Recursive &&
            string.Equals(mirror.DirectoryPath, scan.DirectoryPath,
                OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal));
        if (existing is not null) return playlists.GetRequired(existing.PlaylistId);
        var playlist = folders.ImportScan(scan, name).Playlist;
        playlists.Update(playlist.Id, name, description);
        var remote = FolderSnapshot(scan, playlist);
        library.Current.Mirrors.Add(new PlaylistMirror
        {
            PlaylistId = playlist.Id,
            SourceKind = PlaylistSourceKind.Folder,
            DirectoryPath = scan.DirectoryPath,
            Recursive = scan.Recursive,
            LastSynchronizedAt = DateTimeOffset.UtcNow,
            ContentFingerprint = Fingerprint(remote)
        });
        library.TouchIndex();
        return playlist;
    }

    public async Task SetPausedAsync(Guid? playlistId, bool paused, CancellationToken cancellationToken = default)
    {
        using (library.BeginMutation())
        {
            if (playlistId is { } id)
            {
                if (GetMirror(id) is not { } mirror) return;
                ReplaceMirror(mirror, mirror with { IsPaused = paused });
            }
            else
            {
                _pauseVersion++;
                library.Current.IsPlaylistSyncPaused = paused;
                library.TouchIndex();
            }
        }
        await library.SaveAsync(cancellationToken);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task DetachAsync(Guid playlistId, CancellationToken cancellationToken = default)
    {
        using (library.BeginMutation())
        {
            library.Current.Mirrors.RemoveAll(mirror => mirror.PlaylistId == playlistId);
            library.TouchIndex();
        }
        await library.SaveAsync(cancellationToken);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    public async Task<IReadOnlyList<PlaylistSyncResult>> SynchronizeAllAsync(bool automatic = false,
        CancellationToken cancellationToken = default)
    {
        var sourceLibrary = library.Current;
        var ids = sourceLibrary.Mirrors.Select(mirror => mirror.PlaylistId).ToArray();
        var results = new List<PlaylistSyncResult>();
        foreach (var id in ids)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!ReferenceEquals(sourceLibrary, library.Current)) break;
            results.Add(await SynchronizeAsync(id, automatic, cancellationToken));
        }
        return results;
    }

    public async Task<PlaylistSyncResult> SynchronizeAsync(Guid playlistId, bool automatic = false,
        CancellationToken cancellationToken = default)
    {
        var requestedLibrary = library.Current;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!ReferenceEquals(requestedLibrary, library.Current)) return new(playlistId, false, Skipped: true);
            return await SynchronizeCoreAsync(playlistId, automatic, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    // Edits keep the same gate until the post-write read has been applied.
    private async Task<PlaylistSyncResult> SynchronizeCoreAsync(Guid playlistId, bool automatic,
        CancellationToken cancellationToken)
    {
        var sourceLibrary = library.Current;
        var mirror = GetMirror(playlistId);
        if (mirror is null || automatic && (mirror.IsPaused || sourceLibrary.IsPlaylistSyncPaused))
            return new(playlistId, false, Skipped: true);
        var playlist = playlists.GetRequired(playlistId);
        var pauseVersion = _pauseVersion;
        bool StillCurrent()
        {
            lock (library.SyncRoot)
                return ReferenceEquals(sourceLibrary, library.Current) &&
            GetMirror(playlistId) is { } latest && SameSource(mirror, latest) &&
            library.Current.Playlists.Any(value => ReferenceEquals(value, playlist)) &&
            (!automatic || ReferenceEquals(mirror, latest) && pauseVersion == _pauseVersion &&
                !sourceLibrary.IsPlaylistSyncPaused && !latest.IsPaused);
        }

        // Only guard edits made while this source request is in flight.
        Dictionary<Guid, IReadOnlyList<ExternalMusicIdentity>> idsAtStart;
        lock (library.SyncRoot)
            idsAtStart = playlist.Items.ToDictionary(item => item.Id, item => item.Track.ExternalIdentities);
        RemotePlaylist remote;
        try
        {
            if (mirror.SourceKind == PlaylistSourceKind.Folder)
            {
                var scan = await Task.Run(() => folders.ScanAsync(mirror.DirectoryPath!, mirror.Recursive,
                    cancellationToken), cancellationToken);
                remote = FolderSnapshot(scan, playlist);
            }
            else
            {
                if (GetAccountId(mirror.ProviderId) != mirror.AccountId)
                    throw new InvalidOperationException("The source account changed. Sign in to the original account to synchronize.");
                remote = await Task.Run(() => importer.GetRemotePlaylistAsync(mirror.ProviderId,
                    mirror.RemotePlaylistId, cancellationToken), cancellationToken);
                if (GetAccountId(mirror.ProviderId) != mirror.AccountId)
                    throw new InvalidOperationException("The source account changed while reading the playlist.");
                if (remote.ProviderId != mirror.ProviderId || remote.Id != mirror.RemotePlaylistId)
                    throw new InvalidOperationException("The provider returned a different playlist.");
            }
            Validate(remote);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception exception)
        {
            using (library.BeginMutation())
            {
                if (!StillCurrent()) return new(playlistId, false, Skipped: true);
                var latest = GetMirror(playlistId)!;
                ReplaceMirror(latest, latest with { LastError = exception.Message });
            }
            await library.SaveAsync(cancellationToken);
            Changed?.Invoke(this, EventArgs.Empty);
            return new(playlistId, false, Error: exception.Message);
        }

        cancellationToken.ThrowIfCancellationRequested();
        var fingerprint = Fingerprint(remote);
        var keys = OrderKeys(remote);
        var changed = fingerprint != mirror.ContentFingerprint ||
            keys is not null && mirror.EntryKeys is not null && !keys.SequenceEqual(mirror.EntryKeys);
        string previousName;
        string? previousDescription;
        Uri? previousArtwork;
        DateTimeOffset previousUpdatedAt;
        PlaylistItem[] previousItems;
        using (library.BeginMutation())
        {
            if (!StillCurrent()) return new(playlistId, false, Skipped: true);
            previousName = playlist.Name;
            previousDescription = playlist.Description;
            previousArtwork = playlist.ArtworkUri;
            previousUpdatedAt = playlist.UpdatedAt;
            previousItems = playlist.Items.ToArray();
            if (changed)
            {
                // Individual entries can exchange positions even when both recordings have the same ID.
                var ordered = playlist.Items.OrderBy(item => FractionalPlaylistOrderingService.Parse(item.SortKey))
                    .ThenBy(item => item.Id).ToArray();
                var byKey = keys is not null && mirror.EntryKeys is { } oldKeys && oldKeys.Count == ordered.Length
                    ? oldKeys.Zip(ordered).ToDictionary(pair => pair.First, pair => pair.Second, StringComparer.Ordinal)
                    : null;
                var existing = byKey is null ? ordered.GroupBy(item => item.Track.Id)
                    .ToDictionary(group => group.Key, group => new Queue<PlaylistItem>(group)) : null;
                // Apple can turn an appended catalog song into a library resource. Bind only
                // unambiguous native identities, reserving exact IDs for the existing members.
                var assigned = new Dictionary<MusicItemId, PlaylistItem>();
                if (mirror.PendingAdditions is { Count: > 0 } pending && MembershipProvider(playlistId) is { } provider)
                {
                    var added = pending.ToHashSet();
                    var incoming = new TrackIdentity.Index(remote.Tracks, provider);
                    var repeated = remote.Tracks.GroupBy(track => track.Id).Where(group => group.Count() > 1)
                        .Select(group => group.Key).ToHashSet();
                    var originals = ordered.Select(item => item.Track.Id).ToHashSet();
                    var ambiguous = new HashSet<MusicItemId>();
                    foreach (var item in ordered.Where(item => added.Contains(item.Id)))
                    {
                        if (provider.GetNativePlaylistId(item.Track.Id.RemoteId) is not { } native) continue;
                        var matches = incoming.Find(new ExternalMusicIdentity([native])).Take(2).ToArray();
                        if (matches is [var id] && !originals.Contains(id) && !repeated.Contains(id) && !assigned.TryAdd(id, item))
                            ambiguous.Add(id);
                    }
                    foreach (var id in ambiguous) assigned.Remove(id);
                }
                var next = remote.Tracks.Select((track, index) =>
                {
                    var previous = byKey is not null ? byKey.GetValueOrDefault(keys![index])
                        : existing!.TryGetValue(track.Id, out var queue) && queue.TryDequeue(out var item) ? item : null;
                    if (previous?.Track.Id != track.Id) previous = null;
                    if (previous is null && assigned.Remove(track.Id, out var added)) previous = added;
                    return new PlaylistItem
                    {
                        Id = previous?.Id ?? Guid.NewGuid(),
                        AddedAt = previous?.AddedAt ?? DateTimeOffset.UtcNow,
                        DecodeProfile = previous?.DecodeProfile,
                        HasMetadataOverride = previous?.HasMetadataOverride ?? false,
                        SortKey = ((index + 1) * 1000m).ToString(CultureInfo.InvariantCulture),
                        Track = previous is null ? track : Merge(track, previous, idsAtStart[previous.Id])
                    };
                }).ToArray();
                PlaylistService.RestoreSyncedPreferences(playlist, next);
                playlist.Name = remote.Name;
                playlist.Description = remote.Description;
                playlist.ArtworkUri = remote.ArtworkUri ?? playlist.ArtworkUri;
                playlist.Items.Clear();
                playlist.Items.AddRange(next);
                playlist.UpdatedAt = DateTimeOffset.UtcNow;
                library.Touch(playlistId);
            }
            var currentMirror = GetMirror(playlistId)!;
            ReplaceMirror(currentMirror, currentMirror with
            {
                ContentFingerprint = fingerprint,
                EntryKeys = keys,
                OrderRevision = remote.OrderRevision,
                PendingAdditions = null,
                LastSynchronizedAt = DateTimeOffset.UtcNow,
                LastError = null,
                IsEditable = remote.IsEditable && !remote.IsFavorites && mirror.SourceKind == PlaylistSourceKind.Provider,
                IsFavorites = remote.IsFavorites && mirror.SourceKind == PlaylistSourceKind.Provider
            });
        }
        // Once applied, finish persistence even if the caller cancels while the save is underway.
        try { await library.SaveAsync(CancellationToken.None); }
        catch (Exception exception)
        {
            using (library.BeginMutation())
            {
                if (ReferenceEquals(sourceLibrary, library.Current) && GetMirror(playlistId) is { } latest)
                {
                    playlist.Name = previousName;
                    playlist.Description = previousDescription;
                    if (mirror.SourceKind == PlaylistSourceKind.Provider) playlist.ArtworkUri = previousArtwork;
                    playlist.UpdatedAt = previousUpdatedAt;
                    playlist.Items.Clear();
                    playlist.Items.AddRange(previousItems);
                    library.Touch(playlistId);
                    ReplaceMirror(latest, latest with
                    {
                        ContentFingerprint = mirror.ContentFingerprint,
                        EntryKeys = mirror.EntryKeys,
                        OrderRevision = mirror.OrderRevision,
                        PendingAdditions = mirror.PendingAdditions,
                        LastSynchronizedAt = mirror.LastSynchronizedAt,
                        LastError = exception.Message,
                        IsEditable = mirror.IsEditable,
                        IsFavorites = mirror.IsFavorites
                    });
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return new(playlistId, false, Error: exception.Message);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return new(playlistId, true, changed);
    }

    private void ReplaceMirror(PlaylistMirror previous, PlaylistMirror next)
    {
        var index = library.Current.Mirrors.IndexOf(previous);
        if (index < 0) return;
        library.Current.Mirrors[index] = next;
        library.TouchIndex();
    }

    private static RemotePlaylist FolderSnapshot(FolderScanResult scan, Playlist playlist) => new()
    {
        Id = scan.DirectoryPath,
        ProviderId = "local",
        Name = playlist.Name,
        Description = playlist.Description,
        Tracks = scan.Tracks,
        IsComplete = scan.IsComplete
    };

    private static bool SameSource(PlaylistMirror first, PlaylistMirror second) =>
        first.PlaylistId == second.PlaylistId && first.SourceKind == second.SourceKind &&
        first.ProviderId == second.ProviderId && first.RemotePlaylistId == second.RemotePlaylistId &&
        first.AccountId == second.AccountId && first.DirectoryPath == second.DirectoryPath && first.Recursive == second.Recursive;

    private static IReadOnlyList<string>? OrderKeys(RemotePlaylist remote)
    {
        if (!remote.IsEditable && !remote.IsFavorites) return null;
        // Ambiguous entries still allow ordinary read-only synchronization.
        try { return PlaylistOrderSnapshot.FromPlaylist(remote).EntryKeys; }
        catch (ArgumentException) { return null; }
    }

    private static void Validate(RemotePlaylist remote)
    {
        if (!remote.IsComplete)
            throw new InvalidOperationException("The source did not confirm a complete playlist. The previous snapshot was kept.");
        ArgumentException.ThrowIfNullOrWhiteSpace(remote.Name);
        foreach (var track in remote.Tracks)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(track.Id.ProviderId);
            ArgumentException.ThrowIfNullOrWhiteSpace(track.Id.RemoteId);
            ArgumentException.ThrowIfNullOrWhiteSpace(track.Title);
            if (track.Duration < TimeSpan.Zero) throw new InvalidOperationException("Invalid track duration.");
        }
    }

    private static string Fingerprint(RemotePlaylist remote) => Convert.ToHexStringLower(SHA256.HashData(
        JsonSerializer.SerializeToUtf8Bytes(new { remote.Name, remote.Description, remote.ArtworkUri, remote.Tracks })));

    private static Track Merge(Track source, PlaylistItem item, IReadOnlyList<ExternalMusicIdentity> idsAtStart)
    {
        var previous = item.Track;
        var incoming = source.ExternalIdentities.ToList();
        // A sync replaces a remote recording as a unit. Preserve user alternatives and
        // never splice an old song ID into a newly imported recording.
        foreach (var ns in idsAtStart.Concat(previous.ExternalIdentities).Select(g => g.Namespace)
                     .Distinct(StringComparer.OrdinalIgnoreCase))
        {
            bool Matches(ExternalMusicIdentity g) => ns.Equals(g.Namespace, StringComparison.OrdinalIgnoreCase);
            var current = previous.ExternalIdentities.Where(Matches).ToArray();
            if (!ReferenceEquals(idsAtStart, previous.ExternalIdentities) &&
                !idsAtStart.Where(Matches).SequenceEqual(current))
                incoming.RemoveAll(Matches);
            var remote = incoming.Where(Matches).ToArray();
            var remaining = current.ToList();
            foreach (var group in remote)
            {
                // Prefer a stable recording match over the position in a list of alternatives.
                var same = remaining.FirstOrDefault(group.Equals);
                if (same is not null)
                {
                    remaining.Remove(same);
                    continue;
                }
                var compatible = remaining.Where(g => g.IsSubsetOf(group) || group.IsSubsetOf(g)).ToArray();
                if (compatible.Length == 1)
                {
                    var existing = compatible[0];
                    if (group.IsSubsetOf(existing)) incoming[incoming.IndexOf(group)] = existing;
                    remaining.Remove(existing);
                }
                else if (remaining.Count == 1 && current.Length == 1)
                {
                    // A single source-owned scheme may have been replaced entirely.
                    var existing = remaining[0];
                    if (group.Ids.Any(id => existing.GetValue(id.Kind) is not null)) remaining.Clear();
                }
                else if (compatible.Length == 0)
                {
                    // One old group can share a hash and another can share the song ID.
                    // Only a unique catalogue recording ID is sufficient to replace a group.
                    var shared = remaining.Where(g => group.Ids.Any(id =>
                        (string.Equals(id.Kind, "song-id", StringComparison.OrdinalIgnoreCase) ||
                         string.Equals(id.Kind, "song-mid", StringComparison.OrdinalIgnoreCase)) &&
                        g.GetValue(id.Kind) == id.Value)).ToArray();
                    if (shared.Length == 1) remaining.Remove(shared[0]);
                }
            }
            incoming.AddRange(remaining);
        }
        return source with
        {
            Title = item.HasMetadataOverride ? previous.Title : source.Title,
            Artists = item.HasMetadataOverride || source.Artists.Count == 0 ? previous.Artists : source.Artists,
            Album = item.HasMetadataOverride ? previous.Album : source.Album ?? previous.Album,
            Duration = item.HasMetadataOverride ? previous.Duration : source.Duration ?? previous.Duration,
            ArtworkUri = item.HasMetadataOverride ? previous.ArtworkUri : source.ArtworkUri ?? previous.ArtworkUri,
            ExternalIdentities = incoming
        };
    }
}
