using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Audio;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Library;
using LemonNeo.Core.Music;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace LemonNeo.Application.Tests;

public sealed class PlaylistEditingTests
{
    [Fact]
    public async Task ReorderImmediatelyAfterAddResolvesAssignedEntryAndDoesNotRepeatTheRead()
    {
        using var fixture = new Fixture();
        var provider = fixture.Provider;
        provider.AddRemote("p", "Trips", Native("a"), Native("b"));
        var local = await fixture.Sync.LinkEditableAsync(provider.Id, "p");
        var song = Native("c");
        await fixture.Editing.AddTracksAsync(local.Id, [song]);
        Assert.Equal(1, provider.Reads);
        var original = local.Items.Select(item => item.Id).ToArray();
        // The service prepends and assigns a library ID while retaining the original song ID.
        provider.AddRemote("p", "Trips", song with { Id = new(provider.Id, "library-c") }, Native("a"), Native("b"));
        var target = new[] { original[0], original[2], original[1] };
        await fixture.Editing.SaveOnlineOrderAsync(local.Id, original, target);
        Assert.Equal(2, provider.Reads);
        Assert.Equal(1, provider.ReorderCalls);
        Assert.Equal(target, local.Items.Select(item => item.Id));
        Assert.Equal(["a", "library-c", "b"], provider.Remotes["p"].Tracks.Select(track => track.Id.RemoteId));
        Assert.Null(fixture.Sync.GetMirror(local.Id)!.PendingAdditions);
    }

    [Fact]
    public async Task OnlineReorderKeepsEachDuplicateAndUpdatesRevisionEvenWhenRecordingOrderIsUnchanged()
    {
        using var fixture = new Fixture();
        var provider = fixture.Provider;
        provider.AddRemote("p", "Trips", Native("a"), Native("b"), Native("a"));
        provider.Remotes["p"] = provider.Remotes["p"] with { EntryKeys = ["41", "52", "63"], OrderRevision = "v1" };
        var local = await fixture.Sync.LinkEditableAsync(provider.Id, "p");
        var original = local.Items.Select(item => item.Id).ToArray();
        local.Items[0].Track = local.Items[0].Track with { Title = "First copy" };
        local.Items[0].HasMetadataOverride = true;
        var target = original.Reverse().ToArray();
        var result = await fixture.Editing.SaveOnlineOrderAsync(local.Id, original, target);
        Assert.True(result.LocalRefreshed);
        Assert.Equal(target, local.Items.Select(item => item.Id));
        Assert.Equal("First copy", local.Items[^1].Track.Title);
        Assert.Equal(1, provider.Reads);
        Assert.Null(fixture.Sync.GetMirror(local.Id)!.OrderRevision);
        Assert.Equal(["63", "52", "41"], fixture.Sync.GetMirror(local.Id)!.EntryKeys);
        await fixture.Editing.SaveOnlineOrderAsync(local.Id, target, target);
        Assert.Equal(1, provider.ReorderCalls);
        Assert.True((await fixture.Sync.SynchronizeAsync(local.Id)).Succeeded);
        Assert.Equal("v2", fixture.Sync.GetMirror(local.Id)!.OrderRevision);
        Assert.Equal(target, local.Items.Select(item => item.Id));
    }

