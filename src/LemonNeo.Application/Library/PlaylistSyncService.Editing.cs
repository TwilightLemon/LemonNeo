using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;

namespace LemonNeo.Application.Library;

public sealed record EditableRemotePlaylist(
    string ProviderId,
    string ProviderName,
    string AccountId,
    RemotePlaylistSummary Summary);

public sealed record PlaylistEditOutcome(
    bool Succeeded,
    Playlist? Playlist = null,
    bool LocalRefreshed = true,
    string? Error = null,
    int Modified = 0,
    bool OrderReadOnly = false);

public sealed partial class PlaylistSyncService
{
    public bool IsOnlineEditable(Guid playlistId) =>
        GetMirror(playlistId) is { IsEditable: true, IsFavorites: false } mirror && Owns(mirror);

    public bool CanEditMembership(Guid playlistId) => GetMirror(playlistId) is not { } mirror ||
        (mirror.IsEditable || mirror.IsFavorites) && Owns(mirror);

    private bool Owns(PlaylistMirror mirror) =>
        mirror.SourceKind == PlaylistSourceKind.Provider && !string.IsNullOrWhiteSpace(mirror.AccountId) &&
        registry.Get(mirror.ProviderId) is IEditablePlaylistProvider provider &&
        provider.State.IsAuthenticated && provider.State.UserId == mirror.AccountId;

    internal IEditablePlaylistProvider? MembershipProvider(Guid id) =>
        GetMirror(id) is { SourceKind: PlaylistSourceKind.Provider } mirror
            ? registry.Get(mirror.ProviderId) as IEditablePlaylistProvider : null;

    public bool IsEditable(Guid playlistId) => GetMirror(playlistId) is null || IsOnlineEditable(playlistId);

    public async Task<IReadOnlyList<EditableRemotePlaylist>> GetEditableRemotePlaylistsAsync(
        CancellationToken cancellationToken = default, Action<string>? unavailable = null)
    {
        async Task<EditableRemotePlaylist[]> LoadAsync(IEditablePlaylistProvider provider)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var state = provider.State;
            if (!state.IsAuthenticated || string.IsNullOrWhiteSpace(state.UserId)) return [];
            try
            {
                var lists = await provider.GetEditablePlaylistsAsync(state.UserId, cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();
                if (!provider.State.IsAuthenticated || provider.State.UserId != state.UserId) return [];
                return lists.Where(item => item.IsEditable || item.IsFavorites).DistinctBy(item => item.Id)
                    .Select(item => new EditableRemotePlaylist(provider.Id, provider.Descriptor.Name, state.UserId, item))
                    .ToArray();
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception)
            {
                unavailable?.Invoke(provider.Descriptor.Name);
                return [];
            }
        }

        var results = await Task.WhenAll(registry.Providers.OfType<IEditablePlaylistProvider>().Select(LoadAsync));
        return results.SelectMany(lists => lists).ToArray();
    }

