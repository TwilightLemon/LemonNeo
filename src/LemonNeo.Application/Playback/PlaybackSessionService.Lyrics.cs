using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Playback;

public sealed partial class PlaybackSessionService
{
    internal Task<bool> SaveLyricsPreferenceAsync(long requestId, ExternalMusicId? preferred,
        ExternalMusicIdentity? identity, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_stopping || requestId != _snapshot.RequestId ||
                _snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused) ||
                _queue.CurrentItem is not { } current || current.Id != _snapshot.CurrentQueueItemId)
                return Task.FromResult(false);

            if (current.PlaylistEntry is { } entry)
                return _playlists.SaveLyricsPreferenceAsync(entry, current.Track, preferred, identity, token);

            var updated = PlaylistService.WithPreference(current.Track, preferred, identity);
            _queue.UpdateTrack(current.Id, updated);
            PublishLocked(WithQueue(_snapshot));
            UpdateSettingsLocked();
            return Task.FromResult(true);
        }
    }

    private void OnPlaylistsSaved(IReadOnlyList<Playlist> playlists)
    {
        try
        {
            lock (_gate)
            {
                if (_stopping || !_initialized || !RefreshQueueIdentitiesLocked(playlists)) return;
                PublishLocked(WithQueue(_snapshot));
                UpdateSettingsLocked();
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not refresh queue identities after saving playlists.");
        }
    }

    // Keep the queue's playback metadata and order. Only update identities of linked occurrences.
    private bool RefreshQueueIdentitiesLocked(IReadOnlyList<Playlist> playlists)
    {
        var items = _queue.Snapshot().Items;
        if (items.IsEmpty) return false;
        var linked = items.Where(i => i.PlaylistEntry is not null).ToLookup(i => i.PlaylistEntry!.PlaylistId);
        var changed = false;
        foreach (var list in playlists)
        {
            if (!linked.Contains(list.Id)) continue;
            var saved = list.Items.ToDictionary(i => i.Id, i => i.Track);
            foreach (var item in linked[list.Id])
            {
                if (!saved.TryGetValue(item.PlaylistEntry!.ItemId, out var track) || track.Id != item.Track.Id ||
                    (track.PreferredLyricsId == item.Track.PreferredLyricsId &&
                     track.ExternalIdentities.SequenceEqual(item.Track.ExternalIdentities))) continue;
                changed |= _queue.UpdateTrack(item.Id, item.Track with
                {
                    ExternalIdentities = track.ExternalIdentities, PreferredLyricsId = track.PreferredLyricsId
                });
            }
        }
        return changed;
    }
}
