using System.Globalization;
using System.Net;
using System.Text.Encodings.Web;
using System.Text.Json;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    internal static (string Key, string Type, string Cookie) MobileLogin(QqMusicCredentials session)
    {
        var fields = ReadCookies(session.Cookie);
        var key = Get(fields, "musickey", "qm_keyst", "qqmusic_key");
        if (key is null || !IsCookieValue(key) || !TryNormalizeUserId(session.UserId, out var id))
            throw new ProviderException("QQ Music requires a music login.");
        var type = Get(fields, "tmeLoginType") == "1" || key.StartsWith("W_X", StringComparison.Ordinal) ? "1" : "2";
        var cookie = $"uin={id}; qqmusic_uin={id}; qqmusic_key={key}; qm_keyst={key}; tmeLoginType={type}";
        if (type == "1") cookie += $"; wxuin={id}";
        return (key, type, cookie);
    }
}

internal sealed partial class QqMusicApiClient
{
    private static readonly JsonSerializerOptions MobileJson = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    // Personal-Kanade uses different client versions for signed login and unsigned asset operations.
    // A web ticket can read the library but return 80105 on the same mobile write.
    internal async Task<QqMusicCredentials> MobileLoginAsync(int loginType, object parameters, CancellationToken ct,
        QqMusicCredentials? current = null)
    {
        var uid = current?.MobileUid ?? Random.Shared.NextInt64(10_000_000_000L).ToString("D10", CultureInfo.InvariantCulture);
        var comm = new Dictionary<string, object>
        {
            ["ct"] = 11, ["cv"] = 13020508, ["format"] = "json", ["inCharset"] = "utf-8",
            ["outCharset"] = "utf-8", ["tmeAppID"] = "qqmusic", ["tmeLoginType"] = loginType.ToString(CultureInfo.InvariantCulture),
            ["uid"] = uid, ["v"] = 13020508
        };
        string? cookie = null;
        if (current is not null)
        {
            var login = QqMusicUserPlugin.MobileLogin(current);
            comm["authst"] = login.Key;
            comm["qq"] = current.UserId;
            cookie = login.Cookie;
        }

        var qqLogin = current is null && loginType == 2;
        var method = qqLogin ? "QQLogin" : "Login";
        var module = qqLogin ? "QQConnectLogin.LoginServer" : "music.login.LoginServer";
        var updates = new CookieContainer();
        var root = await SendMobileRpcAsync(comm, module, method, parameters, cookie, ct, updates);
        var data = ReadMobileData(root, method);
        var session = QqMusicUserPlugin.ReadSession(data, current?.Cookie ?? "", updates, loginType, current?.UserId);
        return session with { MobileUid = uid };
    }

    private Task<JsonElement> SendAssetRpcAsync(QqMusicCredentials session, string module, string method,
        object parameters, CancellationToken ct)
    {
        var (key, type, cookie) = QqMusicUserPlugin.MobileLogin(session);
        var comm = new
        {
            authst = key, chid = "10003505", ct = 11, cv = 14090008, format = "json",
            qq = session.UserId, tmeAppID = "qqmusic", tmeLoginType = type, v = 14090008
        };
        return SendMobileRpcAsync(comm, module, method, parameters, cookie, ct);
    }

    private async Task<JsonElement> SendMobileRpcAsync(object comm, string module, string method, object parameters,
        string? cookie, CancellationToken ct, CookieContainer? loginCookies = null)
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            comm, req_0 = new { method, module, param = parameters }
        }, MobileJson);
        var uri = RpcUri;
        if (loginCookies is not null)
        {
            var now = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            uri = new Uri($"https://u.y.qq.com/cgi-bin/musics.fcg?_={now}&sign={QqMusicWebProtocol.Sign(json)}");
        }
        using var request = new HttpRequestMessage(HttpMethod.Post, uri) { Content = new ByteArrayContent(json) };
        request.Content.Headers.ContentType = new("application/json");
        if (loginCookies is not null)
        {
            request.Headers.Referrer = new Uri("https://y.qq.com/");
            request.Headers.TryAddWithoutValidation("Origin", "https://y.qq.com");
            request.Headers.TryAddWithoutValidation("User-Agent",
                "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0.0.0 Safari/537.36");
        }
        else
        {
            request.Headers.TryAddWithoutValidation("User-Agent", "QQMusic 14090008(android 10)");
        }
        if (cookie is not null) request.Headers.TryAddWithoutValidation("Cookie", cookie);
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"QQ Music returned HTTP {(int)response.StatusCode}.");
        if (loginCookies is not null && response.Headers.TryGetValues("Set-Cookie", out var updates))
            foreach (var update in updates)
                loginCookies.SetCookies(uri, update);
        await response.Content.LoadIntoBufferAsync(1024 * 1024, ct);
        await using var stream = await response.Content.ReadAsStreamAsync(ct);
        using var document = await ReadRpcJsonAsync(stream, ct);
        return document.RootElement.Clone();
    }

    private static JsonElement ReadMobileResult(JsonElement root, string method)
    {
        EnsureMobileStatus(root, method, required: true);
        if (!TryGetObject(root, out var result, "req_0"))
            throw new ProviderException($"QQ Music returned no {method} result.");
        EnsureMobileStatus(result, method, required: true);
        return result;
    }

    private static JsonElement ReadMobileData(JsonElement root, string method)
    {
        var result = ReadMobileResult(root, method);
        if (!TryGetObject(result, out var data, "data"))
            throw new ProviderException($"QQ Music returned no {method} data.");
        EnsureMobileStatus(data, method, required: false);
        return data;
    }

    private static void EnsureMobileStatus(JsonElement node, string method, bool required)
    {
        if (node.ValueKind != JsonValueKind.Object) throw new ProviderException($"QQ Music returned an invalid {method} response.");
        EnsureApiSuccess(node, method);
        if ((required || node.TryGetProperty("code", out _)) && ReadInt32(node, "code") != 0)
            throw new ProviderException($"QQ Music did not confirm {method}.");
        foreach (var field in new[] { "subcode", "retCode" })
        {
            if (!node.TryGetProperty(field, out _)) continue;
            var status = ReadInt32(node, field) ?? throw new ProviderException($"QQ Music returned an invalid {field}.");
            if (status != 0) throw new ProviderException($"QQ Music {method} returned {field} {status}.");
        }
    }
}
