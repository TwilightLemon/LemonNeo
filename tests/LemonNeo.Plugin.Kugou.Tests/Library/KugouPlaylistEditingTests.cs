using System.Text;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using Xunit;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouPlaylistEditingTests
{
    private const string Lists = """
        {"data":{"total_ver":12,"info":[
          {"listid":2,"list_create_userid":42,"name":"Mine","song_count":1,"sort":1,"tags":"pop"},
          {"listid":3,"list_create_userid":42,"name":"我喜欢","is_def":1,"count":3},
          {"listid":4,"list_create_userid":89,"list_create_gid":"collection_4_89_1_0","name":"Followed"}
        ]}}
        """;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReorderChecksVersionAndAddressesDuplicateSongsByFileIdWithoutRetrying(bool favorites)
    {
        var writes = 0;
        var pages = 0;
        var plugin = await CreateAsync(request =>
        {
            switch (request.RequestUri!.AbsolutePath)
            {
                case "/v7/get_all_list":
                    if (favorites)
                        return """{"data":{"info":[{"listid":7,"list_ver":12,"list_create_userid":42,"is_def":1,"name":"我喜欢","count":2}]}}""";
                    return """{"data":{"info":[{"listid":7,"list_ver":12,"list_create_userid":42,"name":"Mine","count":2}]}}""";
                case "/v4/get_list_all_file_v3":
                    pages++;
                    return """
                        {"data":{"list_ver":12,"total":2,"info":[
                        {"fileid":51,"mixsongid":4,"filename":"Artist - Song.mp3","hash":"1234567890abcdef1234567890abcdef","timelen":200000},
                        {"fileid":52,"mixsongid":4,"filename":"Artist - Song.mp3","hash":"1234567890abcdef1234567890abcdef","timelen":200000}]}}
                        """;
                case "/v1/modify_song_sort":
                    writes++;
                    throw new HttpRequestException("Connection lost after submission.");
                default: throw new InvalidOperationException(request.RequestUri.AbsolutePath);
            }
        });
        var before = PlaylistOrderSnapshot.FromPlaylist((await plugin.GetPlaylistAsync("cloud:7"))!);
        Assert.Equal(["51", "52"], before.EntryKeys);
        Assert.Equal("12", before.Revision);
        var stale = new PlaylistOrderChange(new(before.EntryKeys, "11"), ["52", "51"]);
        Assert.Equal(PlaylistReorderResult.ReadOnly, await plugin.ReorderTracksAsync("42", "cloud:8", stale));
        Assert.Equal(PlaylistReorderResult.Conflict, await plugin.ReorderTracksAsync("42", "cloud:7", stale));
        Assert.Equal(0, writes);
        Assert.Equal(PlaylistReorderResult.Indeterminate,
            await plugin.ReorderTracksAsync("42", "cloud:7", new(before, ["52", "51"])));
        Assert.Equal(1, writes);
        Assert.Equal(1, pages);
    }

    [Fact]
    public void CloudAndLegacyWritesUseKugouEncryptionAndSignatures()
    {
        var session = new KugouSessionState("42", "private-token", Guid.NewGuid().ToString("N"), "refresh");
        const long time = 1700000000;
        const string expectedKey = "bad0ee207bf429bd91402b77fc8f7a5b";
        // MD5("3116" + "LnT6xpN3khm36zse0QzvmgTZ3waWdRSA" + "11440" + "1700000000")
        Assert.Equal(expectedKey, KugouRequestSigner.Digest($"3116LnT6xpN3khm36zse0QzvmgTZ3waWdRSA11440{time}"));

        var cloud = KugouCloudProtocol.CreateCloud(session, new Dictionary<string, object>
        {
            ["listid"] = 123L, ["name"] = "新歌单"
        }, time);
        Assert.Equal(expectedKey, cloud.Query["key"]);
        Assert.Equal("3116", cloud.Query["appid"]);
        Assert.Equal("11440", cloud.Query["clientver"]);
        Assert.Equal(256, cloud.Query["p"].Length);
        Assert.All(cloud.Query["p"], character => Assert.Contains(character, "0123456789ABCDEF"));
        using (var json = JsonDocument.Parse(KugouCloudProtocol.DecryptCloud(cloud.Body, cloud)))
        {
            Assert.Equal(123, json.RootElement.GetProperty("listid").GetInt32());
            Assert.Equal("新歌单", json.RootElement.GetProperty("name").GetString());
        }

        var legacy = KugouCloudProtocol.CreateLegacyPlaylist(session, new Dictionary<string, object>
        {
            ["listid"] = 123L, ["type"] = 1
        }, time);
        Assert.Equal("gztx", legacy.Query["last_area"]);
        Assert.Equal(256, legacy.Query["p"].Length);
        var cipher = Convert.FromBase64String(Encoding.UTF8.GetString(legacy.Body));
        using (var json = JsonDocument.Parse(KugouCloudProtocol.DecryptLegacyPlaylist(cipher, legacy.Md5Hex)))
        {
            Assert.Equal(123, json.RootElement.GetProperty("listid").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("type").GetInt32());
        }
    }

    [Fact]
    public async Task OnlyOwnedListsAcceptSongsAndPersonalLikesCannotBeDeleted()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath == "/v7/get_all_list"
            ? Lists
            : throw new InvalidOperationException());
        var editable = await plugin.GetEditablePlaylistsAsync("42", default);
        Assert.Equal(2, editable.Count);
        var likes = Assert.Single(editable, item => item.IsFavorites);
        Assert.False(likes.IsEditable);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.DeletePlaylistAsync("42", likes.Id));
        await Assert.ThrowsAsync<ProviderException>(() => plugin.UpdatePlaylistAsync("42", likes.Id, "New", null));
        var list = Assert.Single(editable, item => item.IsEditable);
        Assert.Equal("cloud:2", list.Id);
        Assert.True(list.IsEditable);
        Assert.False(list.IsFavorites);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.GetEditablePlaylistsAsync("43", default));
    }

    [Fact]
    public async Task AddingSongsUsesTheCreatedListAndNativeRecordingHash()
    {
        Task<string>? payload = null;
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => """
                {"data":{"info":[{"listid":7,"list_create_userid":42,"name":"Mine","count":0}]}}
                """,
            "/kmr/v2/audio" => """
                {"data":[{"mixsongid":4,"filename":"Artist - Song.mp3","hash":"1234567890abcdef1234567890abcdef","timelen":200000}]}
                """,
            "/cloudlist.service/v6/add_song" => Capture(request, value => payload = value, """{"status":1}"""),
            _ => throw new InvalidOperationException()
        });
        var track = new Track
        {
            Id = new("kugou", "4"), Title = "Song", Duration = TimeSpan.FromSeconds(200),
            ExternalIds = [new("kugou", "4", "song-id"), new("kugou", "1234567890abcdef1234567890abcdef", "audio-hash")]
        };
        await plugin.AddTracksAsync("42", "cloud:7", track.ExternalIdentities, default);
        using var requestBody = JsonDocument.Parse(await payload!);
        var root = requestBody.RootElement;
        Assert.Equal("7", root.GetProperty("listid").GetString());
        var song = root.GetProperty("data")[0];
        Assert.Equal("1234567890abcdef1234567890abcdef", song.GetProperty("hash").GetString());
        Assert.Equal(4, song.GetProperty("mixsongid").GetInt32());
        Assert.Equal(200000, song.GetProperty("timelen").GetInt32());
        await Assert.ThrowsAsync<ProviderException>(() => plugin.AddTracksAsync("43", "cloud:7", track.ExternalIdentities, default));
    }

    [Fact]
    public async Task CannotReplaceTheChosenHashWithAnotherRecording()
    {
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => Lists,
            "/kmr/v2/audio" => """
                {"data":[{"mixsongid":4,"filename":"Artist - Song.mp3","hash":"1234567890abcdef1234567890abcdef"}]}
                """,
            _ => throw new InvalidOperationException("No write should be made.")
        });
        var recording = new ExternalMusicIdentity([new("kugou", "4", "song-id"),
            new("kugou", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "audio-hash")]);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.AddTracksAsync("42", "cloud:3", [recording]));
    }

    [Fact]
    public async Task AddingToLikesLooksUpMissingHashWithoutUsingAnotherEditionsHash()
    {
        Task<string>? payload = null;
        var plugin = await CreateAsync(request => request.RequestUri!.AbsolutePath switch
        {
            "/v7/get_all_list" => Lists,
            "/kmr/v2/audio" => """
                {"data":[{"mixsongid":4,"filename":"Artist - Song.mp3","hash":"1234567890abcdef1234567890abcdef"}]}
                """,
            "/cloudlist.service/v6/add_song" => Capture(request, value => payload = value, """{"status":1}"""),
            _ => throw new InvalidOperationException(request.RequestUri!.AbsolutePath)
        });
        var song = new Track
        {
            Id = new("kugou", "4"), Title = "Song",
            ExternalIdentities = [new([new("kugou", "4", "song-id")]),
                new([new("kugou", "5", "song-id"), new("kugou", "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa", "audio-hash")])]
        };
        await plugin.AddTracksAsync("42", "cloud:3", [song.ExternalIdentities[0]]);
        using var requestBody = JsonDocument.Parse(await payload!);
        Assert.Equal("3", requestBody.RootElement.GetProperty("listid").GetString());
        var added = requestBody.RootElement.GetProperty("data")[0];
        Assert.Equal(4, added.GetProperty("mixsongid").GetInt32());
        Assert.Equal("1234567890abcdef1234567890abcdef", added.GetProperty("hash").GetString());
    }

    private static string Capture(HttpRequestMessage request, Action<Task<string>> capture, string response)
    {
        capture(request.Content!.ReadAsStringAsync());
        return response;
    }

    private static async Task<KugouUserPlugin> CreateAsync(Func<HttpRequestMessage, string> respond)
    {
        var plugin = new KugouUserPlugin(new TestHandler(request =>
            request.RequestUri!.AbsolutePath == "/v3/get_my_info" ? """{"data":{"userid":42}}""" : respond(request)));
        await plugin.InitializeAsync(KugouAuthenticationTests.SignedIn(), default);
        return plugin;
    }
}
