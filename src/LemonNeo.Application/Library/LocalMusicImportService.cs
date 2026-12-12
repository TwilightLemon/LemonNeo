using LemonNeo.Core.Library;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Library;

public sealed record LocalMusicImportResult(Playlist? Destination, int ImportedTracks, int SkippedFiles);

/// <summary>Imports loose tracks and synced folders in one library save.</summary>
public sealed class LocalMusicImportService(
    LibraryService library,
    PlaylistService playlists,
    FolderImportService folders,
    PlaylistSyncService sync)
{
    public async Task<LocalMusicImportResult> ImportAsync(
        IReadOnlyList<string> files, IReadOnlyList<string> directories, string defaultPlaylistName,
        Guid? playlistId = null, Guid? targetItemId = null, bool after = false,
        CancellationToken cancellationToken = default,
        Func<string, Track[], Track[], Task<Track[]?>>? review = null)
    {
        var source = library.Current;
        var (audio, scans) = await Task.Run(async () =>
        {
            var audio = folders.ScanFiles(files, cancellationToken);
            var scans = new List<FolderScanResult>();
            foreach (var directory in directories)
            {
                cancellationToken.ThrowIfCancellationRequested();
                scans.Add(await folders.ScanAsync(directory, cancellationToken: cancellationToken));
            }
            return (audio, scans);
        }, cancellationToken);

        var tracks = audio.Tracks.ToArray();
        if (review is not null && tracks.Length > 0 && ReferenceEquals(source, library.Current))
        {
            var target = playlistId is { } selected ? playlists.GetRequired(selected) : playlists.DefaultImportPlaylist;
            var approved = await review(target?.Name ?? defaultPlaylistName,
                target?.Items.Select(i => i.Track).ToArray() ?? [], tracks);
            if (approved is null) return new(null, 0, 0);
            tracks = approved;
        }

        using var lease = await sync.AcquireLibraryChangeAsync(cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(source, library.Current))
            throw new InvalidOperationException("The music library changed during import.");

        var existing = source.Playlists.Select(p => p.Id).ToHashSet();
        var created = new List<Guid>();
        IReadOnlyList<PlaylistItem> added = [];
        Playlist? destination = null;
        var imported = 0;
        try
        {
            if (tracks.Length > 0)
            {
                destination = playlistId is { } id
                    ? playlists.GetRequired(id)
                    : playlists.GetOrCreateDefaultImportPlaylist(defaultPlaylistName);
                if (!existing.Contains(destination.Id)) created.Add(destination.Id);
                added = playlists.InsertRange(destination.Id, tracks, targetItemId, after);
                imported = added.Count;
            }
            foreach (var scan in scans)
            {
                var playlist = sync.ImportFolder(scan, scan.SuggestedPlaylistName, null);
                destination ??= playlist;
                if (!existing.Add(playlist.Id)) continue;
                created.Add(playlist.Id);
                imported += scan.Tracks.Count;
            }
            if (added.Count > 0 || created.Count > 0)
                await library.SaveAsync(CancellationToken.None);
        }
        catch
        {
            if (ReferenceEquals(source, library.Current))
            {
                if (destination is not null && !created.Contains(destination.Id))
                    foreach (var item in added) playlists.Remove(destination.Id, item.Id);
                foreach (var id in created) playlists.Delete(id);
            }
            throw;
        }
        return new(destination, imported, audio.SkippedFiles.Count);
    }
}
