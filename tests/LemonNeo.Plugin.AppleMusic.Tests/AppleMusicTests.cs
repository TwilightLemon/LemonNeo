using System.Net;
using System.Text;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.AppleMusic.Tests;

public sealed partial class AppleMusicTests
{
    private const string Playlists = "/v1/me/library/playlists";
    private const string Playlist = """{"id":"p.1","type":"library-playlists","attributes":{"name":"Mix","description":{"standard":"Notes"},"trackCount":4,"artwork":{"url":"https://img.test/{w}x{h}.jpg"}}}""";
    private const string Song = """{"id":"i.1","type":"library-songs","attributes":{"name":"One","artistName":"A","albumName":"LP","durationInMillis":150123,"playParams":{"catalogId":"123"}}}""";

    [Fact]
    public async Task WebLoginValidatesBeforeSavingAndRestoresWithoutNetwork()
    {
        var context = new TestPluginContext();
        var plugin = new AppleMusicPlugin();
        var handler = new Handler
        {
            Profile = """{"data":[{"id":"u.42","attributes":{"name":"Jane","artwork":{"url":"https://img.test/{w}x{h}{c}.{f}"}}}]}"""
        };
        await plugin.InitializeAsync(context, handler);
        Assert.Contains(plugin, context.Providers);
        var playback = Assert.Single(context.Providers.OfType<AppleMusicPlaybackProvider>());
        Assert.Equal(AppleMusicPlaybackProvider.ProviderId, playback.Id);
        Assert.Equal(MusicIdNamespaces.AppleMusic, plugin.Id);
        Assert.Equal(AuthMethod.Browser, Assert.Single(await plugin.GetAvailableMethodsAsync()));
        Assert.Equal("https://music.apple.com/", Assert.Single(plugin.CreateWebLoginOptions()).StartUri.AbsoluteUri);
        Assert.False(plugin.State.IsAuthenticated);
        Assert.Null(await LoginAsync(plugin, "notmusic.apple.com"));
        Assert.Null(await LoginAsync(plugin, "music.apple.com.invalid"));
        Assert.Empty(handler.Paths);
        Assert.Empty(context.Secrets);
        var state = await LoginAsync(plugin);
        Assert.True(state!.IsAuthenticated);
        Assert.Equal("Jane", state.AccountName);
        Assert.Equal("u.42", state.UserId);
        Assert.Equal("https://img.test/600x600cc.jpg", state.AvatarUri!.AbsoluteUri);
        Assert.DoesNotContain("unrelated", Assert.Single(context.Secrets).Value);
        Assert.Equal(1, handler.Bootstraps);
        await plugin.ShutdownAsync(default);

        var restored = new AppleMusicPlugin();
        var offline = new Handler();
        await restored.InitializeAsync(context, offline);
        Assert.Equal(state, restored.State);
        Assert.Empty(offline.Paths);
        await restored.SignOutAsync();
        Assert.False(restored.State.IsAuthenticated);
        Assert.Empty(context.Secrets);
        await Assert.ThrowsAsync<ProviderException>(() => restored.GetPlaylistAsync("p.1"));
        await restored.ShutdownAsync(default);
    }

