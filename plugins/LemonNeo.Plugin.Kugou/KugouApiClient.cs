using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;

namespace LemonNeo.Plugin.Kugou;

internal sealed class KugouSessionExpiredException : Exception;

internal sealed class KugouApiClient(HttpClient http, string mid)
{
    private static readonly Uri Gateway = new("https://gateway.kugou.com/");
    private static readonly Uri Login = new("https://login-user.kugou.com/");
    internal static readonly JsonSerializerOptions JsonOptions = new()
    {
        TypeInfoResolver = new DefaultJsonTypeInfoResolver()
    };

    public string Mid { get; } = mid;

    public async Task<JsonElement> RequestAsync(string path, CancellationToken cancellationToken,
        string? router = null, Dictionary<string, string>? query = null, object? body = null,
        KugouSession? session = null, string? tid = null, bool web = false, bool renewal = false,
        bool retryPublicSearch = false)
    {
        var fields = new Dictionary<string, string>
        {
            ["dfid"] = "-", ["mid"] = Mid, ["uuid"] = "-",
            ["appid"] = KugouRequestSigner.AppId.ToString(CultureInfo.InvariantCulture),
            ["clientver"] = KugouRequestSigner.ClientVersion.ToString(CultureInfo.InvariantCulture),
            ["clienttime"] = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)
        };
        if (query is not null)
            foreach (var (key, value) in query)
                fields[key] = value;
        if (session is not null)
        {
            fields["userid"] = session.UserId;
            fields["token"] = session.Token;
        }

