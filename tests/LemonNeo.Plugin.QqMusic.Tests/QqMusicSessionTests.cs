using System.Net;
using System.Text.Json;
using LemonNeo.Core.Exceptions;
using Xunit;

namespace LemonNeo.Plugin.QqMusic.Tests;

public sealed class QqMusicSessionTests
{
    [Fact]
    public void BrowserLoginPreservesTheMusicSitesOwnTicket()
    {
        using var result = JsonDocument.Parse("""{"musicid":1234,"musickey":"rpc-test"}""");
        var cookies = new CookieContainer();
        cookies.SetCookies(QqMusicApiClient.RpcUri, "qm_keyst=web-test; Domain=y.qq.com; Path=/; Secure");
        var session = QqMusicUserPlugin.ReadSession(result.RootElement, "p_skey=sso-test", cookies, 2, null);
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
            "uin=1234; qm_keyst=web-test; qqmusic_key=music-old", updates, 2, "1234");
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
            QqMusicUserPlugin.ReadSession(result.RootElement, "uin=1234", updates, 2, "1234"));
    }

    [Theory]
    [InlineData("""{"musicid":1234}""")]
    [InlineData("""{"musicid":2345,"musickey":"music-new"}""")]
    public void MissingOrWrongAccountRefreshCannotReusePreviousSession(string response)
    {
        using var result = JsonDocument.Parse(response);
        Assert.Throws<ProviderException>(() => QqMusicUserPlugin.ReadSession(result.RootElement,
            "uin=1234; qm_keyst=web-test", new CookieContainer(), 2, "1234"));
    }

    [Theory]
    [InlineData("uin=1234; qm_keyst=web-test", 353397744)]
    [InlineData("uin=1234; p_skey=sso-test; qqmusic_key=rpc-test; qm_keyst=web-test", 353397744)]
    [InlineData("uin=1234; qqmusic_key=rpc-test; p_skey=sso-test", 1222445175)]
    public void CookieLoginAndRpcUseSameMusicTicket(string cookie, long expectedGtk)
    {
        Assert.Equal(expectedGtk, QqMusicUserPlugin.ParseCookie(cookie).Gtk);
        Assert.Equal(expectedGtk, QqMusicUserPlugin.RpcGtk(cookie));
    }

    [Fact]
    public void OldSessionsAndPastedCookiesDoNotClaimAMobileDevice()
    {
        var legacy = JsonSerializer.Deserialize<QqMusicCredentials>(
            """{"Cookie":"uin=1234; qm_keyst=web-test","UserId":"1234","Gtk":353397744}""")!;
        Assert.Null(legacy.MobileUid);
        Assert.Equal(legacy, QqMusicUserPlugin.ParseCookie(legacy.Cookie));
        Assert.Equal("web-test", QqMusicUserPlugin.MobileLogin(legacy).Key);
    }

    [Fact]
    public void SsoTicketAloneIsNotAMusicLogin()
    {
        const string sso = "uin=1234; p_skey=sso-test";
        Assert.Equal(940276519, QqMusicUserPlugin.RpcGtk(sso));
        Assert.Throws<ProviderException>(() => QqMusicUserPlugin.ParseCookie(sso));
        Assert.Throws<ProviderException>(() => QqMusicUserPlugin.FeedbackLogin(new(sso, "1234", 5381)));
        Assert.Throws<ProviderException>(() => QqMusicUserPlugin.MobileLogin(new(sso, "1234", 5381)));
    }
}
