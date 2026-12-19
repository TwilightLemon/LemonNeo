using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Application.Library;

public sealed partial class PlaylistService
{
    // Use the same optimistic validation, mirror rules and rollback as reviewed metadata edits.
    public Task<bool> SaveLyricsPreferenceAsync(PlaylistEntryId entry, Track original,
        ExternalMusicId? preferred, CancellationToken token = default)
    {
        using var mutation = library.BeginMutation();
        var playlist = library.Current.Playlists.FirstOrDefault(p => p.Id == entry.PlaylistId);
        var saved = playlist?.Items.FirstOrDefault(i => i.Id == entry.ItemId)?.Track;
        if (playlist is null || saved is null || saved.Id != original.Id ||
            saved.PreferredLyricsId != original.PreferredLyricsId)
            return Task.FromResult(false);

        if (preferred is not null) ValidateExternalId(preferred);
        var changes = playlist.Items.Where(i => i.Track.Id == original.Id && i.Track.PreferredLyricsId != preferred)
            .Select(i => (i.Id, i.Track, i.Track with { PreferredLyricsId = preferred })).ToArray();
        return CommitChangesAsync(playlist.Id, changes, lyricsOnly: true, token);
    }

    private static Dictionary<MusicItemId, Track> PreferredTracks(Playlist playlist) =>
        playlist.Items.Select(i => i.Track).Where(t => t.PreferredLyricsId is not null)
            .DistinctBy(t => t.Id).ToDictionary(t => t.Id);

    private static Track InheritPreference(Playlist destination, Track track) =>
        InheritPreference(track, destination.Items.FirstOrDefault(i =>
            i.Track.Id == track.Id && i.Track.PreferredLyricsId is not null)?.Track);

    private static Track InheritPreference(Track track, Track? source) =>
        track.PreferredLyricsId == source?.PreferredLyricsId
            ? track : track with { PreferredLyricsId = source?.PreferredLyricsId };

    private static void ReplaceTrack(Playlist playlist, PlaylistItem item, Track track) =>
        item.Track = item.Track.Id == track.Id
            ? InheritPreference(track, item.Track)
            : InheritPreference(playlist, track);

    internal static void RestoreSyncedPreferences(Playlist previous, IReadOnlyList<PlaylistItem> incoming)
    {
        var choices = PreferredTracks(previous);
        foreach (var item in incoming)
            item.Track = InheritPreference(item.Track, choices.GetValueOrDefault(item.Track.Id));
    }
}
