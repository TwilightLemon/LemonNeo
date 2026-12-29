using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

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
    int Modified = 0);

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
            await context.Provider.UpdatePlaylistAsync(context.AccountId, context.Mirror.RemotePlaylistId,
                name.Trim(), description?.Trim(), cancellationToken);
            return await RefreshAsync(playlistId, cancellationToken);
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

    public async Task<PlaylistEditOutcome> AddTracksAsync(Guid playlistId, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default)
    {
        using var lease = await AcquireLibraryChangeAsync(cancellationToken);
        var context = RequireEditable(playlistId, membership: true);
        var resolved = new List<(Track Source, Track Native)>(tracks.Count);
        var additions = new List<Track>();
        var known = new TrackIdentity.Index(context.Playlist.Items.Select(item => item.Track));
        foreach (var track in tracks.DistinctBy(track => track.Id))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (known.Contains(track))
            {
                if (track.Id.ProviderId != context.Provider.Id &&
                    TrackIdentity.NativeCandidate(context.Provider.Id, track) is { } existing)
                    resolved.Add((track, existing));
                continue;
            }
            var native = await ResolveNativeTrackAsync(context.Provider, context.Playlist, track, cancellationToken);
            resolved.Add((track, native));
            if (known.Contains(native)) continue;
            known.Add(native);
            additions.Add(native);
        }

        var outcome = new PlaylistEditOutcome(true, context.Playlist);
        if (additions.Count > 0)
        {
            await context.Provider.AddTracksAsync(context.AccountId, context.Mirror.RemotePlaylistId,
                additions, cancellationToken);
            outcome = await RefreshAsync(playlistId, cancellationToken, additions.Count);
            if (outcome.LocalRefreshed)
            {
                var refreshed = new TrackIdentity.Index(context.Playlist.Items.Select(item => item.Track));
                if (additions.Any(track => !refreshed.Contains(track)))
                    outcome = outcome with { LocalRefreshed = false };
            }
        }
        if (outcome.LocalRefreshed && resolved.Count > 0)
            await RememberAliasesAsync(context.Playlist, resolved, cancellationToken);
        return outcome;
    }

    public async Task<PlaylistEditOutcome> RemoveItemsAsync(Guid playlistId, IReadOnlyCollection<Guid> itemIds,
        CancellationToken cancellationToken = default)
    {
        using var lease = await AcquireLibraryChangeAsync(cancellationToken);
        var context = RequireEditable(playlistId, membership: true);
        var ids = itemIds.ToHashSet();
        var removed = context.Playlist.Items.Where(item => ids.Contains(item.Id)).Select(item => item.Track).ToArray();
        if (removed.Length == 0) return new PlaylistEditOutcome(true, context.Playlist);
        await context.Provider.RemoveTracksAsync(context.AccountId, context.Mirror.RemotePlaylistId, removed, cancellationToken);
        var outcome = await RefreshAsync(playlistId, cancellationToken, removed.Length);
        if (outcome.LocalRefreshed && context.Playlist.Items.Any(item => ids.Contains(item.Id)))
            return outcome with { LocalRefreshed = false };
        return outcome;
    }

    private (IEditablePlaylistProvider Provider, string AccountId, PlaylistMirror Mirror, Playlist Playlist)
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

    private async Task<PlaylistEditOutcome> RefreshAsync(Guid playlistId, CancellationToken cancellationToken,
        int modified = 0)
    {
        // Publishing refreshes through the ordinary sync path so fingerprints, ordering and metadata rules stay identical.
        var result = await SynchronizeCoreAsync(playlistId, automatic: false, cancellationToken);
        var local = library.Current.Playlists.FirstOrDefault(item => item.Id == playlistId);
        return new PlaylistEditOutcome(true, local, result.Succeeded, result.Error, modified);
    }

    private async Task<Track> ResolveNativeTrackAsync(IEditablePlaylistProvider provider, Playlist playlist, Track track,
        CancellationToken cancellationToken)
    {
        if (track.Id.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase)) return track;
        if (TrackIdentity.NativeCandidate(provider.Id, track) is { } known) return known;
        var expanded = MetadataService.HasPlatformId(track, provider.Id)
            ? null : TrackMatchScorer.ExpandFeaturedCredits(track);
        if (expanded is not null)
        {
            var existing = playlist.Items.Select(item => item.Track)
                .Where(item => item.Id.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase));
            if (TrackMatchScorer.MatchFeaturedRecording(expanded, existing) is { } linked) return linked;
            if (metadata is not null)
            {
                var result = await metadata.LookupAsync(expanded, [provider.Id], 20, 0, expanded.Title,
                    cancellationToken, keepAll: true);
                var candidates = result.Matches.Select(match => match.Track)
                    .Where(item => item.Id.ProviderId.Equals(provider.Id, StringComparison.OrdinalIgnoreCase));
                if (TrackMatchScorer.MatchFeaturedRecording(expanded, candidates) is { } match) return match;
            }
        }
        if (metadata is null)
            throw new ProviderException($"Could not match '{track.Title}' to {provider.Descriptor.Name}.");
        var lookup = await metadata.LookupMissingAsync(track, [provider.Id], cancellationToken);
        var matches = lookup.Matches
            .Where(match => match.SourceNamespace.Equals(provider.Id, StringComparison.OrdinalIgnoreCase) &&
                            match.Confidence >= MetadataService.BatchThreshold)
            .OrderByDescending(match => match.Confidence)
            .Select(match => match.Track);
        // A fuzzy match on a long title can otherwise silently lose a short guest credit.
        var best = expanded is null ? matches.FirstOrDefault() : TrackMatchScorer.MatchFeaturedRecording(track, matches);
        return best ?? throw new ProviderException($"Could not find '{track.Title}' on {provider.Descriptor.Name}.");
    }

    // Keep the original recording identity beside the provider-native entry so cross-service favorites
    // (and later removals) can find the local mirror item. Provider sync preserves these extra groups.
    private async Task RememberAliasesAsync(Playlist playlist, IReadOnlyList<(Track Source, Track Native)> pairs,
        CancellationToken cancellationToken)
    {
        if (pairs.All(pair => pair.Source.Id.ProviderId.Equals(pair.Native.Id.ProviderId, StringComparison.OrdinalIgnoreCase)))
            return;
        var changed = false;
        using (library.BeginMutation())
        {
            foreach (var (source, native) in pairs)
            {
                if (source.Id.ProviderId.Equals(native.Id.ProviderId, StringComparison.OrdinalIgnoreCase)) continue;
                var aliases = TrackIdentity.Aliases(source);
                foreach (var item in playlist.Items.Where(item => TrackIdentity.Matches(item.Track, native)))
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
