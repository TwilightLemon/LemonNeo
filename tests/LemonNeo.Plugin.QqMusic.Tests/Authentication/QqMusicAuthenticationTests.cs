using System.Text.Json;
using LemonNeo.Core.Exceptions;
using Xunit;
using static LemonNeo.Plugin.QqMusic.Tests.QqMusicFixture;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicAuthenticationTests
{
    [Fact]
    public void LoginSignatureMatchesPublishedQmwebFixture()
    {
        Assert.Equal("zzcfb3415bc4nfoxmd9uik71mkomtubjfjp141a1cbbcc", QqMusicWebProtocol.Sign("hello world"u8));
    }

    [Theory]
    [InlineData(2, "QQConnectLogin.LoginServer", "QQLogin")]
    [InlineData(1, "music.login.LoginServer", "Login")]
    public async Task LoginAndRefreshKeepMobileContextWithoutSendingBrowserCookies(int type, string module, string method)
    {
        string? uid = null;
        var requests = 0;
        using var http = CreateClient(request =>
        {
            var refreshing = requests++ != 0;
            var bytes = request.Content!.ReadAsByteArrayAsync().Result;
            Assert.Equal(HttpMethod.Post, request.Method);
            Assert.Equal("https://u.y.qq.com/cgi-bin/musics.fcg", request.RequestUri!.GetLeftPart(UriPartial.Path));
            Assert.EndsWith("&sign=" + QqMusicWebProtocol.Sign(bytes), request.RequestUri.Query);
            Assert.Equal("application/json", request.Content.Headers.ContentType?.MediaType);
            Assert.Equal("https://y.qq.com/", request.Headers.Referrer?.AbsoluteUri);
            using var doc = JsonDocument.Parse(bytes);
            var comm = doc.RootElement.GetProperty("comm");
            Assert.Equal(11, comm.GetProperty("ct").GetInt32());
            Assert.Equal(13020508, comm.GetProperty("cv").GetInt32());
            Assert.Equal(13020508, comm.GetProperty("v").GetInt32());
            Assert.Equal(type.ToString(), comm.GetProperty("tmeLoginType").GetString());
            var rpc = doc.RootElement.GetProperty("req_0");
            Assert.Equal(refreshing ? "music.login.LoginServer" : module, rpc.GetProperty("module").GetString());
            Assert.Equal(refreshing ? "Login" : method, rpc.GetProperty("method").GetString());
            if (!refreshing)
            {
                Assert.False(request.Headers.Contains("Cookie"));
                Assert.False(comm.TryGetProperty("authst", out _));
                Assert.Equal("one-time", rpc.GetProperty("param").GetProperty("code").GetString());
                uid = comm.GetProperty("uid").GetString();
                Assert.Equal("0123456789", uid);
                var response = Json("""{"code":0,"req_0":{"code":0,"data":{"musicid":1234,"musickey":"rpc","refresh_key":"refresh"}}}""");
                response.Headers.TryAddWithoutValidation("Set-Cookie", "qm_keyst=web; Domain=y.qq.com; Path=/; Secure");
                return response;
            }
            Assert.Equal(uid, comm.GetProperty("uid").GetString());
            Assert.Equal("1234", comm.GetProperty("qq").GetString());
            Assert.Equal("rpc", comm.GetProperty("authst").GetString());
            var cookie = Assert.Single(request.Headers.GetValues("Cookie"));
            Assert.Equal(type == 1, cookie.Contains("wxuin=1234"));
            Assert.DoesNotContain("refresh", cookie);
            Assert.Contains("qm_keyst=rpc", cookie);
            Assert.Equal("refresh", rpc.GetProperty("param").GetProperty("refresh_key").GetString());
            return Json("""{"code":0,"req_0":{"code":0,"data":{"musicid":1234,"musickey":"rotated"}}}""");
        });
        var api = new QqMusicApiClient(http);
        var first = await api.MobileLoginAsync(type, new { code = "one-time" }, "0123456789", default);
        Assert.Equal(uid, first.MobileUid);
        Assert.Contains("qm_keyst=web", first.Cookie);
        Assert.Contains("qm_refresh_key=refresh", first.Cookie);
        var restored = JsonSerializer.Deserialize<QqMusicCredentials>(JsonSerializer.Serialize(first))!;
        var updated = await api.MobileLoginAsync(type, new { refresh_key = "refresh" }, restored.MobileUid, default, restored);
        Assert.Equal(uid, updated.MobileUid);
        Assert.Equal("rotated", QqMusicUserPlugin.MobileLogin(updated).Key);
        Assert.DoesNotContain("qm_keyst=web", updated.Cookie);
        Assert.Equal(2, requests);
    }

    [Theory]
    [InlineData("""{"code":0,"req_0":{"code":80105,"data":{"musicid":1234,"musickey":"bad"}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"musickey":"missing-user"}}}""")]
    [InlineData("""{"code":0,"req_0":{"code":0,"data":{"musicid":1234}}}""")]
    [InlineData("invalid")]
    public async Task InvalidLoginCannotReuseAnAuthorizationCode(string response)
    {
        var count = 0;
        using var http = CreateClient(_ => { count++; return Json(response); });
        await Assert.ThrowsAsync<ProviderException>(() =>
            new QqMusicApiClient(http).MobileLoginAsync(2, new { code = "one-time" }, "0123456789", default));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task ReadsAccountDetailsFromProfile()
    {
        using var http = CreateClient(_ => Json("""
            {"code":0,"data":{"creator":{"nick":"Test user","headpic":"//y.gtimg.cn/avatar.jpg"}}}
            """));
        var profile = await new QqMusicApiClient(http).GetProfileAsync(Authentication, default);
        Assert.Equal("1234", profile.UserId);
        Assert.Equal("Test user", profile.Nickname);
        Assert.Equal("https://y.gtimg.cn/avatar.jpg", profile.AvatarUri?.AbsoluteUri);
    }
}
