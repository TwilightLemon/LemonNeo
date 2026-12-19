using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Application.Playback;

public sealed partial class PlaybackSessionService
{
    internal Task<bool> SaveLyricsPreferenceAsync(long requestId, ExternalMusicId? preferred,
        ExternalMusicId? expected, CancellationToken token)
    {
        lock (_gate)
        {
            token.ThrowIfCancellationRequested();
            if (_stopping || requestId != _snapshot.RequestId ||
                _snapshot.State is not (PlaybackState.Playing or PlaybackState.Paused) ||
                _queue.CurrentItem is not { } current || current.Id != _snapshot.CurrentQueueItemId ||
                current.Track.PreferredLyricsId != expected)
                return Task.FromResult(false);

            if (current.PlaylistEntry is { } entry)
                return _playlists.SaveLyricsPreferenceAsync(entry, current.Track, preferred, token);

            if (expected == preferred) return Task.FromResult(true);
            var retain = _preload is { } plan && IsCurrentLocked(plan);
            var updated = current.Track with { PreferredLyricsId = preferred };
            _queue.UpdateTrack(current.Id, updated);
            if (retain) _preload!.Queue = _queue.Snapshot();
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
                if (_stopping || !_initialized || !RefreshQueuePreferencesLocked(playlists)) return;
                PublishLocked(WithQueue(_snapshot));
                UpdateSettingsLocked();
            }
        }
        catch (Exception exception)
        {
            _logger.LogWarning(exception, "Could not refresh queue preferences after saving playlists.");
        }
    }

    // Keep the queue's playback metadata and order. Only update lyric preferences of linked occurrences.
    private bool RefreshQueuePreferencesLocked(IReadOnlyList<Playlist> playlists)
    {
        var items = _queue.Snapshot().Items;
        if (items.IsEmpty) return false;
        var retain = _preload is { } plan && IsCurrentLocked(plan);
        var linked = items.Where(i => i.PlaylistEntry is not null).ToLookup(i => i.PlaylistEntry!.PlaylistId);
        var changed = false;
        foreach (var list in playlists)
        {
            if (!linked.Contains(list.Id)) continue;
            var saved = list.Items.ToDictionary(i => i.Id, i => i.Track);
            foreach (var item in linked[list.Id])
            {
                if (!saved.TryGetValue(item.PlaylistEntry!.ItemId, out var track) || track.Id != item.Track.Id ||
                    track.PreferredLyricsId == item.Track.PreferredLyricsId) continue;
                changed |= _queue.UpdateTrack(item.Id, item.Track with
                {
                    PreferredLyricsId = track.PreferredLyricsId
                });
            }
        }
        if (changed && retain) _preload!.Queue = _queue.Snapshot();
        return changed;
    }
}
