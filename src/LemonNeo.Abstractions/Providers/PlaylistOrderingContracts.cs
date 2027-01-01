namespace LemonNeo.Abstractions.Providers;

public enum PlaylistReorderResult
{
    /// <summary>The write may have reached the service. Refresh before allowing another edit.</summary>
    Indeterminate,
    /// <summary>Apply the acknowledged order locally. The next regular sync reconciles other changes.</summary>
    Accepted,
    /// <summary>The baseline changed before submission or the service rejected a stale revision.</summary>
    Conflict,
    /// <summary>The service does not allow this account to change the order of this playlist.</summary>
    ReadOnly
}

/// <summary>One complete read of a playlist. Opaque keys identify individual entries within
/// this account and playlist and must survive reordering, including for repeated recordings.</summary>
public sealed class PlaylistOrderSnapshot
{
    public IReadOnlyList<string> EntryKeys { get; }
    public string? Revision { get; }

    public static PlaylistOrderSnapshot FromPlaylist(RemotePlaylist playlist)
    {
        ArgumentNullException.ThrowIfNull(playlist);
        if (!playlist.IsComplete || playlist.EntryKeys is { } keys && keys.Count != playlist.Tracks.Count)
            throw new ArgumentException("A complete playlist with one key per track is required.", nameof(playlist));
        return new PlaylistOrderSnapshot(playlist.EntryKeys ?? playlist.Tracks.Select(t => t.Id.RemoteId).ToArray(),
            playlist.OrderRevision);
    }

    public PlaylistOrderSnapshot(IReadOnlyList<string> entryKeys, string? revision = null)
    {
        ArgumentNullException.ThrowIfNull(entryKeys);
        var keys = entryKeys.ToArray();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var key in keys)
            if (string.IsNullOrWhiteSpace(key) || !seen.Add(key))
                throw new ArgumentException("Playlist entry keys must be nonblank and unique.", nameof(entryKeys));
        EntryKeys = Array.AsReadOnly(keys);
        Revision = revision;
    }

    /// <summary>Pre-write comparison. Even a reorder with unchanged membership invalidates the baseline.</summary>
    public bool Matches(PlaylistOrderSnapshot current) =>
        Revision == current.Revision && EntryKeys.SequenceEqual(current.EntryKeys, StringComparer.Ordinal);

    public bool MatchesPlaylist(RemotePlaylist current) =>
        current.IsComplete && (Revision is null || Revision == current.OrderRevision) && EntryKeys.Count == current.Tracks.Count &&
        EntryKeys.SequenceEqual(current.EntryKeys ?? current.Tracks.Select(track => track.Id.RemoteId), StringComparer.Ordinal);
}

/// <summary>A full permutation of the entries in Expected, in the requested final order.</summary>
public sealed class PlaylistOrderChange
{
    public PlaylistOrderSnapshot Expected { get; }
    public IReadOnlyList<string> OrderedEntryKeys { get; }
    public bool IsNoOp => Expected.EntryKeys.SequenceEqual(OrderedEntryKeys, StringComparer.Ordinal);

    public PlaylistOrderChange(PlaylistOrderSnapshot expected, IReadOnlyList<string> orderedEntryKeys)
    {
        ArgumentNullException.ThrowIfNull(expected);
        ArgumentNullException.ThrowIfNull(orderedEntryKeys);
        var keys = orderedEntryKeys.ToArray();
        var remaining = new HashSet<string>(expected.EntryKeys, StringComparer.Ordinal);
        if (keys.Length != remaining.Count || keys.Any(key => !remaining.Remove(key)))
            throw new ArgumentException("Include every original playlist entry exactly once.", nameof(orderedEntryKeys));
        Expected = expected;
        OrderedEntryKeys = Array.AsReadOnly(keys);
    }

    /// <summary>Post-write comparison. A successful reorder may have changed the revision.</summary>
    public bool HasTargetOrder(PlaylistOrderSnapshot current) =>
        OrderedEntryKeys.SequenceEqual(current.EntryKeys, StringComparer.Ordinal);

    /// <summary>Wrap only the final write. Cancellation before submission remains a normal cancellation.</summary>
    public static async Task<PlaylistReorderResult> SubmitAsync(Func<Task> write, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            await write();
            return PlaylistReorderResult.Accepted;
        }
        catch (Exception e) when (e is HttpRequestException or IOException or OperationCanceledException or TimeoutException)
        {
            return PlaylistReorderResult.Indeterminate;
        }
    }
}