        var payload = body is null ? "" : JsonSerializer.Serialize(body, JsonOptions);
        fields["signature"] = KugouRequestSigner.Sign(fields, payload, web);
        var parameters = string.Join('&', fields.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        var endpoint = new Uri(web || renewal ? Login : Gateway, path + "?" + parameters);
        using var request = new HttpRequestMessage(body is null ? HttpMethod.Get : HttpMethod.Post, endpoint);
        if (body is not null) request.Content = new StringContent(payload, Encoding.UTF8, "application/json");
        if (router is not null) request.Headers.Add("x-router", router);
        if (tid is not null) request.Headers.Add("kg-tid", tid);
        foreach (var name in new[] { "mid", "dfid", "clienttime" })
            request.Headers.Add(name, fields[name]);

        // Requests may contain credentials. Never propagate the URI, raw response or server-supplied text.
        try
        {
            using var response = await http.SendAsync(request, cancellationToken);
            if (retryPublicSearch && body is null && session is null && !response.Headers.Contains("ssa-code") &&
                response.StatusCode is HttpStatusCode.BadGateway or HttpStatusCode.ServiceUnavailable or HttpStatusCode.GatewayTimeout)
            {
                await Task.Delay(250, cancellationToken);
                return await RequestAsync(path, cancellationToken, router, query);
            }
            if (response.StatusCode == HttpStatusCode.Unauthorized && session is not null)
                throw new KugouSessionExpiredException();
            if (web && !response.IsSuccessStatusCode)
            {
                var status = (int)response.StatusCode;
                throw new QrCodeLoginException(status is 408 or >= 500
                    ? QrCodeLoginFailure.Network : QrCodeLoginFailure.Rejected, status);
            }
            if (!response.IsSuccessStatusCode)
                throw new ProviderException($"Kugou {path} returned HTTP {(int)response.StatusCode}.");
            if (response.Headers.Contains("ssa-code"))
                throw VerificationRequired(web);

            await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);
            var root = await JsonSerializer.DeserializeAsync<JsonElement>(stream, JsonOptions, cancellationToken);
            if (root.ValueKind != JsonValueKind.Object)
                throw new ProviderException($"Invalid Kugou {path} response.");
            var code = root.Number("error_code", "errcode") ?? 0;
            if (code == 20028) throw VerificationRequired(web);
            if (session is not null && (code == 20018 || root.Text("msg")?.Contains("登录已过期") == true))
                throw new KugouSessionExpiredException();
            if (code != 0 || root.Number("status") == 0)
            {
                if (web) throw new QrCodeLoginException(QrCodeLoginFailure.Rejected, code);
                throw new ProviderException($"Kugou {path} returned code {code}.");
            }
            return root;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (web) throw new QrCodeLoginException(QrCodeLoginFailure.Network);
            throw new ProviderException($"Kugou {path} timed out.");
        }
        catch (Exception error) when (web && error is HttpRequestException or IOException)
        {
            cancellationToken.ThrowIfCancellationRequested();
            throw new QrCodeLoginException(QrCodeLoginFailure.Network);
        }
        catch (Exception error) when (error is HttpRequestException or IOException or JsonException)
        {
            throw new ProviderException($"Could not read Kugou {path} response.");
        }
    }

    private static LemonNeoException VerificationRequired(bool web) => web
        ? new QrCodeLoginException(QrCodeLoginFailure.VerificationRequired)
        : new ProviderException("Kugou requires verification. Please sign in again.");

    public Task<JsonElement> CloudPlaylistRequestAsync(string path, object body, KugouSession session,
        CancellationToken cancellationToken) =>
        SendCloudAsync(path, KugouCloudProtocol.CreateCloud(session, body), session, cancellationToken, false);

    public Task<JsonElement> LegacyPlaylistRequestAsync(string path, object body, KugouSession session,
        CancellationToken cancellationToken) =>
        SendCloudAsync(path, KugouCloudProtocol.CreateLegacyPlaylist(session, body), session, cancellationToken, true);

    private async Task<JsonElement> SendCloudAsync(string path, KugouCloudRequest payload, KugouSession session,
        CancellationToken cancellationToken, bool legacy)
    {
        var query = string.Join('&', payload.Query.Select(pair => $"{pair.Key}={Uri.EscapeDataString(pair.Value)}"));
        using var request = new HttpRequestMessage(HttpMethod.Post, new Uri(Gateway, path + "?" + query));
        request.Content = new ByteArrayContent(payload.Body);
        request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json") { CharSet = "utf-8" };
        request.Headers.Add("x-router", "cloudlist.service.kugou.com");
        foreach (var name in new[] { "mid", "dfid" })
            request.Headers.Add(name, name == "mid" ? Mid : "-");
        request.Headers.Add("clienttime", payload.Query["clienttime"]);
        using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        if (response.StatusCode == HttpStatusCode.Unauthorized) throw new KugouSessionExpiredException();
        if (!response.IsSuccessStatusCode)
            throw new ProviderException($"Kugou {path} returned HTTP {(int)response.StatusCode}.");
        if (response.Headers.Contains("ssa-code"))
            throw new ProviderException("Kugou requires verification. Please sign in again.");
        var raw = await response.Content.ReadAsByteArrayAsync(cancellationToken);
        var text = legacy
            ? KugouCloudProtocol.DecryptLegacyPlaylist(raw, payload.Md5Hex)
            : KugouCloudProtocol.DecryptCloud(raw, payload);
        JsonElement root;
        try { root = JsonSerializer.Deserialize<JsonElement>(text, JsonOptions); }
        catch (JsonException) { throw new ProviderException($"Kugou {path} returned an invalid response."); }
        if (root.ValueKind != JsonValueKind.Object) throw new ProviderException($"Invalid Kugou {path} response.");
        var status = root.Number("status");
        var code = root.Number("error_code", "errcode") ?? 0;
        if (!legacy && status == 0 || code != 0)
            throw new ProviderException($"Kugou {path} rejected the playlist change.");
        return root;
    }
}

internal static class KugouJson
{
    public static JsonElement Field(this JsonElement value, params ReadOnlySpan<string> names)
    {
        if (value.ValueKind == JsonValueKind.Object)
            foreach (var name in names)
                if (value.TryGetProperty(name, out var field) && field.ValueKind != JsonValueKind.Null)
                    return field;
        return default;
    }

    public static string? Text(this JsonElement value, params ReadOnlySpan<string> names)
    {
        foreach (var name in names)
        {
            var field = value.Field(name);
            if (field.ValueKind is JsonValueKind.String or JsonValueKind.Number &&
                field.ToString().Trim() is { Length: > 0 } text) return text;
        }
        return null;
    }

    public static int? Number(this JsonElement value, params ReadOnlySpan<string> names) =>
        int.TryParse(value.Text(names), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number)
            ? number : null;

    public static IEnumerable<JsonElement> Items(this JsonElement value) =>
        value.ValueKind == JsonValueKind.Array ? value.EnumerateArray() : [];
}
