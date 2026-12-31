using System.Net;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Xunit;

namespace LemonNeo.Plugin.Kugou.Tests;

public sealed class KugouAuthenticationTests
{
    private const string Qr = """{"status":1,"data":{"qrcode":"private-key"}}""";
    private const string Accepted = """
        {"status":1,"data":{"status":4,"userid":42,"token":"private-token","t1":"refresh","nickname":"Tester"}}
        """;
    private const string Profile = """{"data":{"userid":"42","nickname":"Tester","pic":"https://example.org/avatar.jpg"}}""";

    [Fact]
    public void UsesDistinctWebAndAppSignaturesInOrdinalOrder()
    {
        var values = new Dictionary<string, string> { ["b"] = "2", ["a"] = "1" };
        Assert.Equal("70ccbef64fdcc9271fe883d1d7f07395", KugouRequestSigner.Sign(values, "", true));
        Assert.Equal("ff36da4d618e26b777ad6da375c75228", KugouRequestSigner.Sign(values, "{}", false));
    }

    [Fact]
    public async Task OnlyVerifiedLoginIsSavedAndCanBeRestoredAndRemoved()
    {
        var context = new TestPluginContext();
        var replies = new Queue<string>([Qr, """{"data":{"status":1}}""", """{"data":{"status":2}}""", Accepted]);
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            Assert.Equal("https", request.RequestUri!.Scheme);
            Assert.Contains("signature=", request.RequestUri.Query);
            return replies.Dequeue();
        }));
        await plugin.InitializeAsync(context, default);
        Assert.Equal(["kugou", "kugou-playback"], context.Providers.Select(p => p.Id));
        await using var login = await plugin.BeginQrCodeLoginAsync();
        Assert.True(login.Image.Span.StartsWith(new byte[] { 137, 80, 78, 71, 13, 10, 26, 10 }));
        Assert.Equal(QrCodeLoginStatus.Waiting, await login.CheckAsync());
        Assert.Equal(QrCodeLoginStatus.Scanned, await login.CheckAsync());
        Assert.Empty(context.Secrets);
        Assert.Equal(QrCodeLoginStatus.Authenticated, await login.CheckAsync());
        Assert.Equal("Tester", plugin.State.AccountName);
        Assert.Equal("42", plugin.State.UserId);
        Assert.DoesNotContain("private-token", JsonSerializer.Serialize(context.Get<AccountSettings>()));
        Assert.Single(context.Secrets);
        await plugin.ShutdownAsync(default);

        var restored = new KugouUserPlugin(new TestHandler(_ => Profile));
        await restored.InitializeAsync(context, default);
        Assert.Equal("Tester", restored.State.AccountName);
        await restored.SignOutAsync();
        Assert.False(restored.State.IsAuthenticated);
        Assert.Null(context.Get<AccountSettings>().UserId);
        Assert.Empty(context.Secrets);
        await restored.ShutdownAsync(default);
    }

    [Fact]
    public async Task RefreshAndSignOutCancelPreviouslyIssuedCodes()
    {
        var context = new TestPluginContext();
        var plugin = new KugouUserPlugin(new TestHandler(request =>
            request.RequestUri!.AbsolutePath == "/v2/qrcode" ? Qr : """{"data":{"status":0}}"""));
        await plugin.InitializeAsync(context, default);
        await using var first = await plugin.BeginQrCodeLoginAsync();
        await using var second = await plugin.BeginQrCodeLoginAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => first.CheckAsync());
        Assert.Equal(QrCodeLoginStatus.Expired, await second.CheckAsync());
        await using var third = await plugin.BeginQrCodeLoginAsync();
        await plugin.SignOutAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => third.CheckAsync());
        Assert.Empty(context.Secrets);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task ConfirmedScanUsesItsOwnAccountAndDoesNotRequireAnotherGatewayRequest()
    {
        var context = new TestPluginContext();
        var plugin = new KugouUserPlugin(new TestHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/v2/qrcode" => """{"data":{"key":"private-key","qrcode_img":"corrupt!"}}""",
            "/v2/get_userinfo_qrcode" => """
                {"status":4,"data":{"account":{"userId":42,"token":"private-token"},
                 "userinfo":{"uid":"42","nickname":"Tester","userPic":"//example.org/avatar.jpg"}}}
                """,
            _ => throw new HttpRequestException("The profile gateway is unavailable.")
        }));
        await plugin.InitializeAsync(context, default);
        await using var login = await plugin.BeginQrCodeLoginAsync();
        Assert.False(login.Image.IsEmpty);
        Assert.Equal(QrCodeLoginStatus.Authenticated, await login.CheckAsync());
        Assert.Equal("Tester", plugin.State.AccountName);
        Assert.Equal("https://example.org/avatar.jpg", context.Get<AccountSettings>().AvatarUri);
        Assert.Single(context.Secrets);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData("""{"data":{"status":4,"userid":42,"token":"private-token","userinfo":{"uid":99}}}""", QrCodeLoginFailure.IncompleteAccount)]
    [InlineData("""{"data":{"status":4,"token":"private-token"}}""", QrCodeLoginFailure.IncompleteAccount)]
    [InlineData("""{"data":{"status":4,"userid":42}}""", QrCodeLoginFailure.IncompleteAccount)]
    [InlineData("""{"status":0,"error_code":20018}""", QrCodeLoginFailure.Rejected)]
    [InlineData("""{"status":0,"error_code":20028,"msg":"private-token"}""", QrCodeLoginFailure.VerificationRequired)]
    public async Task InvalidAuthorizationDoesNotLeakOrSaveCredentials(string result, QrCodeLoginFailure reason)
    {
        var context = new TestPluginContext();
        var replies = new Queue<string>([Qr, result]);
        var plugin = new KugouUserPlugin(new TestHandler(_ => replies.Dequeue()));
        await plugin.InitializeAsync(context, default);
        await using var login = await plugin.BeginQrCodeLoginAsync();
        var error = await Assert.ThrowsAsync<QrCodeLoginException>(() => login.CheckAsync());
        Assert.Equal(reason, error.Reason);
        Assert.DoesNotContain("private-token", error.ToString());
        Assert.False(plugin.State.IsAuthenticated);
        Assert.Empty(context.Secrets);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task TransportFailureCanRetryWithTheSameKeyWithoutLeakingTheRequest()
    {
        var checks = 0;
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath == "/v2/qrcode") return Qr;
            Assert.Contains("qrcode=private-key", request.RequestUri.Query);
            if (++checks == 1) throw new HttpRequestException(request.RequestUri.ToString());
            return Accepted;
        }));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        await using var login = await plugin.BeginQrCodeLoginAsync();
        var error = await Assert.ThrowsAsync<QrCodeLoginException>(() => login.CheckAsync());
        Assert.Equal(QrCodeLoginFailure.Network, error.Reason);
        Assert.DoesNotContain("private-key", error.ToString());
        Assert.Equal(QrCodeLoginStatus.Authenticated, await login.CheckAsync());
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task MalformedConfirmationCannotCreateASession()
    {
        var context = new TestPluginContext();
        var replies = new Queue<string>([Qr, "not-json"]);
        var plugin = new KugouUserPlugin(new TestHandler(_ => replies.Dequeue()));
        await plugin.InitializeAsync(context, default);
        await using var login = await plugin.BeginQrCodeLoginAsync();
        await Assert.ThrowsAsync<ProviderException>(() => login.CheckAsync());
        Assert.Empty(context.Secrets);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task NetworkOutagePreservesSavedSession()
    {
        var context = SignedIn();
        var plugin = new KugouUserPlugin(new TestHandler(_ => throw new HttpRequestException("private-token")));
        await plugin.InitializeAsync(context, default);
        Assert.True(plugin.State.IsAuthenticated);
        Assert.Single(context.Secrets);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExpiredSessionIsRenewedAtMostOnce(bool rejected)
    {
        var context = SignedIn();
        var renewals = 0;
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            var uri = request.RequestUri!;
            if (uri.AbsolutePath == "/v5/login_by_token")
            {
                renewals++;
                Assert.Equal("https", uri.Scheme);
                return """{"data":{"userid":42,"token":"updated"}}""";
            }
            return rejected || !uri.Query.Contains("token=updated")
                ? """{"status":0,"error_code":20018}""" : Profile;
        }));
        await plugin.InitializeAsync(context, default);
        Assert.Equal(1, renewals);
        Assert.Equal(!rejected, plugin.State.IsAuthenticated);
        Assert.Equal(rejected, context.Secrets.Count == 0);
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task WebsiteCookiesOutsideTheAuthorizedOriginAreIgnored()
    {
        var plugin = new KugouUserPlugin(new TestHandler(_ => throw new InvalidOperationException()), webEnabled: true);
        await plugin.InitializeAsync(new TestPluginContext(), default);
        var request = new WebLoginRequest(plugin.CreateWebLoginOptions()[0],
            null, [new Cookie("userid", "42", "/", "untrusted.example"), new Cookie("token", "test", "/", "untrusted.example")]);
        Assert.Null(await plugin.CompleteWebLoginAsync(request));
        Assert.Null(await plugin.CompleteWebLoginAsync(request with
        {
            Cookies = [new Cookie("KuGoo", "KugooID=42&t=test", "/", ".kugou.com.untrusted.example")]
        }));
        Assert.Null(await plugin.CompleteWebLoginAsync(request with
        {
            Cookies = [new Cookie("userid", "42", "/", "m.kugou.com"), new Cookie("token", "test", "/", ".kugou.com")]
        }));
        Assert.Null(await plugin.CompleteWebLoginAsync(request with
        {
            Option = new WebLoginOption("QQ", new Uri("http://m.kugou.com/loginReg.php?act=login&logintype=0100")),
            Cookies = [new Cookie("KuGoo", "KugooID=42&t=test", "/", ".kugou.com")]
        }));
        await plugin.ShutdownAsync(default);
    }

    [Fact]
    public async Task UnverifiedWebsiteMethodsAreOptIn()
    {
        var plugin = new KugouUserPlugin(new TestHandler(_ => throw new InvalidOperationException()));
        await plugin.InitializeAsync(new TestPluginContext(), default);
        Assert.Equal([AuthMethod.QrCode], await plugin.GetAvailableMethodsAsync());
        Assert.Empty(plugin.CreateWebLoginOptions());
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task WebLoginRequiresBothProfileAndPlaylistAccess(bool canRead)
    {
        var context = new TestPluginContext();
        var plugin = new KugouUserPlugin(new TestHandler(request => request.RequestUri!.AbsolutePath switch
        {
            "/v3/get_my_info" => Profile,
            "/v7/get_all_list" => canRead ? """{"data":{"info":[]}}""" : """{"error_code":20018}""",
            _ => throw new InvalidOperationException()
        }), webEnabled: true);
        await plugin.InitializeAsync(context, default);
        var request = new WebLoginRequest(plugin.CreateWebLoginOptions()[0], null,
            [new Cookie("userid", "42", "/", ".kugou.com"), new Cookie("token", "test", "/", ".kugou.com")]);
        if (canRead)
            Assert.True((await plugin.CompleteWebLoginAsync(request))?.IsAuthenticated);
        else
            await Assert.ThrowsAsync<ProviderException>(() => plugin.CompleteWebLoginAsync(request));
        Assert.Equal(canRead, plugin.State.IsAuthenticated);
        Assert.Equal(canRead, context.Secrets.Count == 1);
        await plugin.ShutdownAsync(default);
    }

    [Theory]
    [InlineData(0, "0100")]
    [InlineData(1, "1000")]
    [InlineData(2, "account")]
    public async Task OfficialLoginVerifiesTheCompositeKugouCookie(int index, string mode)
    {
        var context = new TestPluginContext();
        var endpoints = new List<string>();
        var plugin = new KugouUserPlugin(new TestHandler(request =>
        {
            var uri = request.RequestUri!;
            Assert.Equal("https", uri.Scheme);
            Assert.Equal("gateway.kugou.com", uri.Host);
            Assert.Contains("userid=42", uri.Query);
            Assert.Contains("token=test%2Btoken", uri.Query);
            endpoints.Add(uri.AbsolutePath);
            return uri.AbsolutePath == "/v3/get_my_info" ? Profile : """{"data":{"info":[]}}""";
        }), webEnabled: true);
        await plugin.InitializeAsync(context, default);
        var option = plugin.CreateWebLoginOptions()[index];
        Assert.Equal("https://m.kugou.com/loginReg.php?act=login&logintype=" + mode, option.StartUri.AbsoluteUri);
        var cookie = new Cookie("KuGoo", "KugooID=42&UserName=ignored&t=test%2Btoken", "/", ".kugou.com");
        var request = new WebLoginRequest(option, null, [cookie]);
        Assert.True((await plugin.CompleteWebLoginAsync(request))?.IsAuthenticated);
        Assert.Equal(["/v3/get_my_info", "/v7/get_all_list"], endpoints);
        Assert.Single(context.Secrets);
        await plugin.ShutdownAsync(default);
    }

    internal static TestPluginContext SignedIn()
    {
        var context = new TestPluginContext();
        context.Secrets["kugou-session"] = JsonSerializer.Serialize(
            new KugouSessionState("42", "private-token", Guid.NewGuid().ToString("N"), "refresh"));
        return context;
    }
}
