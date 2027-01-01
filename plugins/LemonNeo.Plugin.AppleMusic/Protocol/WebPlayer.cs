using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.RegularExpressions;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.AppleMusic;

// The public web client changes independently of the library API. Only its own
// site receives bootstrap requests, and those never carry account cookies.
internal sealed partial class WebPlayer(HttpClient http)
{
    private static readonly Uri Site = new("https://music.apple.com/");
    internal static readonly Uri Api = new("https://amp-api.music.apple.com/v1/me/");
    internal static readonly Uri Catalog = new("https://amp-api.music.apple.com/v1/catalog/");
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string? _authorization;
    private DateTimeOffset _refreshAt;

    internal async Task<HttpResponseMessage> SendAsync(HttpMethod method, Uri url, string? userToken,
        string? storefront, CancellationToken ct, object? body = null, bool authenticatedCatalog = false)
    {
        var personal = Api.IsBaseOf(url);
        if (url.UserInfo.Length > 0 || !personal && (method != HttpMethod.Get || !Catalog.IsBaseOf(url)))
            throw new ProviderException("Invalid Apple Music address.");
        if ((personal || authenticatedCatalog) && string.IsNullOrEmpty(userToken))
            throw new ProviderException("Sign in to Apple Music first.");

        string? rejected = null;
        for (var attempt = 0; ; attempt++)
        {
            var bearer = await GetAuthorizationAsync(rejected, ct);
            using var request = new HttpRequestMessage(method, url);
            if (body is not null) request.Content = JsonContent.Create(body);
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", bearer);
            request.Headers.Add("Origin", Site.GetLeftPart(UriPartial.Authority));
            request.Headers.Referrer = Site;
            request.Headers.Accept.ParseAdd("application/json");
            if (personal)
                request.Headers.Add("Cookie", $"media-user-token={userToken}" +
                    (storefront is null ? "" : $"; itcouid={storefront}"));
            else if (authenticatedCatalog)
                request.Headers.Add("media-user-token", userToken);
            var response = await http.SendAsync(request, ct);
            // Never replay a write, even if authorization changed during the request.
            if (method != HttpMethod.Get || response.StatusCode != HttpStatusCode.Unauthorized || attempt != 0)
                return response;
            response.Dispose();
            rejected = bearer;
        }
    }

    private async Task<string> GetAuthorizationAsync(string? rejected, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            if (_authorization is not null && _authorization != rejected && DateTimeOffset.UtcNow < _refreshAt)
                return _authorization;

            var html = await GetPublicPageAsync(Site, ct);
            var script = IndexScript().Match(html);
            if (script.Success)
            {
                var js = await GetPublicPageAsync(new Uri(Site, script.Groups[1].Value), ct);
                foreach (Match match in WebToken().Matches(js))
                {
                    if (!TryGetExpiry(match.Groups[1].Value, out var expiry)) continue;
                    _refreshAt = expiry.AddMinutes(-5);
                    return _authorization = match.Value;
                }
            }
            throw new ProviderException("Apple Music web player is unavailable or has changed. Try updating Lemon Neo.");
        }
        finally { _gate.Release(); }
    }

    private async Task<string> GetPublicPageAsync(Uri url, CancellationToken ct)
    {
        for (var i = 0; i < 6 && Site.IsBaseOf(url) && url.UserInfo.Length == 0; i++)
        {
            using var response = await http.GetAsync(url, ct);
            if (response.StatusCode == HttpStatusCode.OK) return await response.Content.ReadAsStringAsync(ct);
            if ((int)response.StatusCode is < 300 or >= 400 || response.Headers.Location is not { } location)
                break;
            url = new Uri(url, location);
        }
        throw new ProviderException("Could not load the Apple Music website.");
    }

    // Only use the expiry for cache scheduling. The service validates the signature.
    private static bool TryGetExpiry(string payload, out DateTimeOffset expiry)
    {
        expiry = default;
        try
        {
            using var json = JsonDocument.Parse(System.Buffers.Text.Base64Url.DecodeFromChars(payload));
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("iss", out var issuer) || !issuer.ValueEquals("AMPWebPlay") ||
                !root.TryGetProperty("exp", out var exp) || !exp.TryGetInt64(out var seconds)) return false;
            expiry = DateTimeOffset.FromUnixTimeSeconds(seconds);
            return expiry > DateTimeOffset.UtcNow;
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentOutOfRangeException or InvalidOperationException)
        {
            return false;
        }
    }

    [GeneratedRegex("""<script\b[^>]*\bsrc=["'](?:https://music\.apple\.com)?(/?assets/index(?!-legacy)[\w.~-]*\.js)["']""", RegexOptions.IgnoreCase)]
    private static partial Regex IndexScript();

    [GeneratedRegex(@"eyJ[\w-]{1,512}\.([\w-]{1,4096})\.[\w-]{1,512}", RegexOptions.CultureInvariant)]
    private static partial Regex WebToken();
}
