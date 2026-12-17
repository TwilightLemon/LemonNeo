using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Library;

public sealed partial class PlaylistService
{
    // Use the same optimistic validation, mirror rules and rollback as reviewed metadata edits.
    public Task<bool> SaveLyricsPreferenceAsync(PlaylistEntryId entry, Track original,
        ExternalMusicId? preferred, ExternalMusicIdentity? identity, CancellationToken token = default)
    {
        using var mutation = library.BeginMutation();
        var playlist = library.Current.Playlists.FirstOrDefault(p => p.Id == entry.PlaylistId);
        var saved = playlist?.Items.FirstOrDefault(i => i.Id == entry.ItemId)?.Track;
        if (playlist is null || saved is null || saved.Id != original.Id ||
            saved.PreferredLyricsId != original.PreferredLyricsId ||
            !saved.ExternalIdentities.SequenceEqual(original.ExternalIdentities))
            return Task.FromResult(false);

        var choice = WithPreference(saved, preferred, identity);
        var changes = playlist.Items.Where(i => i.Track.Id == original.Id)
            .Select(i => (i.Id, i.Track, InheritPreference(i.Track, choice))).ToArray();
        return SaveMetadataChangesAsync(playlist.Id, changes, token);
    }

    private static bool SameId(ExternalMusicId left, ExternalMusicId right) =>
        MusicCacheIdentity.Normalize(left) == MusicCacheIdentity.Normalize(right);

    private static bool HasId(Track track, ExternalMusicId id) =>
        SameId(MusicCacheIdentity.FromTrackId(track.Id), id) || track.ExternalIds.Any(other => SameId(other, id));

    internal static Track WithPreference(Track track, ExternalMusicId? preferred, ExternalMusicIdentity? identity)
    {
        if (preferred is null)
            return track.PreferredLyricsId is null ? track : track with { PreferredLyricsId = null };

        ValidateExternalId(preferred);
        if (!HasId(track, preferred))
        {
            if (identity is null || !identity.Ids.Any(id => SameId(id, preferred)))
                throw new ArgumentException("The selected lyric source is missing from the recording.");
            foreach (var id in identity.Ids) ValidateExternalId(id);
            var groups = track.ExternalIdentities.ToList();
            // Replace only an unambiguous subset. Never pair IDs from unrelated editions.
            var subsets = groups.Where(g => g.IsSubsetOf(identity)).ToArray();
            if (subsets.Length == 1) groups[groups.IndexOf(subsets[0])] = identity;
            else groups.Add(identity);
            track = track with { ExternalIdentities = groups };
        }
        return track with { PreferredLyricsId = preferred };
    }

    private static Dictionary<MusicItemId, Track> PreferredTracks(Playlist playlist) =>
        playlist.Items.Select(i => i.Track).Where(t => t.PreferredLyricsId is not null)
            .DistinctBy(t => t.Id).ToDictionary(t => t.Id);

    private static Track InheritPreference(Playlist destination, Track track) =>
        InheritPreference(track, destination.Items.FirstOrDefault(i =>
            i.Track.Id == track.Id && i.Track.PreferredLyricsId is not null)?.Track);

    private static Track InheritPreference(Track track, Track? source)
    {
        if (source?.PreferredLyricsId is not { } id) return WithPreference(track, null, null);
        var group = source.ExternalIdentities.FirstOrDefault(g => g.Ids.Any(other => SameId(other, id)));
        return WithPreference(track, id, group);
    }

    private static void ReplaceTrack(Playlist playlist, PlaylistItem item, Track track)
    {
        if (item.Track.Id != track.Id)
        {
            item.Track = InheritPreference(playlist, track);
            return;
        }

        var preferred = item.Track.PreferredLyricsId;
        if (preferred is not null && !HasId(track, preferred))
        {
            foreach (var sibling in playlist.Items.Where(i => i.Track.Id == track.Id))
                sibling.Track = sibling.Track with { PreferredLyricsId = null };
            preferred = null;
        }
        item.Track = track.PreferredLyricsId == preferred ? track : track with { PreferredLyricsId = preferred };
    }

    internal static void RestoreSyncedPreferences(Playlist previous, IReadOnlyList<PlaylistItem> incoming)
    {
        var choices = PreferredTracks(previous);
        if (choices.Count == 0) return;
        var existing = previous.Items.Select(i => i.Id).ToHashSet();
        foreach (var item in incoming)
            if (existing.Contains(item.Id) && choices.TryGetValue(item.Track.Id, out var choice) &&
                !HasId(item.Track, choice.PreferredLyricsId!))
                choices.Remove(item.Track.Id);
        foreach (var item in incoming)
            item.Track = InheritPreference(item.Track, choices.GetValueOrDefault(item.Track.Id));
    }
}