    [Fact]
    public async Task RejectedRefreshDoesNotReplaceVerifiedSession()
    {
        var (plugin, handler, context) = await SignedInAsync();
        var previous = plugin.State;
        var saved = Assert.Single(context.Secrets).Value;
        Assert.Equal("Apple Music (CN)", previous.AccountName);
        Assert.False(string.IsNullOrWhiteSpace(previous.UserId));
        handler.Reject = true;
        await Assert.ThrowsAsync<ProviderException>(() => LoginAsync(plugin, token: "different"));
        Assert.Equal(2, handler.Bootstraps);
        Assert.Equal(previous, plugin.State);
        Assert.Equal(saved, Assert.Single(context.Secrets).Value);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task PagedPlaylistsAndTracksKeepOrderAndRecordingIds()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Catalog = uri => uri.AbsolutePath switch
        {
            "/v1/catalog/cn/songs" when uri.Query.Contains("ids=123&") => $$"""{"data":[{{CatalogSong}}]}""",
            "/v1/catalog/cn/music-videos" when uri.Query.Contains("ids=456&") => """
                {"data":[{"type":"music-videos","id":"456","relationships":{
                  "artists":{"data":[{"type":"artists","id":"5","attributes":{"name":"B"}}]},
                  "albums":{"data":[{"type":"albums","id":"6","attributes":{"name":"Video LP"}}]}}}]}
                """,
            _ => throw new InvalidOperationException(uri.AbsoluteUri)
        };
        handler.Library = uri => (uri.AbsolutePath, uri.Query.Contains("offset=")) switch
        {
            (Playlists, false) => $$"""{"data":[{{Playlist}}],"next":"/v1/me/library/playlists?offset=1"}""",
            (Playlists, true) => $$$"""{"data":[{{{Playlist}}},{"id":"p.2","type":"library-playlists","attributes":{"name":"Mix"}}]}""",
            (Playlists + "/p.1", _) => $$"""{"data":[{{Playlist}}]}""",
            (Playlists + "/p.1/tracks", false) => $$$"""
                {"data":[{{{Song}}},{"type":"library-songs","id":"i.2","attributes":{"name":"Cloud upload"}}],
                 "next":"https://amp-api.music.apple.com/v1/me/library/playlists/p.1/tracks?offset=2","meta":{"total":4}}
                """,
            (Playlists + "/p.1/tracks", true) when uri.Query.Contains("include=catalog") => $$$$"""
                {"data":[{{{{Song}}}},{"type":"library-music-videos","id":"i.3","attributes":{"name":"Video"},
                  "relationships":{"catalog":{"data":[{"id":"456","type":"music-videos"}]}}}]}
                """,
            _ => throw new InvalidOperationException(uri.AbsoluteUri)
        };

        var lists = await plugin.GetUserPlaylistsAsync().ToArrayAsync();
        Assert.Equal(["p.1", "p.2"], lists.Select(x => x.Id));
        Assert.Equal(4, lists[0].TrackCount);
        Assert.Equal("https://img.test/600x600.jpg", lists[0].ArtworkUri!.AbsoluteUri);
        Assert.False(lists[0].IsEditable);

        var playlist = await plugin.GetPlaylistAsync("p.1");
        Assert.True(playlist!.IsComplete);
        Assert.False(playlist.IsEditable);
        Assert.Equal("Notes", playlist.Description);
        Assert.Equal(["i.1", "i.2", "i.1", "i.3"], playlist.Tracks.Select(t => t.Id.RemoteId));
        var first = playlist.Tracks[0];
        Assert.Equal(TimeSpan.FromMilliseconds(150123), first.Duration);
        Assert.Equal("A", Assert.Single(first.Artists).Name);
        Assert.Equal("LP", first.Album?.Title);
        Assert.Equal("2", playlist.Tracks[2].Album?.Id?.RemoteId);
        Assert.Equal("5", Assert.Single(playlist.Tracks[3].Artists).Id?.RemoteId);
        Assert.Equal("6", playlist.Tracks[3].Album?.Id?.RemoteId);
        Assert.Single(handler.Paths, path => path == "/v1/catalog/cn/songs");
        var ids = Assert.Single(first.ExternalIdentities);
        Assert.Equal("123", ids.GetValue("catalog-song-id"));
        Assert.Equal("i.1", ids.GetValue("library-song-id"));
        Assert.Equal("library-song-id", Assert.Single(playlist.Tracks[1].ExternalIds).Kind);
        Assert.Equal("456", Assert.Single(playlist.Tracks[3].ExternalIdentities).GetValue("catalog-music-video-id"));
        Assert.Equal(1, handler.Bootstraps);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("https://other.test/v1/me/library/playlists/p.1/tracks")]
    [InlineData("/v1/me/library/playlists/p.2/tracks")]
    [InlineData("/v1/me/library/playlists/p.1/tracks?include=catalog")]
    [InlineData(null)]
    public async Task BadContinuationOrShortResponseCannotProduceCompleteMirror(string? next)
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = uri => uri.AbsolutePath.EndsWith("/tracks", StringComparison.Ordinal)
            ? $$"""{"data":[{{Song}}],"next":{{JsonSerializer.Serialize(next)}}}"""
            : $$"""{"data":[{{Playlist}}]}""";
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetPlaylistAsync("p.1"));
        Assert.Equal(2, handler.Paths.Count(path => path.StartsWith(Playlists, StringComparison.Ordinal)));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task LargeLibraryPlaylistResolvesMissingCreditsInBatchesById()
    {
        var (plugin, handler, _) = await SignedInAsync();
        var songs = Enumerable.Range(1, 201).Select(id => JsonSerializer.Serialize(new
        {
            type = "library-songs", id = $"i.{id}",
            attributes = new { name = $"Song {id}", artistName = "A & B, C", albumName = "LP",
                playParams = new { catalogId = id.ToString() } }
        }));
        handler.Library = _ => Detail(new { name = "Mix", trackCount = 201 }, string.Join(',', songs));
        var batches = new List<int>();
        handler.Catalog = uri =>
        {
            Assert.Equal("/v1/catalog/cn/songs", uri.AbsolutePath);
            var ids = uri.Query.Split('&')[0]["?ids=".Length..].Split(',');
            batches.Add(ids.Length);
            var data = ids.Reverse().Select(id => new
            {
                type = "songs", id, relationships = new
                {
                    artists = new { data = new[] { new { type = "artists", id, attributes = new { name = $"Artist {id}" } } } },
                    albums = new { data = new[] { new { type = "albums", id = $"8{id}" } } }
                }
            });
            return JsonSerializer.Serialize(new { data });
        };
        var playlist = await plugin.GetPlaylistAsync("p.1");
        Assert.Equal([100, 100, 1], batches);
        Assert.Equal(201, playlist!.Tracks.Count);
        for (var i = 0; i < playlist.Tracks.Count; i++)
        {
            var track = playlist.Tracks[i];
            Assert.Equal($"i.{i + 1}", track.Id.RemoteId);
            Assert.Equal($"{i + 1}", Assert.Single(track.Artists).Id?.RemoteId);
            Assert.Equal($"8{i + 1}", track.Album?.Id?.RemoteId);
        }
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task EmptyIncludedPlaylistIsCompleteWithoutASecondRequest()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = _ => """
            {"data":[{"id":"p.empty","type":"library-playlists","attributes":{"name":"Empty","trackCount":0},
              "relationships":{"tracks":{"data":[]}}}]}
            """;
        var result = await plugin.GetPlaylistAsync("p.empty");
        Assert.True(result!.IsComplete);
        Assert.Empty(result.Tracks);
        Assert.Single(handler.Paths, path => path.StartsWith(Playlists, StringComparison.Ordinal));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task IncludedTracksContinueFromNextLinkAndPreserveCatalogRelationship()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Catalog = uri =>
        {
            Assert.Equal("/v1/catalog/cn/songs", uri.AbsolutePath);
            Assert.Contains("ids=99,123&include=artists,albums", uri.Query);
            return $$"""{"data":[{{CatalogSong}}]}""";
        };
        handler.Library = uri => uri.AbsolutePath.EndsWith("/tracks", StringComparison.Ordinal)
            ? $$"""{"data":[{{Song}}]}"""
            : """
              {"data":[{"id":"p.1","type":"library-playlists","attributes":{"name":"Mix","trackCount":2},
               "relationships":{"tracks":{"next":"/v1/me/library/playlists/p.1/tracks?offset=1","data":[
                 {"type":"library-songs","id":"i.2","attributes":{"name":"First"},
                  "relationships":{"catalog":{"data":[{"id":"99","type":"songs"}]}}}
               ]}}}]}
              """;
        var result = await plugin.GetPlaylistAsync("p.1");
        Assert.True(result!.IsComplete);
        Assert.Equal(["First", "One"], result.Tracks.Select(t => t.Title));
        Assert.Equal("99", Assert.Single(result.Tracks[0].ExternalIdentities).GetValue("catalog-song-id"));
        Assert.Null(result.Tracks[0].Album);
        Assert.Equal("2", result.Tracks[1].Album?.Id?.RemoteId);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task ExpiredWebSessionDoesNotReturnAnEmptySnapshot()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Reject = true;
        var error = await Assert.ThrowsAsync<ProviderException>(() => plugin.GetPlaylistAsync("p.1"));
        Assert.Contains("sign in again", error.Message);
        Assert.Equal(2, handler.Bootstraps);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task SignOutDuringReadDiscardsTheOldAccountsResult()
    {
        var (plugin, handler, _) = await SignedInAsync();
        handler.Library = _ => """
            {"data":[{"id":"p.1","type":"library-playlists","attributes":{"name":"Mix"},
             "relationships":{"tracks":{"data":[]}}}]}
            """;
        handler.BeforeReply = () => plugin.SignOutAsync();
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetPlaylistAsync("p.1"));
        Assert.False(plugin.State.IsAuthenticated);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task RejectsInvalidIdAndHonorsCancellation()
    {
        var (plugin, handler, _) = await SignedInAsync();
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetPlaylistAsync("../account"));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            plugin.GetPlaylistAsync("p.1", new CancellationToken(true)));
        Assert.DoesNotContain(handler.Paths, path => path.StartsWith(Playlists, StringComparison.Ordinal));
        await plugin.ShutdownAsync(default);
    }

    private static async Task<(AppleMusicPlugin, Handler, TestPluginContext)> SignedInAsync()
    {
        var plugin = new AppleMusicPlugin();
        var context = new TestPluginContext();
        var handler = new Handler();
        await plugin.InitializeAsync(context, handler);
        await LoginAsync(plugin);
        return (plugin, handler, context);
    }

    private static Task<AuthenticationState?> LoginAsync(AppleMusicPlugin plugin,
        string domain = ".music.apple.com", string token = "example") =>
        plugin.CompleteWebLoginAsync(new WebLoginRequest(Assert.Single(plugin.CreateWebLoginOptions()), null,
            [new Cookie("media-user-token", token, "/", domain), new Cookie("unrelated", "ignore", "/", domain)]));

    private sealed class Handler : HttpMessageHandler
    {
        public List<string> Paths { get; } = [];
        public string? Profile { get; init; }
        public bool Reject { get; set; }
        public int Bootstraps { get; private set; }
        public Func<Task>? BeforeReply { get; set; }
        public Func<Uri, string> Catalog { get; set; } = _ => throw new InvalidOperationException();
        public HttpStatusCode LyricsStatus { get; set; } = HttpStatusCode.OK;
        public List<(HttpMethod Method, Uri Uri, string? Body)> Writes { get; } = [];
        public HttpStatusCode WriteStatus { get; set; } = HttpStatusCode.NoContent;
        public string WriteResponse { get; set; } = "";
        public int? FailWriteNumber { get; set; }
        public Func<Uri, string> Library { get; set; } = _ => throw new InvalidOperationException();

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            var uri = request.RequestUri!;
            Paths.Add(uri.AbsolutePath);
            Assert.Equal("https", uri.Scheme);
            var lyrics = uri.Query.Contains("syllable-lyrics", StringComparison.Ordinal);
            if (!lyrics) Assert.False(request.Headers.Contains("media-user-token"));
            if (uri.Host == "music.apple.com")
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.False(request.Headers.Contains("Cookie"));
                Assert.Null(request.Headers.Authorization);
                if (uri.AbsolutePath == "/")
                {
                    Bootstraps++;
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.Found)
                        { Headers = { Location = new Uri("/cn/new", UriKind.Relative) } });
                }
                if (uri.AbsolutePath == "/cn/new")
                    return Reply("""<script type="module" src="/assets/index~test.js"></script>""");
                Assert.Equal("/assets/index~test.js", uri.AbsolutePath);
                var payload = System.Buffers.Text.Base64Url.EncodeToString(
                    """{"iss":"AMPWebPlay","exp":4102444800}"""u8);
                return Reply($"eyJfake.{payload}.fixture");
            }

            Assert.Equal("amp-api.music.apple.com", uri.Host);
            Assert.Equal("Bearer", request.Headers.Authorization?.Scheme);
            Assert.Equal("https://music.apple.com", Assert.Single(request.Headers.GetValues("Origin")));
            if (uri.AbsolutePath.StartsWith("/v1/catalog/", StringComparison.Ordinal))
            {
                Assert.Equal(HttpMethod.Get, request.Method);
                Assert.False(request.Headers.Contains("Cookie"));
                if (lyrics)
                {
                    Assert.Equal("example", Assert.Single(request.Headers.GetValues("media-user-token")));
                    Assert.DoesNotContain("example", uri.AbsoluteUri);
                    return LyricsReplyAsync(uri);
                }
                return Reply(Catalog(uri));
            }
            var cookie = Assert.Single(request.Headers.GetValues("Cookie"));
            Assert.DoesNotContain("unrelated", cookie);
            if (Reject) return Reply("{}", HttpStatusCode.Unauthorized);
            Assert.Contains("media-user-token=example", cookie);
            if (uri.AbsolutePath == "/v1/me/storefront") return Reply("""{"data":[{"id":"cn"}]}""");
            if (uri.AbsolutePath == "/v1/me/social/profile")
                return Profile is null ? Reply("{}", HttpStatusCode.Forbidden) : Reply(Profile);
            Assert.Contains("itcouid=cn", cookie);
            if (request.Method != HttpMethod.Get) return WriteReplyAsync(request, ct);
            return LibraryReplyAsync(uri);
        }

        private async Task<HttpResponseMessage> WriteReplyAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var body = request.Content is null ? null : await request.Content.ReadAsStringAsync(ct);
            Writes.Add((request.Method, request.RequestUri!, body));
            if (Writes.Count == FailWriteNumber) return await Reply("{}", HttpStatusCode.TooManyRequests);
            return await Reply(WriteResponse, WriteStatus);
        }

        private async Task<HttpResponseMessage> LyricsReplyAsync(Uri uri)
        {
            if (BeforeReply is not null) await BeforeReply();
            return await Reply(Catalog(uri), LyricsStatus);
        }

        private async Task<HttpResponseMessage> LibraryReplyAsync(Uri uri)
        {
            if (BeforeReply is not null) await BeforeReply();
            return await Reply(Library(uri));
        }

        private static Task<HttpResponseMessage> Reply(string text, HttpStatusCode status = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(status)
                { Content = new StringContent(text, Encoding.UTF8, "application/json") });
    }
}
