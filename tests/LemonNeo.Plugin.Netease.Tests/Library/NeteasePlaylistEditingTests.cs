using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Xunit;

namespace LemonNeo.Plugin.Netease.Tests;

public sealed class NeteasePlaylistEditingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(5)]
    public async Task ReorderUsesAuthoritativeTrackIdsAndRejectsOtherAccounts(int specialType)
    {
        var handler = new OrderHandler(specialType);
        var context = new TestPluginContext();
        context.Register(nameof(AccountSettings), new AccountSettings("42"));
        context.Secrets["music-163-cookie"] = "MUSIC_U=test";
        var plugin = new NeteaseUserPlugin(handler);
        await plugin.InitializeAsync(context, default);
        var change = new PlaylistOrderChange(new(["2", "1"]), ["1", "2"]);
        await Assert.ThrowsAsync<ProviderException>(() => plugin.ReorderTracksAsync("43", "7", change));
        Assert.Equal(PlaylistReorderResult.Accepted, await plugin.ReorderTracksAsync("42", "7", change));
        handler.Owner = 43;
        Assert.Equal(PlaylistReorderResult.ReadOnly, await plugin.ReorderTracksAsync("42", "7", change));
        var fields = Uri.UnescapeDataString(Assert.Single(handler.Writes)).Split('&');
        Assert.Contains("op=update", fields);
        Assert.Contains("pid=7", fields);
        Assert.Contains("""trackIds=["1","2"]""", fields);
        await plugin.ShutdownAsync(default);
    }

    private sealed class OrderHandler(int specialType) : HttpMessageHandler
    {
        public int Owner { get; set; } = 42;
        public List<string> Writes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/api/playlist/manipulate/tracks")
                Writes.Add(await request.Content!.ReadAsStringAsync(token));
            var body = path switch
            {
                "/api/nuser/account/get" => """{"code":200,"profile":{"userId":42}}""",
                "/api/v6/playlist/detail" => $$$"""
                    {"code":200,"playlist":{"id":7,"userId":{{{Owner}}},"name":"Mine","specialType":{{{specialType}}},"trackCount":2,
                     "trackIds":[{"id":2},{"id":1}],"tracks":[{"id":1,"name":"One"},{"id":2,"name":"Two"}]}}
                    """,
                _ => """{"code":200}"""
            };
            return new HttpResponseMessage { Content = new StringContent(body) };
        }
    }

    [Fact]
    public void WeapiPayloadUsesBothAesLayersAndRsaProtectedSecret()
    {
        const string secret = "abcdefghijklmnop";
        var payload = new Dictionary<string, object>
        {
            ["name"] = "我的歌单", ["csrf_token"] = "csrf"
        };
        var (parameters, key) = NeteaseWebCrypto.Encrypt(payload, secret);
        Assert.Equal(256, key.Length);
        Assert.All(key, character => Assert.Contains(character, "0123456789abcdef"));
        var outer = Convert.FromBase64String(parameters);
        var inner = Encoding.UTF8.GetString(Decrypt(outer, secret));
        var plain = Encoding.UTF8.GetString(Decrypt(Convert.FromBase64String(inner), "0CoJUm6Qyw8W8jud"));
        using var document = JsonDocument.Parse(plain);
        Assert.Equal("我的歌单", document.RootElement.GetProperty("name").GetString());
        Assert.Equal("csrf", document.RootElement.GetProperty("csrf_token").GetString());
    }

    private static byte[] Decrypt(byte[] cipher, string key)
    {
        using var aes = Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.IV = Encoding.UTF8.GetBytes("0102030405060708");
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var decryptor = aes.CreateDecryptor();
        return decryptor.TransformFinalBlock(cipher, 0, cipher.Length);
    }
}
