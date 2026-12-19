using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Infrastructure.Library;
using LemonNeo.Infrastructure.Plugins;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class LocalMusicImportServiceTests : IDisposable
{
    private readonly string _root = Directory.CreateTempSubdirectory("LemonNeo-import-").FullName;
    private readonly LibraryService _library;
    private readonly PlaylistService _playlists;
    private readonly PlaylistSyncService _sync;
    private readonly LocalMusicImportService _import;

    public LocalMusicImportServiceTests()
    {
        _library = new LibraryService(new JsonLibraryRepository(() => Path.Combine(_root, "library")));
        _playlists = new PlaylistService(_library, new FractionalPlaylistOrderingService());
        var registry = new ProviderRegistry();
        var folders = new FolderImportService(LemonNeo.Audio.AudioFormats.Extensions, _playlists, () => _root,
            NullLogger<FolderImportService>.Instance);
        _sync = new PlaylistSyncService(_library, _playlists, new(registry, _playlists), folders, registry);
        _import = new LocalMusicImportService(_library, _playlists, folders, _sync);
    }

    [Fact]
    public async Task UntaggedFilesKeepTheWholeStemWithoutGuessingAnArtist()
    {
        var name = "01. G-DRAGON - POWER (Live)";
        var playlist = (await _import.ImportAsync([Write(name + ".wav")], [], "Default")).Destination!;
        var track = Assert.Single(playlist.Items).Track;
        Assert.Equal(name, track.Title);
        Assert.Empty(track.Artists);
        Assert.Null(track.Album);
        Assert.Equal(name, Providers.MetadataService.GetTrackSearchKeyword(track));
    }

    [Theory]
    [InlineData("Tagged", "Performer", "Tagged Performer")]
    [InlineData("Song", null, "Artist - Song")]
    [InlineData(null, "Artist", "Artist - Song")]
    [InlineData(null, null, "Artist - Song")]
    public async Task WaveTagsOverrideFieldsIndividually(string? title, string? performer, string query)
    {
        var path = Write("Artist - Song.wav");
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write("RIFF"u8);
            writer.Write(16036);
            writer.Write("WAVEfmt "u8);
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(8000);
            writer.Write(16000);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8);
            writer.Write(16000);
            writer.Write(new byte[16000]);
        }
        using (var audio = TagLib.File.Create(path))
        {
            if (title is not null) audio.Tag.Title = title;
            if (performer is not null) audio.Tag.Performers = [performer];
            audio.Tag.AlbumArtists = ["Various Artists"];
            audio.Tag.Album = "Record";
            audio.Save();
        }

        var result = await _import.ImportAsync([path], [], "Default");
        var track = Assert.Single(result.Destination!.Items).Track;
        Assert.Equal(title ?? "Artist - Song", track.Title);
        Assert.Equal(performer is null ? [] : new[] { performer }, track.Artists.Select(a => a.Name));
        Assert.Equal("Record", track.Album?.Title);
        Assert.Equal(TimeSpan.FromSeconds(1), track.Duration);
        Assert.Equal(query, Providers.MetadataService.GetTrackSearchKeyword(track));
    }

    [Fact]
    public async Task DefaultSurvivesRenameReloadAndLanguageChangeWithoutClaimingNamesakesOrCopies()
    {
        var namesake = _playlists.Create("我的歌单");
        var result = await _import.ImportAsync([Write("one.wav")], [], "我的歌单");
        var playlist = Assert.IsType<Playlist>(result.Destination);
        Assert.NotEqual(namesake.Id, playlist.Id);
        Assert.Empty(namesake.Items);
        _playlists.Update(playlist.Id, "Renamed", null);
        Assert.False(_playlists.CreateEditableCopy(playlist.Id).IsDefaultImportPlaylist);
        await _library.SaveAsync();
        await _library.LoadAsync();

        var next = await _import.ImportAsync([Write("two.wav")], [], "My Playlist");
        var target = Assert.Single(_library.Current.Playlists, p => p.IsDefaultImportPlaylist);
        Assert.Same(next.Destination, target);
        Assert.Equal(playlist.Id, target.Id);
        Assert.Equal("Renamed", target.Name);
        Assert.Equal(["two", "one"], Titles(target));

        _playlists.Delete(target.Id);
        var replacement = await _import.ImportAsync([Write("three.wav")], [], "My Playlist");
        Assert.Equal("My Playlist", replacement.Destination?.Name);
        Assert.NotEqual(target.Id, replacement.Destination?.Id);
    }

    [Fact]
    public async Task InsertsInDropOrderAroundStableItemsAndSkipsUnsupportedFiles()
    {
        var playlist = _playlists.Create("Editable");
        await _import.ImportAsync([Write("a.wav"), Write("b.wav")], [], "Default", playlist.Id);
        var anchor = playlist.Items[0].Id;
        _playlists.Move(playlist.Id, anchor, 2);
        var result = await _import.ImportAsync([Write("z.WAV"), Write("notes.txt"), Write("c.wav")],
            [], "Default", playlist.Id, anchor);
        Assert.Equal(2, result.ImportedTracks);
        Assert.Equal(1, result.SkippedFiles);
        await _import.ImportAsync([Write("d.wav")], [], "Default", playlist.Id, anchor, after: true);
        await _library.LoadAsync();
        var saved = Assert.Single(_library.Current.Playlists);
        Assert.False(saved.IsDefaultImportPlaylist);
        Assert.Equal(["b", "z", "c", "a", "d"], Titles(saved));
        Assert.All(saved.Items, item => Assert.Equal("local", item.Track.Id.ProviderId));
    }

    [Fact]
    public async Task SaveOrderRequiresCompleteEditableList()
    {
        var p = (await _import.ImportAsync([Write("a.wav"), Write("b.wav")], [], "Default")).Destination!;
        var ids = p.Items.Select(i => i.Id).Reverse().ToArray();
        Assert.Throws<ArgumentException>(() => _playlists.SaveOrder(p.Id, [ids[0], ids[0]]));
        Assert.Throws<ArgumentException>(() => _playlists.SaveOrder(p.Id, [ids[0]]));
        _playlists.SaveOrder(p.Id, ids);
        await _library.SaveAsync();
        await _library.LoadAsync();
        Assert.Equal(["b", "a"], Titles(_playlists.GetRequired(p.Id)));
        var folder = Directory.CreateDirectory(Path.Combine(_root, "Album")).FullName;
        var synced = (await _import.ImportAsync([], [folder], "Default")).Destination!;
        Assert.Throws<InvalidOperationException>(() => _playlists.SaveOrder(synced.Id, []));
    }

    [Fact]
    public async Task TransferPreservesOccurrenceAndRequestedOrderAcrossReload()
    {
        var source = (await _import.ImportAsync([Write("a.wav"), Write("b.wav")], [], "First")).Destination!;
        var target = _playlists.Create("Other");
        await _import.ImportAsync([Write("c.wav")], [], "First", target.Id);
        var ids = source.Items.Select(i => i.Id).Reverse().ToArray();
        await _playlists.TransferAsync(source.Id, target.Id, ids, true);
        await _library.LoadAsync();
        Assert.Empty(_playlists.GetRequired(source.Id).Items);
        var saved = _playlists.GetRequired(target.Id);
        Assert.Equal(["b", "a", "c"], Titles(saved));
        Assert.Contains(saved.Items, i => i.Id == ids[0]);
    }

    [Fact]
    public async Task CancelReviewLeavesLooseFilesAndFoldersUnchanged()
    {
        var file = Write("again.wav");
        await _import.ImportAsync([file], [], "Default");
        var result = await _import.ImportAsync([file], [_root], "Default", review: async (_, saved, incoming) =>
        {
            Assert.Single(PlaylistDuplicates.Incoming(saved, incoming));
            await Task.Yield();
            return null;
        });
        Assert.Null(result.Destination);
        Assert.Single(Assert.Single(_library.Current.Playlists).Items);
    }

    [Fact]
    public async Task MixedDropCreatesSeparateRecursiveMirrorsAndKeepsLooseTracksEditable()
    {
        var album = Directory.CreateDirectory(Path.Combine(_root, "Album")).FullName;
        var other = Directory.CreateDirectory(Path.Combine(_root, "Other")).FullName;
        var disc = Directory.CreateDirectory(Path.Combine(album, "Disc")).FullName;
        Write(Path.Combine(disc, "track.wav"));
        Write(Path.Combine(disc, "cover.jpg"));
        var result = await _import.ImportAsync([Write("loose.wav")], [album, other], "Default");
        Assert.Equal(2, result.ImportedTracks);
        Assert.Equal(["loose"], Titles(result.Destination!));
        await _library.LoadAsync();
        Assert.Equal(2, _library.Current.Mirrors.Count);
        var folder = Assert.Single(_library.Current.Playlists, p => p.Name == "Album");
        Assert.Equal(["track"], Titles(folder));
        Assert.True(_sync.GetMirror(folder.Id) is
            { IsPaused: false, Recursive: true, SourceKind: PlaylistSourceKind.Folder });
        Assert.False(folder.IsDefaultImportPlaylist);
        var repeated = await _import.ImportAsync([], [album], "Default");
        Assert.Same(folder, repeated.Destination);
        Assert.Equal(3, _library.Current.Playlists.Count);
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            _import.ImportAsync([Write("new.wav")], [], "Default", folder.Id));
        Assert.Single(folder.Items);
    }

    [Fact]
    public async Task NoDefaultIsCreatedWhenNothingCanBeImportedOrSavingFails()
    {
        var result = await _import.ImportAsync([Write("notes.txt")], [], "Default");
        Assert.Null(result.Destination);
        Assert.Empty(_library.Current.Playlists);
        Write("library"); // Prevent the JSON repository from creating its directory.
        await Assert.ThrowsAsync<LemonNeo.Core.Exceptions.LibraryException>(() =>
            _import.ImportAsync([Write("music.wav")], [], "Default"));
        Assert.Empty(_library.Current.Playlists);
    }

    private string Write(string name)
    {
        var path = Path.Combine(_root, name);
        File.WriteAllBytes(path, []);
        return path;
    }

    private static IEnumerable<string> Titles(Playlist playlist) => playlist.Items
        .OrderBy(i => FractionalPlaylistOrderingService.Parse(i.SortKey)).Select(i => i.Track.Title);

    public void Dispose() => Directory.Delete(_root, recursive: true);
}
