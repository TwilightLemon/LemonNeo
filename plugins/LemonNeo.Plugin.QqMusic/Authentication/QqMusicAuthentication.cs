using System.Globalization;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    private static readonly Uri WebCallback = new("https://y.qq.com/portal/wx_redirect.html");
    private const string WechatAppId = "wx48db31d50e334801";

    public Task<IReadOnlyList<AuthMethod>> GetAvailableMethodsAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult<IReadOnlyList<AuthMethod>>([AuthMethod.Browser]);
    }

    public Task<AuthenticationState> AuthenticateAsync(
        AuthenticationRequest request,
        CancellationToken cancellationToken = default) =>
        throw new ProviderException("Unsupported QQ Music authentication method.");

    public async Task SignOutAsync(CancellationToken cancellationToken = default)
    {
        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            await Required(_credentials).DeleteSecretAsync(SessionKey, cancellationToken);
            _authentication = null;
            State = new AuthenticationState(false);
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    public IReadOnlyList<WebLoginOption> CreateWebLoginOptions()
    {
        var callback = WebCallback + "?surl=" + Uri.EscapeDataString("https://y.qq.com/n/ryqq/profile/like/song");
        var qq = Uri.EscapeDataString(callback + "&login_type=1");
        var wechat = Uri.EscapeDataString(callback + "&login_type=2");
        return
        [
            new("QQ", new Uri("https://graph.qq.com/oauth2.0/show?which=Login&response_type=code&display=pc" +
                              "&client_id=100497308&scope=get_user_info%2Cget_app_friends&redirect_uri=" +
                              qq + "&state=" + Guid.NewGuid().ToString("N")), WebCallback) { RequiresCookies = false },
            new("WeChat", new Uri("https://open.weixin.qq.com/connect/qrconnect?appid=" + WechatAppId +
                                   "&response_type=code&scope=snsapi_login&redirect_uri=" +
                                   wechat + "&state=" + Guid.NewGuid().ToString("N")), WebCallback) { RequiresCookies = false }
        ];
    }

    public async Task<AuthenticationState?> CompleteWebLoginAsync(WebLoginRequest request,
        CancellationToken cancellationToken = default)
    {
        if (request.Callback is not { } callback) return null;
        var query = ReadQuery(callback);
        if (callback.GetLeftPart(UriPartial.Path) != WebCallback.AbsoluteUri ||
            query.GetValueOrDefault("state") is not { Length: > 0 } state ||
            state != ReadQuery(request.Option.StartUri).GetValueOrDefault("state") ||
            query.GetValueOrDefault("code") is not { Length: > 0 } code)
            throw new ProviderException("QQ Music did not return a valid sign-in response.");
        var wechat = request.Option.StartUri.Host == "open.weixin.qq.com";
        if (query.GetValueOrDefault("login_type") != (wechat ? "2" : "1"))
            throw new ProviderException("QQ Music returned an unexpected sign-in method.");

        await _sessionGate.WaitAsync(cancellationToken);
        try
        {
            var uid = await GetOrCreateMobileUidAsync(cancellationToken);
            var api = Required(_api);
            var authentication = await api.MobileLoginAsync(wechat ? 1 : 2,
                wechat ? new { code, strAppid = WechatAppId } : new { code }, uid, cancellationToken);
            var profile = await api.GetProfileAsync(authentication, cancellationToken);
            var account = new AccountSettings(profile.UserId, profile.Nickname, profile.AvatarUri?.AbsoluteUri);
            await SaveSessionAsync(authentication, account, cancellationToken);
            State = new AuthenticationState(true, profile.Nickname, profile.UserId, profile.AvatarUri);
            _logger?.LogInformation("Authenticated QQ Music user {UserId}.", profile.UserId);
            return State;
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    // The device belongs to this installation. Signing out removes only the account session.
    private async Task<string> GetOrCreateMobileUidAsync(CancellationToken ct)
    {
        var vault = Required(_credentials);
        var uid = await vault.GetSecretAsync(MobileUidKey, ct);
        if (uid is { Length: 10 } && uid.All(char.IsAsciiDigit)) return uid;

        uid = Random.Shared.NextInt64(10_000_000_000L).ToString("D10", CultureInfo.InvariantCulture);
        await vault.SetSecretAsync(MobileUidKey, uid, ct);
        return uid;
    }

    private static Dictionary<string, string> ReadQuery(Uri uri) =>
        ReadPairs(uri.Query.TrimStart('?') + "&" + uri.Fragment.TrimStart('#'), '&', Uri.UnescapeDataString);
}
