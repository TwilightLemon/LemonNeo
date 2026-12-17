using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Application.Library;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using LemonNeo.Infrastructure.Library;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaylistSyncServiceTests
{
    [Fact]
    public async Task BatchSaveOnlyTouchesSelectedOccurrencesAndRejectsStalePreviewsAsAWhole()
    {
        using var fixture = new Fixture();
        var a = Song("a");
        var playlist = fixture.Import(Snapshot(a, a, Song("b")));
        var first = playlist.Items[0];
        var second = playlist.Items[1];
        var third = playlist.Items[2];
        var original = first.Track;
        var edited = second.Track with { Album = new() { Title = "Album" } };
        var idsOnly = third.Track with { ExternalIds = [new("netease", "123")] };
        Assert.True(await fixture.Playlists.SaveMetadataChangesAsync(playlist.Id,
            [(second.Id, second.Track, edited), (third.Id, third.Track, idsOnly)]));
        Assert.Same(original, first.Track);
        Assert.Same(edited, second.Track);
        Assert.True(second.HasMetadataOverride);
        Assert.False(third.HasMetadataOverride);
        var stale = second.Track;
        fixture.Playlists.AddExternalId(playlist.Id, second.Id, new("test-id", "new"));
        Assert.False(await fixture.Playlists.SaveMetadataChangesAsync(playlist.Id,
            [(first.Id, original, edited), (second.Id, stale, original)]));
        Assert.Same(original, first.Track);
        Assert.Contains(new ExternalMusicId("test-id", "new"), second.Track.ExternalIds);
    }

    [Fact]
    public async Task BatchSaveRollsBackEditsOnStorageFailure()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        var item = playlist.Items.Single();
        var original = item.Track;
        var before = playlist.UpdatedAt;
        fixture.Repository.FailSave = true;
        await Assert.ThrowsAsync<IOException>(() => fixture.Playlists.SaveMetadataChangesAsync(playlist.Id,
            [(item.Id, original, original with { Title = "Edited" })]));
        Assert.Same(original, item.Track);
        Assert.Equal(before, playlist.UpdatedAt);
        Assert.False(item.HasMetadataOverride);
    }

    [Fact]
    public async Task RemoveTrackRestoresAllOccurrencesInPlaceOnStorageFailure()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Playlists.Create("Favorites");
        var track = Song("a");
        var entries = fixture.Playlists.AddRange(playlist.Id, [track, Song("b"), track]);
        var before = playlist.UpdatedAt;
        fixture.Repository.FailSave = true;

        await Assert.ThrowsAsync<IOException>(() => fixture.Playlists.RemoveTrackAsync(playlist.Id, track.Id));

        Assert.Equal(entries, playlist.Items);
        Assert.Equal(before, playlist.UpdatedAt);
    }

    [Fact]
    public async Task UpdatesMembershipOrderAndMetadataWhilePreservingOccurrencesAndEnrichedIds()
    {
        using var fixture = new Fixture();
        var a = Song("a");
        var playlist = fixture.Import(Snapshot(a, Song("b"), a));
        var ids = playlist.Items.Select(item => item.Id).ToArray();
        playlist.DecodeProfile = new() { Speed = 1.1 };
        playlist.Items[0].DecodeProfile = new() { Speed = 1.25 };
        fixture.Playlists.EnrichExternalIds(playlist.Id, ids[0], [new("isrc", "enriched")]);
        fixture.Provider.Remote = Snapshot(a with { Title = "Updated" }, a, Song("c")) with { Name = "Renamed" };

        var result = await fixture.Sync.SynchronizeAsync(playlist.Id);

        Assert.True(result.Succeeded);
        Assert.True(result.Changed);
        Assert.Equal("Renamed", playlist.Name);
        Assert.Equal(["a", "a", "c"], playlist.Items.Select(item => item.Track.Id.RemoteId));
        Assert.Equal([ids[0], ids[2]], playlist.Items.Take(2).Select(item => item.Id));
        Assert.Equal(1.1, playlist.DecodeProfile?.Speed);
        Assert.Equal(1.25, playlist.Items[0].DecodeProfile?.Speed);
        Assert.Null(playlist.Items[1].DecodeProfile);
        Assert.Equal("Updated", playlist.Items[0].Track.Title);
        Assert.Contains(new ExternalMusicId("isrc", "enriched"), playlist.Items[0].Track.ExternalIds);
        Assert.Equal(3, playlist.Items.Select(item => item.Id).Distinct().Count());
        var same = await fixture.Sync.SynchronizeAsync(playlist.Id);
        Assert.True(same.Succeeded);
        Assert.False(same.Changed);

        var copy = fixture.Playlists.CreateEditableCopy(playlist.Id);
        Assert.Equal(playlist.DecodeProfile, copy.DecodeProfile);
        Assert.Equal(playlist.Items[0].DecodeProfile, copy.Items[0].DecodeProfile);
    }

    [Theory]
    [InlineData("incomplete")]
    [InlineData("missing")]
    [InlineData("exception")]
    [InlineData("wrong-source")]
    public async Task KeepsLastSuccessfulSnapshotWhenSourceCannotBeTrusted(string failure)
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        var before = fixture.Sync.GetMirror(playlist.Id)!;
        fixture.Provider.Remote = failure switch
        {
            "incomplete" => Snapshot() with { IsComplete = false },
            "missing" => null,
            "wrong-source" => Snapshot() with { Id = "different" },
            _ => Snapshot()
        };
        if (failure == "exception") fixture.Provider.Read = _ => throw new IOException("Offline");

        var result = await fixture.Sync.SynchronizeAsync(playlist.Id);

        Assert.False(result.Succeeded);
        Assert.NotNull(result.Error);
        Assert.Equal("a", Assert.Single(playlist.Items).Track.Id.RemoteId);
        Assert.Equal(before.LastSynchronizedAt, fixture.Sync.GetMirror(playlist.Id)!.LastSynchronizedAt);
        Assert.Equal(before.ContentFingerprint, fixture.Sync.GetMirror(playlist.Id)!.ContentFingerprint);
    }

    [Fact]
    public async Task AcceptsConfirmedEmptyPlaylistAndClearsOldErrorsOnRecovery()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        fixture.Provider.Remote = Snapshot() with { IsComplete = false };
        await fixture.Sync.SynchronizeAsync(playlist.Id);
        fixture.Provider.Remote = Snapshot();
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Empty(playlist.Items);
        Assert.Null(fixture.Sync.GetMirror(playlist.Id)!.LastError);
    }

    [Fact]
    public async Task PausesAutomaticSyncButAllowsManualSyncAndPreservesIndividualPauseAcrossGlobalResume()
    {
        using var fixture = new Fixture();
        var first = fixture.Import(Snapshot(Song("a")));
        var second = fixture.Import(Snapshot(Song("a")) with { Id = "second" });
        fixture.Provider.Read = id => Task.FromResult<RemotePlaylist?>(Snapshot(Song("b")) with { Id = id });
        await fixture.Sync.SetPausedAsync(first.Id, true);
        await fixture.Sync.SetPausedAsync(null, true);
        Assert.All(await fixture.Sync.SynchronizeAllAsync(automatic: true), result => Assert.True(result.Skipped));
        Assert.Equal(0, fixture.Provider.Requests);
        Assert.All(await fixture.Sync.SynchronizeAllAsync(), result => Assert.True(result.Succeeded));
        Assert.True(fixture.Library.Current.IsPlaylistSyncPaused);
        await fixture.Sync.SetPausedAsync(null, false);
        Assert.True(fixture.Sync.GetMirror(first.Id)!.IsPaused);
        Assert.False(fixture.Sync.GetMirror(second.Id)!.IsPaused);
        var results = await fixture.Sync.SynchronizeAllAsync(automatic: true);
        Assert.True(results[0].Skipped);
        Assert.True(results[1].Succeeded);
    }

    [Theory]
    [InlineData("pause")]
    [InlineData("pause-all")]
    [InlineData("detach")]
    [InlineData("delete")]
    [InlineData("switch-library")]
    [InlineData("switch-account")]
    public async Task DiscardsInFlightReadsWhenTheirDestinationOrSourceChanges(string action)
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<RemotePlaylist?>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Provider.Read = _ => { started.SetResult(); return response.Task; };
        var pending = fixture.Sync.SynchronizeAsync(playlist.Id, automatic: true);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        switch (action)
        {
            case "pause": await fixture.Sync.SetPausedAsync(playlist.Id, true); break;
            case "pause-all": await fixture.Sync.SetPausedAsync(null, true); break;
            case "detach": await fixture.Sync.DetachAsync(playlist.Id); break;
            case "delete": fixture.Playlists.Delete(playlist.Id); break;
            case "switch-library": fixture.Library.Replace(new MusicLibrary()); break;
            case "switch-account": fixture.Provider.State = new(true, UserId: "other-account"); break;
        }
        response.SetResult(Snapshot(Song("b")));
        var result = await pending;
        Assert.False(result.Succeeded);
        Assert.Equal("a", Assert.Single(playlist.Items).Track.Id.RemoteId);
        if (action == "delete") Assert.Null(fixture.Sync.GetMirror(playlist.Id));
        if (action == "switch-account") Assert.NotNull(result.Error);
    }

    [Fact]
    public async Task RejectsChangedAccountsBeforeSendingAnyRequest()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        fixture.Provider.State = new(true, UserId: "other-account");
        Assert.False((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal(0, fixture.Provider.Requests);
        Assert.Throws<InvalidOperationException>(() => fixture.Sync.ImportRemote(Snapshot(), "account"));
    }

    [Fact]
    public async Task PausingDuringManualSyncDoesNotCancelItOrLosePauseSetting()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<RemotePlaylist?>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Provider.Read = _ => { started.SetResult(); return response.Task; };
        var pending = fixture.Sync.SynchronizeAsync(playlist.Id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await fixture.Sync.SetPausedAsync(playlist.Id, true);
        response.SetResult(Snapshot(Song("b")));
        Assert.True((await pending).Succeeded);
        Assert.True(fixture.Sync.GetMirror(playlist.Id)!.IsPaused);
        Assert.Equal("b", Assert.Single(playlist.Items).Track.Id.RemoteId);
    }

    [Fact]
    public async Task QueuedSyncDoesNotTouchReplacementLibraryWithMatchingPlaylistIds()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        using var lease = await fixture.Sync.AcquireLibraryChangeAsync();
        var pending = fixture.Sync.SynchronizeAsync(playlist.Id);
        fixture.Library.Replace(new MusicLibrary
        {
            Playlists = [new() { Id = playlist.Id, Name = "Other library" }],
            Mirrors = [fixture.Sync.GetMirror(playlist.Id)!]
        });
        lease.Dispose();
        Assert.True((await pending).Skipped);
        Assert.Equal(0, fixture.Provider.Requests);
    }

    [Fact]
    public async Task SerializesConcurrentManualAndAutomaticRequests()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        var active = 0;
        var maximum = 0;
        fixture.Provider.Read = async _ =>
        {
            maximum = Math.Max(maximum, Interlocked.Increment(ref active));
            await Task.Delay(20);
            Interlocked.Decrement(ref active);
            return Snapshot(Song("b"));
        };
        var results = await Task.WhenAll(fixture.Sync.SynchronizeAsync(playlist.Id),
            fixture.Sync.SynchronizeAsync(playlist.Id, automatic: true));
        Assert.All(results, result => Assert.True(result.Succeeded));
        Assert.Equal(1, maximum);
        Assert.Single(playlist.Items);
    }

    [Fact]
    public async Task FollowsRemoteArtworkAndKeepsTheKnownCoverWhenTheSourceOmitsIt()
    {
        using var fixture = new Fixture();
        var source = Snapshot(Song("a")) with { ArtworkUri = new Uri("https://example.com/first.png") };
        var playlist = fixture.Import(source);
        Assert.Equal(source.ArtworkUri, playlist.ArtworkUri);
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.UpdateArtwork(playlist.Id, null));

        var replacement = new Uri("https://example.com/second.png");
        fixture.Provider.Remote = source with { ArtworkUri = replacement };
        fixture.Repository.FailSave = true;
        Assert.False((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal(source.ArtworkUri, playlist.ArtworkUri);

        fixture.Repository.FailSave = false;
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Changed);
        Assert.Equal(replacement, playlist.ArtworkUri);
        fixture.Provider.Remote = source with { ArtworkUri = null };
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal(replacement, playlist.ArtworkUri);

        var copy = fixture.Playlists.CreateEditableCopy(playlist.Id);
        Assert.Equal(replacement, copy.ArtworkUri);
        fixture.Playlists.UpdateArtwork(copy.Id, null);
        Assert.Null(copy.ArtworkUri);
        Assert.Equal(replacement, playlist.ArtworkUri);
    }

    [Fact]
    public async Task ReadOnlyGuardCoversEditingWhileCopyAndDetachAllowLocalChanges()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        var item = playlist.Items[0];
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.Add(playlist.Id, Song("b")));
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.AddRange(playlist.Id, [Song("b")]));
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.Remove(playlist.Id, item.Id));
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.Update(playlist.Id, "Name", null));
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.UpdateTrack(playlist.Id, item.Id, Song("b")));
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.Move(playlist.Id, item.Id, 1));
        Assert.Throws<InvalidOperationException>(() => fixture.Playlists.Reorder(playlist.Id, [item.Id], item.Id, false));
        var copy = fixture.Playlists.CreateEditableCopy(playlist.Id);
        fixture.Playlists.Add(copy.Id, Song("b"));
        Assert.Single(playlist.Items);
        Assert.Equal(2, copy.Items.Count);
        Assert.False(fixture.Playlists.IsReadOnly(copy.Id));
        await fixture.Sync.DetachAsync(playlist.Id);
        fixture.Playlists.Remove(playlist.Id, item.Id);
        Assert.Empty(playlist.Items);
    }

    [Fact]
    public async Task FailedPersistenceRestoresPreviousContentAndCanRetry()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Import(Snapshot(Song("a")));
        await fixture.Library.SaveAsync();
        var before = fixture.Sync.GetMirror(playlist.Id)!;
        fixture.Provider.Remote = Snapshot(Song("b"));
        fixture.Repository.FailSave = true;
        Assert.False((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal("a", Assert.Single(playlist.Items).Track.Id.RemoteId);
        Assert.Equal(before.ContentFingerprint, fixture.Sync.GetMirror(playlist.Id)!.ContentFingerprint);
        fixture.Repository.FailSave = false;
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal("b", Assert.Single(playlist.Items).Track.Id.RemoteId);
    }

    [Theory]
    [InlineData("local")]
    [InlineData("synced")]
    [InlineData("paused")]
    public async Task MatchingAndExternalIdEditingAreAllowedInEverySyncMode(string mode)
    {
        using var fixture = new Fixture();
        var original = Song("a") with { ExternalIds = [new("native", "original", "song")] };
        var playlist = fixture.Import(Snapshot(original));
        if (mode == "local") await fixture.Sync.DetachAsync(playlist.Id);
        if (mode == "paused") await fixture.Sync.SetPausedAsync(playlist.Id, true);
        var item = Assert.Single(playlist.Items);

        fixture.Playlists.UpdateMetadata(playlist.Id, item.Id, original with { Title = "Matched title" });
        fixture.Playlists.UpdateExternalId(playlist.Id, item.Id, new("NATIVE", "corrected", "song"));
        fixture.Playlists.AddExternalId(playlist.Id, item.Id, new("isrc", "local-isrc"));
        Assert.True(fixture.Playlists.RemoveExternalId(playlist.Id, item.Id, "native", "song"));

        Assert.Equal("Matched title", item.Track.Title);
        Assert.Equal(original.Id, item.Track.Id);
        Assert.Equal([new ExternalMusicId("isrc", "local-isrc")], item.Track.ExternalIds);
        Assert.Throws<ArgumentException>(() => fixture.Playlists.UpdateMetadata(playlist.Id, item.Id, Song("different")));
        if (mode != "local")
            Assert.Throws<InvalidOperationException>(() => fixture.Playlists.UpdateTrack(playlist.Id, item.Id, Song("different")));
    }

    [Fact]
    public async Task SourceRefreshRestoresSourceIdsAndKeepsLocalOnlyIdsAndMatchedMetadata()
    {
        using var fixture = new Fixture();
        var original = Song("a") with
        {
            ExternalIds = [new("native", "original", "song"), new("isrc", "source-isrc")]
        };
        var playlist = fixture.Import(Snapshot(original, Song("b")));
        var itemId = playlist.Items[0].Id;
        fixture.Playlists.UpdateMetadata(playlist.Id, itemId, original with
        {
            Title = "Matched title", Artists = [new() { Name = "Matched artist" }]
        });
        fixture.Playlists.UpdateExternalId(playlist.Id, itemId, new("native", "corrected", "song"));
        fixture.Playlists.RemoveExternalId(playlist.Id, itemId, "isrc", null);
        fixture.Playlists.AddExternalId(playlist.Id, itemId, new("spotify", "local-spotify"));

        var repository = new JsonLibraryRepository(() => fixture.Root);
        var persisted = new LibraryService(repository);
        persisted.Replace(fixture.Library.Current);
        await persisted.SaveAsync();
        fixture.Library.Replace(await new LibraryService(repository).LoadAsync());
        fixture.Provider.Remote = Snapshot(Song("b") with { Title = "B updated" }, original with
        {
            Title = "Source title changed",
            ExternalIds = [new("native", "source-changed", "song"), new("isrc", "source-isrc"), new("fresh", "new")]
        });

        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);

        var updated = fixture.Playlists.GetRequired(playlist.Id);
        Assert.Equal("B updated", updated.Items[0].Track.Title);
        var matched = updated.Items[1];
        Assert.Equal(itemId, matched.Id);
        Assert.Equal(original.Id, matched.Track.Id);
        Assert.Equal("Matched title", matched.Track.Title);
        Assert.Equal("Matched artist", Assert.Single(matched.Track.Artists).Name);
        Assert.Contains(new ExternalMusicId("native", "source-changed", "song"), matched.Track.ExternalIds);
        Assert.DoesNotContain(new ExternalMusicId("native", "corrected", "song"), matched.Track.ExternalIds);
        Assert.Contains(new ExternalMusicId("spotify", "local-spotify"), matched.Track.ExternalIds);
        Assert.Contains(new ExternalMusicId("fresh", "new"), matched.Track.ExternalIds);
        Assert.Contains(new ExternalMusicId("isrc", "source-isrc"), matched.Track.ExternalIds);
        fixture.Playlists.EnrichExternalIds(playlist.Id, matched.Id, [new("isrc", "rediscovered")]);
        Assert.Equal("source-isrc", Assert.Single(matched.Track.ExternalIds, id => id.Namespace == "isrc").Value);
    }

    [Fact]
    public async Task PlaybackEnrichmentCanRestoreRemovedIdsAcrossMatchingPlaylistEntries()
    {
        using var fixture = new Fixture();
        var original = Song("a") with { ExternalIds = [new("native", "queue-id", "song-id")] };
        var removed = new ExternalMusicId("isrc", "old");
        var discovered = new ExternalMusicId("alternative", "new", "song-id");
        var existing = new ExternalMusicId("ALTERNATIVE", "new", "SONG-ID");
        var mirror = fixture.Import(Snapshot(original with { ExternalIds = [.. original.ExternalIds, removed] }, original));
        fixture.Playlists.RemoveExternalId(mirror.Id, mirror.Items[0].Id, removed.Namespace, removed.Kind);
        var local = fixture.Playlists.Create("Local");
        fixture.Playlists.Add(local.Id, original with { ExternalIds = [.. original.ExternalIds, existing] });
        fixture.Playlists.Add(local.Id, original);
        fixture.Playlists.Add(local.Id, Song("b"));
        await fixture.Library.SaveAsync();

        var updated = original with
        {
            ExternalIds = [new("NATIVE", "queue-id", "SONG-ID"), discovered, removed]
        };
        Assert.True(fixture.Playlists.EnrichExternalIds(original, updated));
        await fixture.Library.SaveAsync();

        var saved = fixture.Repository.LastSave!.ChangedPlaylists;
        var savedMirror = saved.Single(playlist => playlist.Id == mirror.Id);
        Assert.All(savedMirror.Items, item =>
        {
            Assert.Equal([original.ExternalIds[0], discovered, removed], item.Track.ExternalIds);
            Assert.False(item.HasMetadataOverride);
        });
        var savedLocal = saved.Single(playlist => playlist.Id == local.Id);
        Assert.Equal([original.ExternalIds[0], existing, removed], savedLocal.Items[0].Track.ExternalIds);
        Assert.Equal([original.ExternalIds[0], discovered, removed], savedLocal.Items[1].Track.ExternalIds);
        Assert.Empty(savedLocal.Items[2].Track.ExternalIds);
        Assert.False(fixture.Playlists.EnrichExternalIds(original, updated));
    }

    [Fact]
    public void LateExpansionCannotUndoEditsOrExtendAnIndependentlyCuratedCopy()
    {
        using var fixture = new Fixture();
        var service = fixture.Playlists;
        var playlist = service.Create("Local");
        var original = Song("a") with { ExternalIds = [new("file", "song.wav", "path")] };
        var edited = service.Add(playlist.Id, original);
        var removed = service.Add(playlist.Id, original);
        var other = service.Add(playlist.Id, original with
        {
            ExternalIds = [.. original.ExternalIds, new("netease", "curated", "song-id")]
        });
        var expanded = original with
        {
            ExternalIds = [.. original.ExternalIds, new("qqmusic", "mid", "song-mid"), new("qqmusic", "1", "song-id")]
        };
        service.UpdateTrack(playlist.Id, edited.Id, original with
        {
            ExternalIds = [.. original.ExternalIds, new("qqmusic", "different", "song-mid")]
        });
        service.RemoveExternalId(playlist.Id, removed.Id, "file", "path");
        Assert.False(service.EnrichExternalIds(original, expanded));
        Assert.Empty(removed.Track.ExternalIds);
        Assert.Equal("different", edited.Track.ExternalIds.Last().Value);
        Assert.Equal("curated", other.Track.ExternalIds.Last().Value);

        var restored = service.Add(playlist.Id, expanded);
        service.RemoveExternalId(playlist.Id, restored.Id, "qqmusic", "song-id");
        Assert.True(service.EnrichExternalIds(restored.Track, expanded));
        Assert.Equal(expanded.ExternalIds, restored.Track.ExternalIds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SyncAndStoragePreserveIndependentRecordingGroups(bool alternativeFirst)
    {
        using var fixture = new Fixture();
        static ExternalMusicIdentity Group(string song, string hash) =>
            new([new("kugou", hash, "audio-hash"), new("kugou", song, "song-id")]);
        var original = Song("a") with { ExternalIdentities = [Group("1", "old")] };
        var playlist = fixture.Import(Snapshot(original));
        var item = Assert.Single(playlist.Items);
        fixture.Playlists.UpdateExternalIdentities(playlist.Id, item.Id, alternativeFirst
            ? [Group("2", "shared"), Group("1", "old")]
            : [Group("1", "old"), Group("2", "shared")]);
        fixture.Provider.Read = _ => Task.FromResult<RemotePlaylist?>(
            Snapshot(original with { ExternalIdentities = [Group("1", "shared")] }));
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        var storage = new LibraryService(new JsonLibraryRepository(() => fixture.Root));
        storage.Replace(fixture.Library.Current);
        await storage.SaveAsync();
        var saved = (await storage.LoadAsync()).Playlists.Single().Items.Single().Track;
        Assert.Equal([Group("1", "shared"), Group("2", "shared")], saved.ExternalIdentities);
    }

    [Fact]
    public async Task LegacyIdHistoryIsIgnoredOnLoadAndDroppedOnSave()
    {
        using var fixture = new Fixture();
        var playlist = fixture.Playlists.Create("Download");
        var song = Song("a") with { ExternalIds = [new("file", "song.flac", "path")] };
        fixture.Playlists.Add(playlist.Id, song);
        var storage = new LibraryService(new JsonLibraryRepository(() => fixture.Root));
        storage.Replace(fixture.Library.Current);
        await storage.SaveAsync();
        var path = Path.Combine(fixture.Root, "playlists", $"{playlist.Id:N}.json");
        var json = System.Text.Json.Nodes.JsonNode.Parse(await File.ReadAllTextAsync(path))!;
        const string legacyField = "externalIdOverrides";
        json["items"]![0]![legacyField] = System.Text.Json.Nodes.JsonNode.Parse(
            """[{"namespace":"qqmusic","kind":"song-id"},{"namespace":"qqmusic","kind":"song-mid"}]""");
        await File.WriteAllTextAsync(path, json.ToJsonString());

        var library = await storage.LoadAsync();
        var track = Assert.Single(Assert.Single(library.Playlists).Items).Track;
        var service = new PlaylistService(storage, new FractionalPlaylistOrderingService());
        var expanded = track with
        {
            ExternalIds = [.. track.ExternalIds, new("qqmusic", "42", "song-id"), new("qqmusic", "mid", "song-mid")]
        };
        Assert.True(service.EnrichExternalIds(track, expanded));
        await storage.SaveAsync();
        Assert.DoesNotContain(legacyField, await File.ReadAllTextAsync(path));
        Assert.Equal(expanded.ExternalIds, (await storage.LoadAsync()).Playlists.Single().Items.Single().Track.ExternalIds);
    }

    [Fact]
    public async Task ExternalIdOnlyEditsDoNotFreezeSourceMetadataOrLoseChangesDuringSync()
    {
        using var fixture = new Fixture();
        var original = Song("a") with { ExternalIds = [new("native", "original")] };
        var playlist = fixture.Import(Snapshot(original));
        var itemId = playlist.Items[0].Id;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var response = new TaskCompletionSource<RemotePlaylist?>(TaskCreationOptions.RunContinuationsAsynchronously);
        fixture.Provider.Read = _ => { started.SetResult(); return response.Task; };
        var pending = fixture.Sync.SynchronizeAsync(playlist.Id);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        fixture.Playlists.UpdateExternalIds(playlist.Id, itemId, [new("native", "corrected")]);
        response.SetResult(Snapshot(original with { Title = "New source title" }));

        Assert.True((await pending).Succeeded);
        var item = Assert.Single(playlist.Items);
        Assert.Equal("New source title", item.Track.Title);
        Assert.False(item.HasMetadataOverride);
        Assert.Equal([new ExternalMusicId("native", "corrected")], item.Track.ExternalIds);
    }

    [Fact]
    public async Task PersistsSourcesPausesAndLastSnapshotAcrossReload()
    {
        using var fixture = new Fixture();
        var repository = new JsonLibraryRepository(() => fixture.Root);
        var library = new LibraryService(repository);
        var artwork = new Uri("covers/test.img", UriKind.Relative);
        var mirror = new PlaylistMirror
        {
            PlaylistId = Guid.NewGuid(),
            SourceKind = PlaylistSourceKind.Folder,
            DirectoryPath = fixture.Root,
            Recursive = false,
            IsPaused = true,
            ContentFingerprint = "snapshot",
            LastSynchronizedAt = DateTimeOffset.UtcNow,
            LastError = "Offline"
        };
        library.Replace(new MusicLibrary
        {
            Playlists =
            [
                new()
                {
                    Id = mirror.PlaylistId,
                    Name = "Persisted",
                    ArtworkUri = artwork,
                    DecodeProfile = new() { Speed = 1.1 },
                    Items = [new() { Track = Song("a"), SortKey = "1000", DecodeProfile = new() { Speed = 1.25 } }]
                }
            ],
            Mirrors = [mirror],
            IsPlaylistSyncPaused = true
        });
        await library.SaveAsync();
        var loaded = await new LibraryService(repository).LoadAsync();
        Assert.True(loaded.IsPlaylistSyncPaused);
        Assert.Equal(mirror, Assert.Single(loaded.Mirrors));
        var playlist = Assert.Single(loaded.Playlists);
        Assert.Equal("Persisted", playlist.Name);
        Assert.Equal(artwork, playlist.ArtworkUri);
        Assert.Equal(1.1, playlist.DecodeProfile?.Speed);
        Assert.Equal(1.25, Assert.Single(playlist.Items).DecodeProfile?.Speed);
        // Flags are index-only changes and must persist without touching playlist files.
        library.Current.IsPlaylistSyncPaused = false;
        library.TouchIndex();
        await library.SaveAsync();
        Assert.False((await repository.LoadAsync()).IsPlaylistSyncPaused);
    }

    [Fact]
    public async Task FolderSyncAddsRemovesAndPreservesFilesAndSurvivingIds()
    {
        using var fixture = new Fixture();
        var music = Path.Combine(fixture.Root, "music");
        Directory.CreateDirectory(music);
        var first = Path.Combine(music, "a.wav");
        var second = Path.Combine(music, "b.wav");
        await File.WriteAllBytesAsync(first, []);
        await File.WriteAllBytesAsync(second, []);
        var scan = await fixture.Folders.ScanAsync(music, recursive: false);
        var playlist = fixture.Sync.ImportFolder(scan, "Folder", null);
        var artwork = new Uri("covers/local.img", UriKind.Relative);
        fixture.Playlists.UpdateArtwork(playlist.Id, artwork);
        var survivor = playlist.Items[1].Id;
        File.Delete(first);
        var third = Path.Combine(music, "c.wav");
        await File.WriteAllBytesAsync(third, []);
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal(2, playlist.Items.Count);
        Assert.Equal(survivor, playlist.Items[0].Id);
        Assert.Equal(artwork, playlist.ArtworkUri);
        Assert.True(File.Exists(second));
        Assert.True(File.Exists(third));
        Directory.Move(music, Path.Combine(fixture.Root, "disconnected"));
        Assert.False((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal(2, playlist.Items.Count);
    }

    [Fact]
    public async Task RefusesFolderSyncWhenFormatsAreEmptyOrScanIsIncomplete()
    {
        using var fixture = new Fixture();
        var scan = new FolderScanResult(fixture.Root, "Folder", [], ["unreadable.wav"]);
        Assert.Throws<InvalidOperationException>(() => fixture.Sync.ImportFolder(scan, "Folder", null));
        Assert.Empty(fixture.Library.Current.Playlists);
        var folders = new FolderImportService(new HashSet<string>(), fixture.Playlists,
            () => fixture.Root, NullLogger<FolderImportService>.Instance);
        await Assert.ThrowsAsync<InvalidOperationException>(() => folders.ScanAsync(fixture.Root));
    }

    private static Track Song(string id) => new() { Id = new("test", id), Title = id };
    private static RemotePlaylist Snapshot(params Track[] tracks) => new()
    {
        Id = "playlist",
        ProviderId = "test",
        Name = "Source",
        Tracks = tracks,
        IsComplete = true
    };

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "LemonNeo-sync-tests", Guid.NewGuid().ToString("N"));
        public MemoryRepository Repository { get; } = new();
        public TestProvider Provider { get; } = new();
        public LibraryService Library { get; }
        public PlaylistService Playlists { get; }
        public FolderImportService Folders { get; }
        public PlaylistSyncService Sync { get; }
        public Fixture()
        {
            Directory.CreateDirectory(Root);
            Library = new(Repository);
            Playlists = new(Library, new FractionalPlaylistOrderingService());
            var registry = new ProviderRegistry(Provider);
            Folders = new(LemonNeo.Audio.AudioFormats.Extensions, Playlists, () => Root,
                NullLogger<FolderImportService>.Instance);
            Sync = new(Library, Playlists, new(registry, Playlists), Folders, registry);
        }
        public Playlist Import(RemotePlaylist remote) => Sync.ImportRemote(remote, "account");
        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class MemoryRepository : ILibraryRepository
    {
        public bool FailSave { get; set; }
        public LibrarySaveSnapshot? LastSave { get; private set; }
        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MusicLibrary> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new MusicLibrary());
        public Task SaveAsync(LibrarySaveSnapshot snapshot, CancellationToken cancellationToken = default)
        {
            if (FailSave) return Task.FromException(new IOException("Disk unavailable"));
            LastSave = snapshot;
            return Task.CompletedTask;
        }
    }

    private sealed class ProviderRegistry(TestProvider provider) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers => [provider];
        public IMusicProvider? Get(string providerId) => providerId == provider.Id ? provider : null;
    }

    private sealed class TestProvider : IMusicProvider, IPlaylistProvider, IAuthenticationProvider
    {
        public string Id => "test";
        public ProviderDescriptor Descriptor => new("Test", "Test");
        public AuthenticationState State { get; set; } = new(true, UserId: "account");
        public RemotePlaylist? Remote { get; set; } = Snapshot();
        public Func<string, Task<RemotePlaylist?>>? Read { get; set; }
        public int Requests { get; private set; }
        public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
        {
            Requests++;
            return Read?.Invoke(playlistId) ?? Task.FromResult(Remote);
        }
        public IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult(State);
        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
