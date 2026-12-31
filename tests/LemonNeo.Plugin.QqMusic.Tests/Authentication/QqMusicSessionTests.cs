using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Exceptions;
using Xunit;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicSessionTests
{
    private const string Uid = "0123456789";
    private const string Cookie = "uin=1234; musickey=mobile; qm_keyst=web; tmeLoginType=2";

    [Fact]
    public async Task OnlyQqAndWechatAuthorizationAreOffered()
    {
        var plugin = new QqMusicUserPlugin();
        Assert.Equal([AuthMethod.Browser], await plugin.GetAvailableMethodsAsync());
        var options = plugin.CreateWebLoginOptions();
        Assert.Equal(["QQ", "WeChat"], options.Select(option => option.Name));
        Assert.All(options, option =>
        {
            Assert.NotNull(option.CallbackUri);
            Assert.False(option.RequiresCookies);
        });
        await Assert.ThrowsAsync<ProviderException>(() => plugin.AuthenticateAsync(
            new(AuthMethod.Cookie, new Dictionary<string, string> { ["cookie"] = Cookie })));
        Assert.False(plugin.State.IsAuthenticated);
    }

    [Theory]
    [InlineData(0, 1, "QQLogin")]
    [InlineData(1, 2, "Login")]
    public async Task CallbackAloneCreatesARestorableMobileSession(int index, int loginType, string method)
    {
        var vault = new Vault(null);
        var plugin = new QqMusicUserPlugin();
        var requests = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            if (++requests == 1)
            {
                Assert.False(request.Headers.Contains("Cookie"));
                Assert.Equal("/cgi-bin/musics.fcg", request.RequestUri!.AbsolutePath);
                using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
                var rpc = body.RootElement.GetProperty("req_0");
                Assert.Equal(method, rpc.GetProperty("method").GetString());
                Assert.Equal("once", rpc.GetProperty("param").GetProperty("code").GetString());
                return """{"code":0,"req_0":{"code":0,"data":{"musicid":1234,"musickey":"mobile"}}}""";
            }
            Assert.Contains("qm_keyst=mobile", Assert.Single(request.Headers.GetValues("Cookie")));
            return """{"code":0,"data":{"creator":{"nick":"Test"}}}""";
        }));
        var api = new QqMusicApiClient(http);
        await plugin.InitializeSessionAsync(vault, api, default);
        var signedIn = await plugin.CompleteWebLoginAsync(Authorization(plugin, index, loginType, "once"));
        Assert.True(signedIn?.IsAuthenticated);
        var restored = new QqMusicUserPlugin();
        await restored.InitializeSessionAsync(vault, api, default);
        Assert.True(restored.State.IsAuthenticated);
        Assert.Equal("1234", restored.State.UserId);
        Assert.Equal(2, requests);
    }

    private static WebLoginRequest Authorization(QqMusicUserPlugin plugin, int index, int loginType, string code)
    {
        var option = plugin.CreateWebLoginOptions()[index];
        var state = option.StartUri.Query.Split("&state=")[1];
        var callback = new Uri($"{option.CallbackUri}?login_type={loginType}&code={code}&state={state}");
        return new WebLoginRequest(option, callback, []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DeviceSurvivesSignOutRejectedLoginAndRestart(bool existingMobileSession)
    {
        var vault = new Vault(existingMobileSession ? Saved(Cookie) : null);
        var seen = new List<string>();
        using var http = new HttpClient(new Handler(request =>
        {
            Assert.False(request.Headers.Contains("Cookie"));
            using var body = JsonDocument.Parse(request.Content!.ReadAsStringAsync().GetAwaiter().GetResult());
            seen.Add(body.RootElement.GetProperty("comm").GetProperty("uid").GetString()!);
            return """{"code":0,"req_0":{"code":20279}}""";
        }));
        var api = new QqMusicApiClient(http);
        if (existingMobileSession)
        {
            var previous = new QqMusicUserPlugin();
            await previous.InitializeSessionAsync(vault, api, default);
            await previous.SignOutAsync();
        }
        foreach (var code in new[] { "first", "second" })
        {
            var plugin = new QqMusicUserPlugin();
            await plugin.InitializeSessionAsync(vault, api, default);
            Assert.False(plugin.State.IsAuthenticated);
            var error = await Assert.ThrowsAsync<ProviderException>(() =>
                plugin.CompleteWebLoginAsync(Authorization(plugin, 0, 1, code)));
            Assert.Equal("QQ Music QQLogin API returned code 20279.", error.Message);
            Assert.False(plugin.State.IsAuthenticated);
        }
        Assert.Equal(2, seen.Count);
        Assert.Matches("^[0-9]{10}$", seen[0]);
        Assert.Equal(seen[0], seen[1]);
        if (existingMobileSession) Assert.Equal(Uid, seen[0]);
    }

    [Fact]
    public void MobileLoginPreservesTheMusicSitesOwnTicket()
    {
        using var result = JsonDocument.Parse("""{"musicid":1234,"musickey":"rpc-test"}""");
        var cookies = new CookieContainer();
        cookies.SetCookies(QqMusicApiClient.RpcUri, "qm_keyst=web-test; Domain=y.qq.com; Path=/; Secure");
        var session = QqMusicUserPlugin.ReadSession(result.RootElement, "p_skey=sso-test", cookies, 2, null, Uid);
        Assert.Equal("1234", session.UserId);
        Assert.Contains("musickey=rpc-test", session.Cookie);
        Assert.Contains("qm_keyst=web-test", session.Cookie);
        Assert.DoesNotContain("p_skey", session.Cookie);
        Assert.Equal(353397744, session.Gtk);
        Assert.Equal(("web-test", 2), QqMusicUserPlugin.FeedbackLogin(session));
    }

    [Theory]
    [InlineData(true, 191027322)]
    [InlineData(false, 362803197)]
    public void RefreshDoesNotMixOldAndNewTickets(bool receivesCookie, long expectedGtk)
    {
        using var result = JsonDocument.Parse("""{"musicid":1234,"musickey":"music-new"}""");
        var updates = new CookieContainer();
        if (receivesCookie) updates.SetCookies(QqMusicApiClient.RpcUri, "qm_keyst=new-web; Path=/; Secure");
        var session = QqMusicUserPlugin.ReadSession(result.RootElement,
            "uin=1234; qm_keyst=web-test; qqmusic_key=music-old", updates, 2, "1234", Uid);
        Assert.DoesNotContain("music-old", session.Cookie);
        Assert.DoesNotContain("web-test", session.Cookie);
        Assert.Equal(expectedGtk, session.Gtk);
        Assert.Equal(expectedGtk, QqMusicUserPlugin.RpcGtk(session.Cookie));
    }

    [Fact]
    public void MismatchedMusicCookieCannotChangeTheAccount()
    {
        using var result = JsonDocument.Parse("""{"musicid":1234,"musickey":"music-new"}""");
        var updates = new CookieContainer();
        updates.SetCookies(QqMusicApiClient.RpcUri, "qm_str_musicid=2345; Path=/; Secure");
        Assert.Throws<ProviderException>(() =>
            QqMusicUserPlugin.ReadSession(result.RootElement, "uin=1234", updates, 2, "1234", Uid));
    }

    [Theory]
    [InlineData("""{"musicid":1234}""")]
    [InlineData("""{"musicid":2345,"musickey":"music-new"}""")]
    public void MissingOrWrongAccountRefreshCannotReusePreviousSession(string response)
    {
        using var result = JsonDocument.Parse(response);
        Assert.Throws<ProviderException>(() => QqMusicUserPlugin.ReadSession(result.RootElement,
            "uin=1234; qm_keyst=web-test", new CookieContainer(), 2, "1234", Uid));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("short")]
    [InlineData("012345678X")]
    public async Task SessionsWithoutAMobileUidAreIgnored(string? uid)
    {
        var plugin = new QqMusicUserPlugin();
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException()));
        var saved = uid is null
            ? """{"Credentials":{"Cookie":"uin=1234; qm_keyst=web","UserId":"1234","Gtk":5381},"Account":{"UserId":"1234"}}"""
            : Saved(Cookie, uid);
        await plugin.InitializeSessionAsync(new Vault(saved), new QqMusicApiClient(http), default);
        Assert.False(plugin.State.IsAuthenticated);
    }

    [Fact]
    public async Task NoLegacySecretsAreReadWhenSessionIsMissing()
    {
        var plugin = new QqMusicUserPlugin();
        using var http = new HttpClient(new Handler(_ => throw new InvalidOperationException()));
        await plugin.InitializeSessionAsync(new Vault(null), new QqMusicApiClient(http), default);
        Assert.False(plugin.State.IsAuthenticated);
    }

    [Fact]
    public async Task FailedMobileRenewalCannotFallBackToCachedCredentialsOrWebLogin()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            requests++;
            Assert.Equal("/cgi-bin/musics.fcg", request.RequestUri!.AbsolutePath);
            return """{"code":0,"req_0":{"code":80105}}""";
        }));
        var plugin = new QqMusicUserPlugin();
        await plugin.InitializeSessionAsync(new Vault(Saved(Cookie + "; qm_refresh_key=refresh")),
            new QqMusicApiClient(http), default);
        Assert.True(plugin.State.IsAuthenticated);
        var error = await Assert.ThrowsAsync<ProviderException>(() => plugin.GetEditablePlaylistsAsync("1234"));
        Assert.Equal("QQ Music Login API returned code 80105.", error.Message);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task RejectedDirectoryQueryDoesNotFallBackToWebProfile()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler(request =>
        {
            requests++;
            Assert.Equal("/cgi-bin/musicu.fcg", request.RequestUri!.AbsolutePath);
            return """{"code":0,"req":{"code":80105}}""";
        }));
        var plugin = new QqMusicUserPlugin();
        await plugin.InitializeSessionAsync(new Vault(Saved(Cookie)), new QqMusicApiClient(http), default);
        await using var collections = plugin.GetUserPlaylistCollectionsAsync().GetAsyncEnumerator();
        var error = await Assert.ThrowsAsync<ProviderException>(() => collections.MoveNextAsync().AsTask());
        Assert.Equal("QQ Music GetPlaylistByUin API returned code 80105.", error.Message);
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task ExpiredWriteIsNotReplayedOrReplacedWithASignInHint()
    {
        var requests = 0;
        using var http = new HttpClient(new Handler(_ =>
        {
            requests++;
            return """{"code":0,"req_0":{"code":1000}}""";
        }));
        var plugin = new QqMusicUserPlugin();
        await plugin.InitializeSessionAsync(new Vault(Saved(Cookie)), new QqMusicApiClient(http), default);
        var error = await Assert.ThrowsAsync<QqSessionExpiredException>(() =>
            plugin.CreatePlaylistAsync("1234", "Test", null));
        Assert.Equal("QQ Music AddPlaylist API returned code 1000.", error.Message);
        Assert.Equal(1, requests);
        Assert.False(plugin.State.IsAuthenticated);
    }

    private static string Saved(string cookie, string uid = Uid) => JsonSerializer.Serialize(new
    {
        Credentials = new QqMusicCredentials(cookie, "1234", 5381, uid),
        Account = new AccountSettings("1234", "Test")
    });

    private sealed class Vault(string? saved) : ICredentialVault
    {
        private string? _uid;

        public Task<string?> GetSecretAsync(string key, CancellationToken cancellationToken = default) =>
            Task.FromResult(key switch
            {
                "qqmusic-session" => saved,
                "qqmusic-mobile-uid" => _uid,
                _ => throw new InvalidOperationException()
            });

        public Task SetSecretAsync(string key, string value, CancellationToken cancellationToken = default)
        {
            if (key == "qqmusic-mobile-uid") _uid = value;
            else
            {
                Assert.Equal("qqmusic-session", key);
                saved = value;
            }
            return Task.CompletedTask;
        }

        public Task DeleteSecretAsync(string key, CancellationToken cancellationToken = default)
        {
            Assert.Equal("qqmusic-session", key);
            saved = null;
            return Task.CompletedTask;
        }
    }

    private sealed class Handler(Func<HttpRequestMessage, string> respond) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(respond(request)) });
    }
}