    /// <summary>Links an owned remote playlist to the library without changing its remote contents.</summary>
    public async Task<Playlist> LinkEditableAsync(string providerId, string remotePlaylistId,
        CancellationToken cancellationToken = default, string? expectedAccountId = null)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var provider = registry.Get(providerId) as IEditablePlaylistProvider
                           ?? throw new ProviderException($"Provider '{providerId}' does not support editing playlists.");
            var account = GetAccountId(providerId) ??
                          throw new InvalidOperationException("Sign in to the playlist account first.");
            if (expectedAccountId is not null && expectedAccountId != account)
                throw new ProviderException("The playlist account changed. Select the playlist again.");
            var existing = library.Current.Mirrors.FirstOrDefault(mirror =>
                mirror.SourceKind == PlaylistSourceKind.Provider && mirror.ProviderId == providerId &&
                mirror.RemotePlaylistId == remotePlaylistId && mirror.AccountId == account);
            if (existing is not null)
            {
                // Mirrors created before membership editing have no ownership flags yet.
                if (!CanEditMembership(existing.PlaylistId))
                {
                    var result = await SynchronizeCoreAsync(existing.PlaylistId, false, cancellationToken);
                    if (!result.Succeeded || !CanEditMembership(existing.PlaylistId))
                        throw new ProviderException(result.Error ?? "This playlist cannot be edited.");
                }
                return playlists.GetRequired(existing.PlaylistId);
            }
            return await ImportOwnedAsync(provider, account, remotePlaylistId, false, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private async Task<Playlist> ImportOwnedAsync(IEditablePlaylistProvider provider, string account, string id,
        bool created, CancellationToken cancellationToken)
    {
        var remote = await provider.GetPlaylistAsync(id, cancellationToken);
        if (remote is null || remote.Id != id || remote.ProviderId != provider.Id ||
            (remote.IsFavorites ? created : !remote.IsEditable))
            throw new ProviderException(created
                ? "The playlist was created, but its details could not be verified."
                : "This playlist cannot be edited.");
        var local = ImportRemote(remote, account);
        try { await library.SaveAsync(CancellationToken.None); }
        catch
        {
            playlists.Delete(local.Id);
            throw;
        }
        return local;
    }

    public async Task<Playlist> CreateOnlinePlaylistAsync(string providerId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var provider = registry.Get(providerId) as IEditablePlaylistProvider
                           ?? throw new ProviderException($"Provider '{providerId}' does not support playlists.");
            var account = GetAccountId(providerId) ??
                          throw new InvalidOperationException("Sign in to the playlist account first.");
            var summary = await provider.CreatePlaylistAsync(account, name.Trim(), description?.Trim(), cancellationToken);
            return await ImportOwnedAsync(provider, account, summary.Id, true, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<PlaylistEditOutcome> UpdateOnlinePlaylistAsync(Guid playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var context = RequireEditable(playlistId);
            name = name.Trim();
            description = description?.Trim();
            if (context.Playlist.Name == name && (context.Playlist.Description ?? "") == (description ?? ""))
                return new(true, context.Playlist);
            await context.Provider.UpdatePlaylistAsync(context.AccountId, context.Mirror.RemotePlaylistId,
                name, description, cancellationToken);
            return await CommitEditAsync(context.Mirror, context.Playlist, context.Mirror.EntryKeys, 1, playlist =>
            {
                playlist.Name = name;
                playlist.Description = description;
            });
        }
        finally { _gate.Release(); }
    }

    public async Task<PlaylistEditOutcome> DeleteOnlinePlaylistAsync(Guid playlistId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var context = RequireEditable(playlistId);
            await context.Provider.DeletePlaylistAsync(context.AccountId, context.Mirror.RemotePlaylistId,
                cancellationToken);
            playlists.Delete(playlistId);
            try
            {
                await library.SaveAsync(CancellationToken.None);
            }
            catch
            {
                using (library.BeginMutation())
                {
                    library.Current.Playlists.Add(context.Playlist);
                    library.Current.Mirrors.Add(context.Mirror);
                    library.Touch(playlistId);
                    library.TouchIndex();
                }
                throw;
            }
            return new PlaylistEditOutcome(true, null, Modified: 1);
        }
        finally { _gate.Release(); }
    }

    internal (IEditablePlaylistProvider Provider, string AccountId, PlaylistMirror Mirror, Playlist Playlist)
        RequireEditable(Guid playlistId, bool membership = false)
    {
        var mirror = GetMirror(playlistId)
                     ?? throw new InvalidOperationException("This playlist is not linked to an online account.");
        if (mirror.SourceKind != PlaylistSourceKind.Provider ||
            !(mirror.IsFavorites ? membership : mirror.IsEditable))
            throw new InvalidOperationException("This playlist cannot be edited online.");
        var provider = registry.Get(mirror.ProviderId) as IEditablePlaylistProvider
                       ?? throw new InvalidOperationException("This provider does not support playlist editing.");
        var account = GetAccountId(mirror.ProviderId) ??
                      throw new InvalidOperationException("Sign in to the playlist account first.");
        if (account != mirror.AccountId)
            throw new InvalidOperationException("Sign in to the account that owns this playlist.");
        return (provider, account, mirror, playlists.GetRequired(playlistId));
    }

    // Called under the edit gate after the service acknowledged a specific change. Never replay a
    // remote write on a disk error. A subsequent ordinary sync reconciles server-side changes.
    internal async Task<PlaylistEditOutcome> CommitEditAsync(PlaylistMirror source, Playlist playlist,
        IReadOnlyList<string>? keys, int modified, Action<Playlist> apply, IReadOnlyList<Guid>? additions = null,
        bool orderOnly = false)
    {
        var id = playlist.Id;
        PlaylistItem[] items;
        string[] sortKeys;
        var previous = (playlist.Name, playlist.Description, playlist.UpdatedAt);
        PlaylistMirror mirror;
        using (library.BeginMutation())
        {
            if (GetMirror(id) is not { } current || !SameSource(current, source) || !Owns(current) ||
                !library.Current.Playlists.Contains(playlist))
                return new(true, playlist, false, "The playlist account changed. Sync to check the edit.");
            mirror = current;
            items = playlist.Items.ToArray();
            sortKeys = items.Select(item => item.SortKey).ToArray();
            apply(playlist);
            playlist.UpdatedAt = DateTimeOffset.UtcNow;
            library.Touch(id);
            var pending = current.PendingAdditions;
            if (pending is not null || additions is not null)
            {
                var ids = playlist.Items.Select(item => item.Id).ToHashSet();
                pending = (pending ?? []).Concat(additions ?? []).Where(ids.Contains).ToArray();
            }
            ReplaceMirror(current, current with
            {
                EntryKeys = keys, OrderRevision = null, ContentFingerprint = null, LastError = null,
                PendingAdditions = pending is { Count: > 0 } ? pending : null
            });
        }
        try { await library.SaveAsync(CancellationToken.None); }
        catch (Exception error)
        {
            using (library.BeginMutation())
            {
                if (GetMirror(id) is { } latest && SameSource(latest, source) && library.Current.Playlists.Contains(playlist))
                {
                    (playlist.Name, playlist.Description, playlist.UpdatedAt) = previous;
                    for (var i = 0; i < items.Length; i++) items[i].SortKey = sortKeys[i];
                    playlist.Items.Clear();
                    playlist.Items.AddRange(items);
                    library.Touch(id);
                    ReplaceMirror(latest, mirror with { IsPaused = latest.IsPaused, LastError = error.Message });
                }
            }
            Changed?.Invoke(this, EventArgs.Empty);
            return new(true, playlist, false, error.Message, modified);
        }
        // The editing page already displays the new order. Membership and playlist details are unchanged.
        if (!orderOnly) Changed?.Invoke(this, EventArgs.Empty);
        return new(true, playlist, Modified: modified);
    }

    internal async Task<PlaylistEditOutcome> RefreshAsync(Guid playlistId, CancellationToken cancellationToken,
        int modified = 0)
    {
        // Publishing refreshes through the ordinary sync path so fingerprints, ordering and metadata rules stay identical.
        var result = await SynchronizeCoreAsync(playlistId, automatic: false, cancellationToken);
        var local = library.Current.Playlists.FirstOrDefault(item => item.Id == playlistId);
        return new PlaylistEditOutcome(true, local, result.Succeeded, result.Error, modified);
    }
}
