using System.Globalization;
using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Abstractions.Storage;
using LemonNeo.Core.Exceptions;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    private const string SessionKey = "qqmusic-session";
    private const string MobileUidKey = "qqmusic-mobile-uid";
    private static readonly Uri WebCallback = new("https://y.qq.com/portal/wx_redirect.html");
    private const string WechatAppId = "wx48db31d50e334801";
    private static readonly JsonSerializerOptions SessionJson = new() { TypeInfoResolver = new DefaultJsonTypeInfoResolver() };
    private readonly SemaphoreSlim _sessionGate = new(1, 1);
    private HttpClient? _http;
    private DateTimeOffset _nextRefresh;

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

    internal async Task InitializeSessionAsync(ICredentialVault vault, QqMusicApiClient api, CancellationToken ct)
    {
        _credentials = vault;
        _api = api;
        _authentication = null;
        State = new AuthenticationState(false);
        if (await vault.GetSecretAsync(SessionKey, ct) is not { } saved) return;
        var session = JsonSerializer.Deserialize<SavedSession>(saved, SessionJson);
        if (session?.Credentials is not { MobileUid: { Length: 10 } uid, Cookie.Length: > 0 } credentials ||
            !uid.All(char.IsAsciiDigit) || session.Account is null || session.Account.UserId != credentials.UserId ||
            string.IsNullOrEmpty(credentials.UserId) || !HasMobileLogin(credentials)) return;

        // Retain the device used by an existing mobile session across the next sign-out.
        if (await vault.GetSecretAsync(MobileUidKey, ct) != uid)
            await vault.SetSecretAsync(MobileUidKey, uid, ct);

        // Defer renewal to the first request so a network error does not prevent plugin registration.
        _authentication = credentials;
        _nextRefresh = default;
        var account = session.Account;
        State = new AuthenticationState(true, account.Nickname ?? account.UserId, account.UserId, TryCreateUri(account.AvatarUri));
    }

    private async Task SaveSessionAsync(QqMusicCredentials credentials, AccountSettings account, CancellationToken ct)
    {
        var saved = JsonSerializer.Serialize(new SavedSession(credentials, account), SessionJson);
        await Required(_credentials).SetSecretAsync(SessionKey, saved, ct);
        _authentication = credentials;
        _nextRefresh = DateTimeOffset.UtcNow.AddHours(12);
    }

    private async Task<QqMusicCredentials?> EnsureSessionAsync(CancellationToken ct)
    {
        await _sessionGate.WaitAsync(ct);
        try
        {
            if (_authentication is not { } current || DateTimeOffset.UtcNow < _nextRefresh) return _authentication;

            var cookies = ReadCookies(current.Cookie);
            var refreshToken = Get(cookies, "psrf_qqrefresh_token", "wxrefresh_token");
            var refreshKey = Get(cookies, "qm_refresh_key");
            if (refreshToken is null && refreshKey is null)
            {
                _nextRefresh = DateTimeOffset.MaxValue;
                return current;
            }

            var loginType = cookies["tmeLoginType"] == "1" ? 1 : 2;
            var parameters = new Dictionary<string, object>
            {
                ["openid"] = Get(cookies, "psrf_qqopenid", "wxopenid") ?? "",
                ["refresh_token"] = refreshToken ?? "",
                ["musickey"] = cookies["musickey"],
                ["refresh_key"] = refreshKey ?? "",
                ["loginMode"] = 2
            };
            if (loginType == 1)
            {
                parameters["str_musicid"] = current.UserId;
                parameters["unionid"] = Get(cookies, "psrf_qqunionid") ?? "";
            }
            else
            {
                parameters["musicid"] = ulong.Parse(current.UserId, CultureInfo.InvariantCulture);
                parameters["access_token"] = Get(cookies, "psrf_qqaccess_token") ?? "";
                parameters["expired_in"] = long.TryParse(Get(cookies, "psrf_access_token_expiresAt"), out var expires) ? expires : 0L;
            }

            var refreshed = await Required(_api).MobileLoginAsync(loginType, parameters, current.MobileUid, ct, current);
            await SaveSessionAsync(refreshed,
                new AccountSettings(State.UserId, State.AccountName, State.AvatarUri?.AbsoluteUri), CancellationToken.None);
            return refreshed;
        }
        catch (QqSessionExpiredException)
        {
            MarkSessionExpired();
            throw;
        }
        finally
        {
            _sessionGate.Release();
        }
    }

    private void MarkSessionExpired()
    {
        _authentication = null;
        State = new AuthenticationState(false);
        SessionExpired?.Invoke();
    }

    internal async Task<T> WithSessionAsync<T>(Func<QqMusicCredentials, CancellationToken, Task<T>> operation,
        CancellationToken ct)
    {
        var current = await EnsureSessionAsync(ct) ?? throw new ProviderException("QQ Music is not signed in.");
        try
        {
            return await operation(current, ct);
        }
        catch (QqSessionExpiredException)
        {
            // A rejected request must never be replayed. Renew only on a subsequent request.
            await _sessionGate.WaitAsync(CancellationToken.None);
            try
            {
                if (ReferenceEquals(_authentication, current))
                {
                    if (Get(ReadCookies(current.Cookie), "psrf_qqrefresh_token", "wxrefresh_token", "qm_refresh_key") is null)
                        MarkSessionExpired();
                    else
                        _nextRefresh = default;
                }
            }
            finally
            {
                _sessionGate.Release();
            }
            throw;
        }
    }

    internal static QqMusicCredentials ReadSession(JsonElement result, string previousCookie, CookieContainer updates,
        int loginType, string? expectedUserId, string mobileUid)
    {
        var cookies = ReadCookies(previousCookie);
        var issued = ReadCookies(updates.GetCookieHeader(QqMusicApiClient.RpcUri));
        foreach (var (name, value) in issued) cookies[name] = value;
        var issuedId = Get(issued, "qm_str_musicid", "musicid", "qqmusic_uin");
        var rawId = ReadField(result, "str_musicid", "musicid", "uin") ?? issuedId ?? expectedUserId;
        // A refresh must never pair a new RPC key with a previous session's web ticket.
        string? Issued(string name) => Get(issued, name) ?? ReadField(result, name);
        var key = ReadField(result, "musickey") ?? Get(issued, "musickey");
        var web = Issued("qm_keyst");
        var qq = Issued("qqmusic_key");
        if (rawId is null || !TryNormalizeUserId(rawId, out var id) || key is null ||
            !IsCookieValue(key) || !IsCookieValue(web ?? key) || !IsCookieValue(qq ?? key) ||
            (issuedId is not null && (!TryNormalizeUserId(issuedId, out var cookieId) || cookieId != id)) ||
            (expectedUserId is not null && expectedUserId != id))
            throw new ProviderException("QQ Music did not return a complete session.");

        // Preserve distinct tickets when supplied. Some replies only supply one alias.
        foreach (var name in new[] { "uin", "qqmusic_uin", "musicid", "qm_str_musicid" }) cookies[name] = id;
        cookies["musickey"] = key;
        cookies["qqmusic_key"] = qq ?? key;
        cookies["qm_keyst"] = web ?? qq ?? key;
        cookies[loginType == 1 ? "wxuin" : "uin"] = id;
        cookies["login_type"] = loginType == 1 ? "2" : "1";
        cookies["tmeLoginType"] = loginType.ToString(CultureInfo.InvariantCulture);
        foreach (var (name, fields) in new (string, string[])[]
                 {
                     ("psrf_qqopenid", ["openid", "openId"]),
                     ("psrf_qqunionid", ["unionid", "unionId"]),
                     ("psrf_qqrefresh_token", ["refresh_token", "refreshToken"]),
                     ("psrf_qqaccess_token", ["access_token", "accessToken"]),
                     ("psrf_access_token_expiresAt", ["expired_at", "expiredAt", "expired_in"]),
                     ("qm_refresh_key", ["refresh_key", "refreshKey"])
                 })
            if (ReadField(result, fields) is { } token && IsCookieValue(token)) cookies[name] = token;

        var sessionCookies = cookies.Where(pair => pair.Key is "uin" or "wxuin" or "qqmusic_uin" or "musicid" or
            "qm_str_musicid" or "qqmusic_key" or "musickey" or "qm_keyst" or "login_type" or "tmeLoginType" or
            "psrf_qqopenid" or "psrf_qqunionid" or "psrf_qqrefresh_token" or "psrf_qqaccess_token" or
            "psrf_access_token_expiresAt" or "qm_refresh_key" or "wxopenid" or "wxrefresh_token");
        return new QqMusicCredentials(string.Join("; ", sessionCookies.Select(pair => $"{pair.Key}={pair.Value}")),
            id, CalculateGtk(cookies["qm_keyst"]), mobileUid);
    }

    internal static long RpcGtk(string cookie) =>
        Get(ReadCookies(cookie), "qm_keyst") is { } key ? CalculateGtk(key) : 5381;

    private static string? ReadField(JsonElement value, params string[] fields)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        foreach (var field in fields)
            if (value.TryGetProperty(field, out var child) && child.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
                child.ToString() is { Length: > 0 } text) return text;
        return null;
    }

    private static Dictionary<string, string> ReadQuery(Uri uri) =>
        ReadPairs(uri.Query.TrimStart('?') + "&" + uri.Fragment.TrimStart('#'), '&', Uri.UnescapeDataString);

    private static Dictionary<string, string> ReadCookies(string cookie) => ReadPairs(cookie, ';', value => value.Trim('"'));

    private static Dictionary<string, string> ReadPairs(string value, char separator, Func<string, string> decode)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in value.Split(separator, StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            var index = pair.IndexOf('=');
            if (index > 0) result[pair[..index].Trim()] = decode(pair[(index + 1)..].Trim());
        }
        return result;
    }

    private static string? Get(Dictionary<string, string> values, params string[] keys) =>
        keys.Select(key => values.GetValueOrDefault(key)).FirstOrDefault(value => !string.IsNullOrWhiteSpace(value));

    private static bool IsCookieValue(string value) => value.IndexOfAny([';', '\r', '\n']) < 0;

    private sealed record SavedSession(QqMusicCredentials Credentials, AccountSettings Account);
}