    [Fact]
    public async Task OnlineReorderRejectsStaleAndUnconfirmedWritesWithoutReplaying()
    {
        using var fixture = new Fixture();
        var provider = fixture.Provider;
        provider.AddRemote("p", "Trips", Native("a"), Native("b"), Native("c"));
        var local = await fixture.Sync.LinkEditableAsync(provider.Id, "p");
        var original = local.Items.Select(item => item.Id).ToArray();
        var target = original.Reverse().ToArray();
        provider.AddRemote("p", "Trips", Native("b"), Native("a"), Native("c"));
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Editing.SaveOnlineOrderAsync(local.Id, original, target));
        Assert.Equal(["b", "a", "c"], local.Items.Select(item => item.Track.Id.RemoteId));
        Assert.Equal(1, provider.ReorderCalls);
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Editing.SaveOnlineOrderAsync(local.Id, original, target));
        Assert.Equal(1, provider.ReorderCalls);
        var current = local.Items.Select(item => item.Id).ToArray();
        provider.IgnoreWrite = true;
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Editing.SaveOnlineOrderAsync(local.Id, current, target));
        Assert.Equal(current, local.Items.Select(item => item.Id));
        Assert.Equal(2, provider.ReorderCalls);
        provider.State = new(true, "Other", "other");
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Editing.SaveOnlineOrderAsync(local.Id, current, target));
        Assert.Equal(2, provider.ReorderCalls);
    }

    [Fact]
    public void EditableProvidersMustImplementReorderTracks()
    {
        var method = typeof(IEditablePlaylistProvider).GetMethod(nameof(IEditablePlaylistProvider.ReorderTracksAsync));
        Assert.NotNull(method);
        Assert.True(method.IsAbstract);
    }

    [Fact]
    public void OrderSnapshotDistinguishesRepeatedRecordingsAndValidatesTheWholeRead()
    {
        var provider = new EditableProvider();
        provider.AddRemote("p", "Trips", Native("a"), Native("b"), Native("a"));
        var playlist = provider.Remotes["p"];
        Assert.Throws<ArgumentException>(() => PlaylistOrderSnapshot.FromPlaylist(playlist));
        Assert.Throws<ArgumentException>(() => PlaylistOrderSnapshot.FromPlaylist(playlist with { EntryKeys = ["1", "2"] }));
        Assert.Throws<ArgumentException>(() => PlaylistOrderSnapshot.FromPlaylist(playlist with
            { EntryKeys = ["1", "2", "3"], IsComplete = false }));

        string[] keys = ["1", "2", "3"];
        var baseline = PlaylistOrderSnapshot.FromPlaylist(playlist with { EntryKeys = keys, OrderRevision = "v1" });
        string[] target = ["3", "2", "1"];
        var change = new PlaylistOrderChange(baseline, target);
        keys[0] = target[0] = "changed";

        Assert.False(change.IsNoOp);
        Assert.True(baseline.Matches(new(["1", "2", "3"], "v1")));
        Assert.False(baseline.Matches(new(["1", "2", "3"], "v2")));
        Assert.False(baseline.Matches(new(["2", "1", "3"], "v1")));
        Assert.False(change.HasTargetOrder(baseline));
        Assert.True(change.HasTargetOrder(new(["3", "2", "1"], "v2")));
    }

    [Fact]
    public void ReorderRequiresAnExactCaseSensitivePermutation()
    {
        Assert.Throws<ArgumentException>(() => new PlaylistOrderSnapshot(["a", " "]));
        var original = new PlaylistOrderSnapshot(["a", "b"]);
        Assert.True(new PlaylistOrderChange(original, ["a", "b"]).IsNoOp);
        Assert.Throws<ArgumentException>(() => new PlaylistOrderChange(original, ["b"]));
        Assert.Throws<ArgumentException>(() => new PlaylistOrderChange(original, ["a", "b", "c"]));
        Assert.Throws<ArgumentException>(() => new PlaylistOrderChange(original, ["b", "b"]));
        Assert.Throws<ArgumentException>(() => new PlaylistOrderChange(original, ["A", "b"]));
    }

    [Fact]
    public async Task OwnedOnlinePlaylistEditsRoundTripAndAliasCrossServiceFavorites()
    {
        using var fixture = new Fixture();
        var native = Native("m1");
        fixture.Provider.AddRemote("p1", "Trips", Native("m0"));
        var mirror = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        var mirrorId = mirror.Id;
        Assert.True(fixture.Sync.IsOnlineEditable(mirrorId));
        Assert.True(fixture.Sync.IsEditable(mirrorId));
        Assert.True(fixture.Sync.GetMirror(mirrorId)!.IsEditable);
        Assert.Same(mirror, await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1"));

        var source = NeteaseSource() with { ExternalIdentities = [.. NeteaseSource().ExternalIdentities,
            native.ExternalIdentities[0]] };
        var added = await fixture.Editing.AddTracksAsync(mirrorId, [source]);
        Assert.True(added.Succeeded);
        Assert.True(added.LocalRefreshed);
        Assert.Equal(["m0", "m1"], mirror.Items.Select(item => item.Track.Id.RemoteId));
        Assert.Equal("m1", Assert.Single(fixture.Provider.Added).Id.RemoteId);
        Assert.True(TrackIdentity.Matches(mirror.Items[^1].Track, source));
        Assert.True(TrackIdentity.Contains(mirror, source));

        var itemId = mirror.Items[^1].Id;
        var removed = await fixture.Editing.RemoveItemsAsync(mirrorId, [itemId]);
        Assert.True(removed.Succeeded);
        Assert.Equal("m0", Assert.Single(mirror.Items).Track.Id.RemoteId);
        Assert.Equal("m1", Assert.Single(fixture.Provider.Removed).Id.RemoteId);

        var updated = await fixture.Sync.UpdateOnlinePlaylistAsync(mirrorId, "Renamed", "New description");
        Assert.True(updated.Succeeded);
        Assert.Equal("Renamed", mirror.Name);
        Assert.Equal("New description", mirror.Description);
        Assert.Equal("Renamed", fixture.Provider.Remotes["p1"].Name);

        var deleted = await fixture.Sync.DeleteOnlinePlaylistAsync(mirrorId);
        Assert.True(deleted.Succeeded);
        Assert.DoesNotContain(fixture.Library.Current.Playlists, playlist => playlist.Id == mirrorId);
        Assert.DoesNotContain(fixture.Provider.Remotes.Keys, id => id == "p1");
        Assert.Null(fixture.Sync.GetMirror(mirrorId));
        Assert.False(fixture.Sync.IsOnlineEditable(mirrorId));
    }

    [Fact]
    public async Task ForeignTrackWithoutNativeIdsUsesConfidentMetadataMatchAndRemainsRecognisable()
    {
        using var fixture = new Fixture(withMetadata: true);
        var native = Native("m1");
        fixture.Provider.Catalog.Add(native);
        fixture.Provider.AddRemote("p1", "Trips");
        var mirror = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        var source = NeteaseSource();
        var outcome = await fixture.Editing.AddTracksAsync(mirror.Id, [source]);
        Assert.True(outcome.Succeeded);
        Assert.Equal("m1", Assert.Single(fixture.Provider.Added).Id.RemoteId);
        var stored = Assert.Single(mirror.Items).Track;
        Assert.Equal(new MusicItemId("qqmusic", "m1"), stored.Id);
        Assert.True(TrackIdentity.Matches(stored, source));

        var other = new Track { Id = new("local", "unmatched"), Title = "Different song" };
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Editing.AddTracksAsync(mirror.Id, [other]));
        Assert.Single(fixture.Provider.Added);
    }

    [Theory]
    [InlineData("自己☆推し feat.栗田りん&須佐乃みあ(CV:立花日菜&佐倉綾音)")]
    [InlineData("自己☆推し feat. 栗田りん＆須佐乃みあ（ＣＶ：立花日菜＆佐倉綾音）")]
    [InlineData("自己☆推し ft. 立花日菜 & 佐倉綾音")]
    public async Task FeaturedCreditsUseTheShortTitleAndMatchTheVocalRecording(string title)
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes");
        provider.RequiredKeyword = "自己☆推し";
        provider.Catalog.Add(Vocal() with
        {
            Id = new(provider.Id, "instrumental"), Title = "自己☆推し (Instrumental)",
            Artists = LocalSong().Artists, Duration = LocalSong().Duration
        });
        provider.Catalog.Add(Vocal());
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        var source = LocalSong() with { Title = title };
        var outcome = await fixture.Editing.AddTracksAsync(playlist.Id, [source]);
        Assert.Equal(1, outcome.Modified);
        Assert.True(outcome.LocalRefreshed);
        Assert.Equal(Vocal().Id, Assert.Single(provider.Added).Id);
        Assert.Contains("自己☆推し", provider.Searches);
        Assert.InRange(provider.Searches.Count, 1, 2);
        Assert.True(TrackIdentity.Contains(playlist, source));
        Assert.Equal(title, source.Title);
        Assert.Single(source.Artists);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FullTitleFallbackMustRetainTheFeaturedPerformer(bool hasCredit)
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes");
        const string title = "A Very Long Title For A Duet";
        var source = LocalSong() with { Title = title + " ft. G" };
        provider.Catalog.Add(source with { Id = new(provider.Id, "m1"), Title = hasCredit ? source.Title : title });
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        if (hasCredit)
        {
            await fixture.Editing.AddTracksAsync(playlist.Id, [source]);
            Assert.Equal("m1", Assert.Single(provider.Added).Id.RemoteId);
        }
        else
        {
            await Assert.ThrowsAsync<ProviderException>(() => fixture.Editing.AddTracksAsync(playlist.Id, [source]));
            Assert.Empty(provider.Added);
        }
    }

    [Fact]
    public async Task ExistingCreditedRecordingOnlyLinksTheLocalSongAndDoesNotRequireASearch()
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes", Vocal());
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        var result = await fixture.Editing.AddTracksAsync(playlist.Id, [LocalSong()]);
        Assert.Equal(0, result.Modified);
        Assert.Empty(provider.Searches);
        Assert.Empty(provider.Added);
        Assert.Empty(provider.Removed);
        Assert.True(TrackIdentity.Contains(playlist, LocalSong()));
        Assert.Equal(Vocal().Id, Assert.Single(playlist.Items).Track.Id);
    }

    [Theory]
    [InlineData("wrongArtist")]
    [InlineData("instrumental")]
    [InlineData("longerVersion")]
    [InlineData("sourceLive")]
    [InlineData("ambiguous")]
    public async Task ShortTitleCannotAuthorizeAnUncertainPlaylistWrite(string reason)
    {
        using var fixture = new Fixture(withMetadata: true);
        var provider = fixture.Provider;
        provider.AddRemote("p1", "Likes");
        var source = LocalSong();
        if (reason == "sourceLive") source = source with { Title = source.Title + " (Live)" };
        provider.Catalog.Add(reason switch
        {
            "wrongArtist" => Vocal() with { Artists = LocalSong().Artists },
            "instrumental" => Vocal() with { Title = "自己☆推し (Instrumental)" },
            "longerVersion" => Vocal() with { Duration = TimeSpan.FromSeconds(213) },
            _ => Vocal()
        });
        if (reason == "ambiguous") provider.Catalog.Add(Vocal() with { Id = new(provider.Id, "other") });
        var playlist = await fixture.Sync.LinkEditableAsync(provider.Id, "p1");
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Editing.AddTracksAsync(playlist.Id, [source]));
        Assert.Empty(provider.Added);
        Assert.Empty(playlist.Items);
        Assert.InRange(provider.Searches.Count, 1, 2);
    }

    private static Track LocalSong() => new()
    {
        Id = new("local", "example"), Title = "自己☆推し feat.栗田りん&須佐乃みあ(CV:立花日菜&佐倉綾音)",
        Album = new() { Title = "【mora限定盤】自己☆推し ミニトーク付き" },
        Artists = [new() { Name = "MARUMOCHI from HoneyWorks" }], Duration = TimeSpan.FromSeconds(202.987)
    };

    private static Track Vocal() => Native("vocal") with
    {
        Title = "自己☆推し", Album = new() { Title = "自己☆推し" }, Duration = TimeSpan.FromSeconds(202),
        Artists = [new() { Name = "MARUMOCHI from HoneyWorks" }, new() { Name = "立花日菜" }, new() { Name = "佐倉綾音" }]
    };

    [Fact]
    public async Task CreatingAndLinkingOnlyAcceptOwnedPlaylistsAndProperAccount()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips", Native("m1"));
        fixture.Provider.AddRemote("followed", "Followed", false, Native("m2"));
        var editable = await fixture.Sync.GetEditableRemotePlaylistsAsync();
        Assert.Equal("p1", Assert.Single(editable).Summary.Id);
        await Assert.ThrowsAsync<ProviderException>(() => fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "followed"));

        var created = await fixture.Sync.CreateOnlinePlaylistAsync(fixture.Provider.Id, "New", "Description");
        Assert.Equal("New", created.Name);
        Assert.Equal("Description", created.Description);
        Assert.True(fixture.Sync.IsOnlineEditable(created.Id));
        Assert.Equal(3, fixture.Provider.Remotes.Count);

        fixture.Provider.State = new AuthenticationState(true, "Other", "other");
        Assert.False(fixture.Sync.IsOnlineEditable(created.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Editing.AddTracksAsync(created.Id, [Native("m3")]));
        Assert.Empty(fixture.Provider.Added);
    }

    [Fact]
    public async Task FailedRemoteWriteLeavesLocalMirrorAndLocalPlaylistsCannotUseTheOnlinePath()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips", Native("m1"));
        var mirror = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        fixture.Provider.FailAdd = true;
        await Assert.ThrowsAsync<ProviderException>(() =>
            fixture.Editing.AddTracksAsync(mirror.Id, [Native("m2")]));
        Assert.Single(mirror.Items);
        Assert.Equal("m1", Assert.Single(fixture.Provider.Remotes["p1"].Tracks).Id.RemoteId);

        var local = fixture.Playlists.Create("Local");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sync.UpdateOnlinePlaylistAsync(local.Id, "Nope", null));
        Assert.Empty(fixture.Provider.CreatedOrUpdated);
    }

    [Fact]
    public async Task FavoriteMirrorCanChangeTracksButCannotRenameOrDeleteTheRemoteList()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("likes", "Likes", false);
        var old = fixture.Provider.Remotes["likes"];
        var mirror = fixture.Sync.ImportRemote(old, "account");
        Assert.False(fixture.Sync.CanEditMembership(mirror.Id));
        fixture.Provider.Remotes["likes"] = old with { IsFavorites = true };

        var target = Assert.Single(await fixture.Sync.GetEditableRemotePlaylistsAsync());
        Assert.True(target.Summary.IsFavorites);
        Assert.Same(mirror, await fixture.Sync.LinkEditableAsync(target.ProviderId, target.Summary.Id,
            expectedAccountId: target.AccountId));
        Assert.True(fixture.Sync.CanEditMembership(mirror.Id));
        Assert.False(fixture.Sync.IsOnlineEditable(mirror.Id));
        var result = await fixture.Editing.AddTracksAsync(mirror.Id, [Native("a"), Native("a")]);
        Assert.Equal(1, result.Modified);
        Assert.True(result.LocalRefreshed);
        Assert.Equal(0, (await fixture.Editing.AddTracksAsync(mirror.Id, [Native("a")])).Modified);
        Assert.Single(fixture.Provider.Added);
        await Assert.ThrowsAsync<InvalidOperationException>(() => fixture.Sync.DeleteOnlinePlaylistAsync(mirror.Id));
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            fixture.Sync.UpdateOnlinePlaylistAsync(mirror.Id, "Renamed", null));
        await fixture.Editing.RemoveItemsAsync(mirror.Id, [Assert.Single(mirror.Items).Id]);
        Assert.Empty(mirror.Items);
        Assert.Empty(fixture.Provider.Remotes["likes"].Tracks);
    }

    [Fact]
    public async Task StalePickerCannotLinkAnotherAccountsPlaylistWithTheSameId()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips");
        var target = Assert.Single(await fixture.Sync.GetEditableRemotePlaylistsAsync());
        fixture.Provider.State = new AuthenticationState(true, "Other", "other");
        await Assert.ThrowsAsync<ProviderException>(() =>
            fixture.Sync.LinkEditableAsync(target.ProviderId, target.Summary.Id, expectedAccountId: target.AccountId));
        Assert.Empty(fixture.Library.Current.Mirrors);
        Assert.Empty(fixture.Provider.Added);
    }

    [Fact]
    public async Task AcknowledgedNativeEditsDoNotReloadAndRegularSyncReconcilesStaleMembership()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Trips", Native("old"));
        var playlist = await fixture.Sync.LinkEditableAsync(fixture.Provider.Id, "p1");
        fixture.Provider.IgnoreWrite = true;
        var old = Assert.Single(playlist.Items);
        var added = await fixture.Editing.AddTracksAsync(playlist.Id, [Native("new")]);
        Assert.True(added.LocalRefreshed);
        var removed = await fixture.Editing.RemoveItemsAsync(playlist.Id, [old.Id]);
        Assert.True(removed.LocalRefreshed);
        Assert.Equal("new", Assert.Single(playlist.Items).Track.Id.RemoteId);
        await fixture.Sync.UpdateOnlinePlaylistAsync(playlist.Id, "Renamed", "Description");
        await fixture.Sync.UpdateOnlinePlaylistAsync(playlist.Id, "Renamed", "Description");
        Assert.Single(fixture.Provider.CreatedOrUpdated);
        Assert.Equal(1, fixture.Provider.Reads);
        Assert.True((await fixture.Sync.SynchronizeAsync(playlist.Id)).Succeeded);
        Assert.Equal(2, fixture.Provider.Reads);
        Assert.Equal("old", Assert.Single(playlist.Items).Track.Id.RemoteId);
    }

    [Fact]
    public void DifferentKugouEditionsSharingAHashAreNotTheSameSong()
    {
        Track Edition(string id) => new()
        {
            Id = new("kugou", id), Title = "Same name",
            ExternalIds = [new("kugou", id, "song-id"), new("kugou", "same", "audio-hash")]
        };
        Assert.False(TrackIdentity.Matches(Edition("1"), Edition("2")));
        var index = new TrackIdentity.Index([Edition("1")]);
        Assert.False(index.Contains(Edition("2")));
        Assert.True(index.Contains(Edition("1")));
    }

    private static readonly ExternalMusicIdentity A = new([new("qqmusic", "A", "song-mid"), new("qqmusic", "101", "song-id")]);
    private static readonly ExternalMusicIdentity B = new([new("qqmusic", "B", "song-mid"), new("qqmusic", "102", "song-id")]);
    private static Track Alternatives() => NeteaseSource() with { ExternalIdentities = [A, B] };

    [Theory]
    [InlineData("B", "B")]
    [InlineData("unrelated", "A")]
    [InlineData(null, "A")]
    public async Task PlayingSourceSelectsOneCompleteGroupWithoutMixingIds(string? playing, string expected)
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Likes");
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        var track = Alternatives();
        var preferred = playing switch
        {
            "B" => B,
            null => null,
            _ => NeteaseSource().ExternalIdentities[0]
        };
        var state = fixture.Favorites.Inspect(mirror.Id, track);
        Assert.Equal(FavoriteStatus.NotFavorite, state.Status);
        var change = await fixture.Favorites.ToggleAsync(state, new(track, preferred), "Local", false, null, null, default);
        Assert.True(change!.Outcome.LocalRefreshed);
        var added = Assert.Single(fixture.Provider.Added);
        Assert.Equal(expected == "B" ? B : A, Assert.Single(added.ExternalIdentities));
        Assert.Equal(FavoriteStatus.Favorite, fixture.Favorites.Inspect(mirror.Id, track).Status);
    }

    [Fact]
    public async Task CachedPlaybackOverridesNativeDefaultOnlyWhenItMatchesTheCurrentSong()
    {
        using var fixture = new Fixture();
        var track = Native("A") with { ExternalIdentities = [B, A] };
        var source = new PlaybackSourceDetails(new FilePlaybackSource("cached"), null, B.Ids[0], true) { Identity = B };
        var snapshot = new PlaybackSessionSnapshot(PlaybackState.Playing, track, new(TimeSpan.Zero, null),
            default, 0, 1, null, SourceDetails: source);
        var request = FavoriteRequest.FromPlayback(snapshot)!;
        Assert.Equal([A, B], PlaylistRecordingResolver.GetCandidates(fixture.Provider, track));
        fixture.Provider.AddRemote("p1", "Likes");
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        await fixture.Editing.AddTracksAsync(mirror.Id, [request.Track], preferred: request.Preferred);
        Assert.Equal("B", Assert.Single(fixture.Provider.Added).Id.RemoteId);
    }

    [Fact]
    public async Task DuplicateLinksTheActualSecondMemberAndRemovalUsesThatMember()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Likes", Native("B") with { ExternalIdentities = [B] });
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        var track = Alternatives();
        var add = await fixture.Editing.AddTracksAsync(mirror.Id, [track]);
        Assert.Equal(0, add.Modified);
        Assert.Empty(fixture.Provider.Added);
        Assert.True(TrackIdentity.Contains(mirror, NeteaseSource()));
        var state = fixture.Favorites.Inspect(mirror.Id, track);
        Assert.Single(state.Members);
        await fixture.Favorites.ToggleAsync(state, new(track, A), "Local", false, null, null, default);
        Assert.Equal("B", Assert.Single(fixture.Provider.Removed).Id.RemoteId);
        Assert.Empty(mirror.Items);
    }

    [Fact]
    public async Task AmbiguousRemovalRequiresExplicitSingleMemberAndRechecksTheAccount()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Likes", Native("A") with { ExternalIdentities = [A] },
            Native("B") with { ExternalIdentities = [B] });
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        var track = Alternatives();
        var state = fixture.Favorites.Inspect(mirror.Id, track);
        Assert.Equal(FavoriteStatus.Ambiguous, state.Status);
        Assert.Equal(2, state.Members.Count);
        var selection = state.Members[1].Id;
        Task<FavoriteChange?> Choose(Guid? selected) => fixture.Favorites.ToggleAsync(state, new(track, A),
            "Local", false, _ => Task.FromResult(selected), null, default);
        Assert.Null(await Choose(null));
        Assert.Null(await Choose(Guid.NewGuid()));
        var original = fixture.Provider.State;
        fixture.Provider.State = new(true, "Other", "other");
        Assert.Equal(FavoriteStatus.Unavailable, fixture.Favorites.Inspect(mirror.Id, track).Status);
        Assert.Null(await Choose(selection));
        Assert.Empty(fixture.Provider.Removed);
        fixture.Provider.State = original;
        Assert.True((await Choose(selection))!.Removed);
        Assert.Equal("B", Assert.Single(fixture.Provider.Removed).Id.RemoteId);
        Assert.Equal("A", Assert.Single(mirror.Items).Track.Id.RemoteId);
        Assert.True(fixture.Favorites.Inspect(mirror.Id, track).IsFavorite);
    }

    [Fact]
    public async Task FirstFavoriteKeepsTheOriginalTrackAndRemovingOneLocalOccurrenceLeavesTheOther()
    {
        using var fixture = new Fixture();
        var track = Alternatives();
        var request = new FavoriteRequest(track, B);
        var first = await fixture.Favorites.ToggleAsync(fixture.Favorites.Inspect(null, track),
            request, "Local", false, null, null, default);
        var local = first!.Outcome.Playlist!;
        Assert.True(first.Created);
        Assert.Same(track, Assert.Single(local.Items).Track);
        var second = fixture.Playlists.Add(local.Id, track);
        var state = fixture.Favorites.Inspect(local.Id, track);
        Assert.Equal(FavoriteStatus.Ambiguous, state.Status);
        await fixture.Favorites.ToggleAsync(state, request, "Local", false,
            _ => Task.FromResult<Guid?>(second.Id), null, default);
        Assert.NotEqual(second.Id, Assert.Single(local.Items).Id);
        Assert.Empty(fixture.Provider.Added);
        Assert.Empty(fixture.Provider.Removed);
    }

    [Fact]
    public async Task LegacyNativeAliasCanBeWrittenWithoutSearching()
    {
        using var fixture = new Fixture(withMetadata: true);
        fixture.Provider.AddRemote("p1", "Likes");
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        var track = NeteaseSource() with { ExternalIds = [new("qqmusic", "A", "track-id")] };
        await fixture.Editing.AddTracksAsync(mirror.Id, [track]);
        Assert.Equal("A", Assert.Single(fixture.Provider.Added).Id.RemoteId);
        Assert.Empty(fixture.Provider.Searches);
    }

    [Fact]
    public async Task AmbiguousRemoteOccurrenceCannotDeleteAnotherCopyOfTheSameId()
    {
        using var fixture = new Fixture();
        fixture.Provider.AddRemote("p1", "Likes", Native("A"), Native("A"));
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        await Assert.ThrowsAsync<ProviderException>(() =>
            fixture.Editing.RemoveItemsAsync(mirror.Id, [mirror.Items[0].Id]));
        Assert.Empty(fixture.Provider.Removed);
    }

    [Fact]
    public async Task OnlyNonRecordingMetadataDoesNotPreventCatalogMatching()
    {
        using var fixture = new Fixture(withMetadata: true);
        fixture.Provider.Catalog.Add(Native("found"));
        fixture.Provider.AddRemote("p1", "Likes");
        var mirror = await fixture.Sync.LinkEditableAsync("qqmusic", "p1");
        var track = NeteaseSource() with { ExternalIds = [new("qqmusic", "album", "album-id")] };
        await fixture.Editing.AddTracksAsync(mirror.Id, [track]);
        Assert.Equal("found", Assert.Single(fixture.Provider.Added).Id.RemoteId);
    }

    private static Track NeteaseSource() => new()
    {
        Id = new("netease", "n1"), Title = "Song",
        Artists = [new ArtistRef { Name = "Artist" }], Duration = TimeSpan.FromMinutes(3),
        ExternalIdentities = [new([new("netease", "n1", "song-id")])]
    };

    private static Track Native(string id) => new()
    {
        Id = new("qqmusic", id), Title = "Song",
        Artists = [new ArtistRef { Name = "Artist" }], Duration = TimeSpan.FromMinutes(3),
        ExternalIdentities = [new([new("qqmusic", id, "song-mid"), new("qqmusic", id, "song-id")])]
    };

    private sealed class Fixture : IDisposable
    {
        public string Root { get; } = Path.Combine(Path.GetTempPath(), "LemonNeo-edit-tests", Guid.NewGuid().ToString("N"));
        public EditableProvider Provider { get; } = new();
        public LibraryService Library { get; }
        public PlaylistService Playlists { get; }
        public PlaylistSyncService Sync { get; }
        public PlaylistEditingService Editing { get; }
        public FavoriteService Favorites { get; }

        public Fixture(bool withMetadata = false)
        {
            Directory.CreateDirectory(Root);
            Library = new(new MemoryRepository());
            Playlists = new(Library, new FractionalPlaylistOrderingService());
            var registry = new Registry(Provider);
            var folders = new FolderImportService(AudioFormats.Extensions, Playlists, () => Root,
                NullLogger<FolderImportService>.Instance);
            var metadata = withMetadata ? new MetadataService(registry, new TrackLookupService(registry)) : null;
            Sync = new PlaylistSyncService(Library, Playlists, new ImportService(registry, Playlists), folders, registry);
            Editing = new(Sync, Library, Playlists, new PlaylistRecordingResolver(metadata));
            Favorites = new(Library, Playlists, Sync, Editing);
        }

        public void Dispose() => Directory.Delete(Root, recursive: true);
    }

    private sealed class MemoryRepository : ILibraryRepository
    {
        public Task EnsureCreatedAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
        public Task<MusicLibrary> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(new MusicLibrary());
        public Task SaveAsync(LibrarySaveSnapshot snapshot, CancellationToken cancellationToken = default) =>
            Task.CompletedTask;
    }

    private sealed class Registry(EditableProvider provider) : IProviderRegistry
    {
        public IReadOnlyCollection<IMusicProvider> Providers => [provider];
        public IMusicProvider? Get(string providerId) => providerId == provider.Id ? provider : null;
    }

    private sealed class EditableProvider : IEditablePlaylistProvider, ISearchProvider, ICatalogProvider
    {
        private int _nextId;
        public string Id => "qqmusic";
        public ProviderDescriptor Descriptor => new("QQ Music", "Editing tests");
        public AuthenticationState State { get; set; } = new(true, "User", "account");
        public Dictionary<string, RemotePlaylist> Remotes { get; } = [];
        public IReadOnlyList<MusicIdScheme> AcceptedPlaylistIdSchemes { get; } = [new("qqmusic", "song-mid"), new("qqmusic", "song-id")];
        public ExternalMusicId GetNativePlaylistId(string remoteId) => new(Id, remoteId, "song-mid");
        private Track AsTrack(ExternalMusicIdentity identity) => new()
        {
            Id = new(Id, identity.GetValue("song-mid") ?? identity.GetValue("song-id")!),
            Title = "Song", ExternalIdentities = [identity]
        };

        public List<Track> Added { get; } = [];
        public List<Track> Removed { get; } = [];
        public List<Track> Catalog { get; } = [];
        public string? RequiredKeyword { get; set; }
        public List<string> Searches { get; } = [];
        public List<string> CreatedOrUpdated { get; } = [];
        public bool FailAdd { get; set; }
        public bool IgnoreWrite { get; set; }

        public void AddRemote(string id, string name, params Track[] tracks) => AddRemote(id, name, true, tracks);

        public void AddRemote(string id, string name, bool editable, params Track[] tracks) =>
            Remotes[id] = new RemotePlaylist
            {
                Id = id, ProviderId = Id, Name = name, Tracks = tracks, IsComplete = true,
                IsEditable = editable, IsFavorites = false
            };

        public int Reads { get; private set; }
        public Task<RemotePlaylist?> GetPlaylistAsync(string playlistId, CancellationToken cancellationToken = default)
        {
            Reads++;
            return Task.FromResult(Remotes.GetValueOrDefault(playlistId));
        }

        public IAsyncEnumerable<RemotePlaylistSummary> GetUserPlaylistsAsync(CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
            CancellationToken cancellationToken = default) => Verify(userId) is { } error
            ? Task.FromException<IReadOnlyList<RemotePlaylistSummary>>(error)
            : Task.FromResult<IReadOnlyList<RemotePlaylistSummary>>(Remotes.Values
                .Where(item => item.IsEditable || item.IsFavorites).Select(Summary).ToArray());

        public Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException<RemotePlaylistSummary>(error);
            CreatedOrUpdated.Add("create");
            var id = $"created{++_nextId}";
            Remotes[id] = new RemotePlaylist
            {
                Id = id, ProviderId = Id, Name = name, Description = description, IsComplete = true, IsEditable = true
            };
            return Task.FromResult(Summary(Remotes[id]));
        }

        public Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            if (!Remotes.TryGetValue(playlistId, out var playlist) || !playlist.IsEditable)
                return Task.FromException(new ProviderException("Not owned"));
            CreatedOrUpdated.Add("update");
            Remotes[playlistId] = playlist with { Name = name, Description = description };
            return Task.CompletedTask;
        }

        public Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            Remotes.Remove(playlistId);
            return Task.CompletedTask;
        }

        public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            if (FailAdd) return Task.FromException(new ProviderException("Rejected"));
            if (IgnoreWrite) return Task.CompletedTask;
            var tracks = recordings.Select(AsTrack).ToArray();
            Added.AddRange(tracks);
            var playlist = Remotes[playlistId];
            Remotes[playlistId] = playlist with { Tracks = [.. playlist.Tracks, .. tracks] };
            return Task.CompletedTask;
        }

        public int ReorderCalls { get; private set; }
        public Task<PlaylistReorderResult> ReorderTracksAsync(string userId, string playlistId, PlaylistOrderChange change,
            CancellationToken cancellationToken = default)
        {
            ReorderCalls++;
            var remote = Remotes[playlistId];
            if (!change.Expected.MatchesPlaylist(remote)) return Task.FromResult(PlaylistReorderResult.Conflict);
            var byKey = change.Expected.EntryKeys.Zip(remote.Tracks).ToDictionary(pair => pair.First, pair => pair.Second);
            if (!IgnoreWrite)
                Remotes[playlistId] = remote with
                {
                    EntryKeys = change.OrderedEntryKeys, OrderRevision = "v2",
                    Tracks = change.OrderedEntryKeys.Select(key => byKey[key]).ToArray()
                };
            return Task.FromResult(IgnoreWrite ? PlaylistReorderResult.Indeterminate : PlaylistReorderResult.Accepted);
        }

        public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<ExternalMusicIdentity> recordings,
            CancellationToken cancellationToken = default)
        {
            if (Verify(userId) is { } error) return Task.FromException(error);
            if (IgnoreWrite) return Task.CompletedTask;
            var tracks = recordings.Select(AsTrack).ToArray();
            Removed.AddRange(tracks);
            var playlist = Remotes[playlistId];
            Remotes[playlistId] = playlist with
            {
                Tracks = playlist.Tracks.Where(track => tracks.All(item => item.Id != track.Id)).ToArray()
            };
            return Task.CompletedTask;
        }

        private ProviderException? Verify(string userId) =>
            State.IsAuthenticated && State.UserId == userId ? null : new ProviderException("Wrong account");

        private static RemotePlaylistSummary Summary(RemotePlaylist playlist) =>
            new(playlist.Id, playlist.Name, playlist.Tracks.Count)
            {
                ArtworkUri = playlist.ArtworkUri, IsEditable = playlist.IsEditable, IsFavorites = playlist.IsFavorites
            };

        public IReadOnlyCollection<string> SearchNamespaces => [Id];

        public Task<SearchResult> SearchAsync(SearchRequest request, CancellationToken cancellationToken = default)
        {
            Searches.Add(request.Keyword);
            if (RequiredKeyword is not null && request.Keyword != RequiredKeyword)
                return Task.FromResult(new SearchResult(Id, []));
            return Task.FromResult(new SearchResult(Id, Catalog.Concat(Remotes.Values.SelectMany(item => item.Tracks))
                .DistinctBy(track => track.Id).ToArray()));
        }

        public Task<IReadOnlyList<Album>> SearchAlbumsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Album>>([]);
        public Task<IReadOnlyList<Artist>> SearchArtistsAsync(SearchRequest request, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<Artist>>([]);
        public Task<AlbumDetail?> GetAlbumAsync(string albumId, CancellationToken cancellationToken = default) =>
            Task.FromResult<AlbumDetail?>(null);
        public Task<Artist?> GetArtistAsync(string artistId, CancellationToken cancellationToken = default) =>
            Task.FromResult<Artist?>(null);
        public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<AuthMethod>>([]);
        public Task<AuthenticationState> AuthenticateAsync(AuthenticationRequest request,
            CancellationToken cancellationToken = default) => Task.FromResult(State);
        public Task SignOutAsync(CancellationToken cancellationToken = default) => Task.CompletedTask;
    }
}
