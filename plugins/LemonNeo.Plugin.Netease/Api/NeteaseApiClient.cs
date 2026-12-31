using System.Net;
using System.Text.Json;
using LemonNeo.Core.Exceptions;
using static LemonNeo.Plugin.Netease.NeteaseJson;
using static LemonNeo.Plugin.Netease.NeteaseTrackMapper;

namespace LemonNeo.Plugin.Netease;

internal sealed class NeteaseApiClient(HttpClient http) : IDisposable
{
    internal static readonly Uri Site = new("https://music.163.com/");
    internal const string UserAgent =
        "Mozilla/5.0 (Windows NT 10.0; Win64; x64) " +
        "AppleWebKit/537.36 (KHTML, like Gecko) Chrome/119.0.0.0 Safari/537.36";

    internal async Task<(string UserId, string Nickname, Uri? AvatarUri)> GetAccountAsync(
        string cookie,
        CancellationToken cancellationToken)
    {
        using var document = await RequestJsonAsync("api/nuser/account/get", cookie, cancellationToken);
        EnsureApiSuccess(document.RootElement);
        if (!document.RootElement.TryGetProperty("profile", out var profile) ||
            profile.ValueKind != JsonValueKind.Object ||
            !TryReadId(profile, "userId", out var userId))
            throw new ProviderException(
                "The cookie is not associated with an authenticated Netease Music profile.");

        return (userId, ReadString(profile, "nickname") ?? userId,
            TryCreateAvatarUri(ReadString(profile, "avatarUrl")));
    }

    internal async Task<JsonDocument> RequestJsonAsync(
        string relativePath,
        string cookie,
        CancellationToken cancellationToken,
        CookieContainer? responseCookies = null,
        HttpMethod? method = null,
        Dictionary<string, string>? form = null)
    {
        using var request = new HttpRequestMessage(
            method ?? HttpMethod.Get,
            new Uri(Site, relativePath));
        if (method == HttpMethod.Post) request.Content = new FormUrlEncodedContent(form ?? []);
        request.Headers.TryAddWithoutValidation("Accept", "application/json, text/plain, */*");
        request.Headers.TryAddWithoutValidation("Accept-Language", "zh-CN,zh;q=0.9");
        request.Headers.TryAddWithoutValidation("Cookie", cookie);
        request.Headers.Referrer = Site;
        request.Headers.TryAddWithoutValidation("User-Agent", UserAgent);

        using var response = await http.SendAsync(
            request,
            HttpCompletionOption.ResponseHeadersRead,
            cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new ProviderException(
                $"Netease request failed with HTTP {(int)response.StatusCode} ({response.ReasonPhrase}).");

        if (responseCookies is not null && response.Headers.TryGetValues("Set-Cookie", out var updates))
            foreach (var update in updates)
            {
                try { responseCookies.SetCookies(request.RequestUri!, update); }
                catch (CookieException) { }
            }

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
        try
        {
            return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken);
        }
        catch (JsonException exception)
        {
            throw new ProviderException("Netease returned an invalid JSON response.", exception);
        }
    }

    internal static void EnsureApiSuccess(JsonElement root)
    {
        var code = ReadInt32(root, "code");
        if (code is not null and not 200) throw new ProviderException($"Netease API returned code {code}.");
    }

    public void Dispose() => http.Dispose();
}
