using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    private const string PlaylistEditFailed = "Netease rejected the playlist change.";

    public async Task<IReadOnlyList<RemotePlaylistSummary>> GetEditablePlaylistsAsync(string userId,
        CancellationToken cancellationToken = default)
    {
        var (_, current) = await RequiredAuthenticationAsync(cancellationToken);
        if (current != userId) throw new ProviderException("Netease account changed.");
        var result = new List<RemotePlaylistSummary>();
        await foreach (var playlist in GetUserPlaylistsAsync(cancellationToken))
            if (playlist.IsEditable || playlist.IsFavorites) result.Add(playlist);
        return result;
    }

    public async Task<RemotePlaylistSummary> CreatePlaylistAsync(string userId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var result = await WeapiAsync(userId, "api/playlist/create", new Dictionary<string, object>
        {
            ["name"] = name.Trim(), ["privacy"] = "0", ["type"] = "NORMAL"
        }, cancellationToken);
        if (!TryReadId(result, "id", out var id) &&
            (!result.TryGetProperty("playlist", out var playlist) || !TryReadId(playlist, "id", out id)))
            throw new ProviderException("Netease did not return the created playlist ID.");
        if (!string.IsNullOrWhiteSpace(description))
            await UpdatePlaylistAsync(userId, id, name.Trim(), description.Trim(), cancellationToken);
        return new RemotePlaylistSummary(id, name.Trim(), 0) { IsEditable = true };
    }

    public async Task UpdatePlaylistAsync(string userId, string playlistId, string name, string? description,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        await RequireOwnedPlaylistAsync(userId, playlistId, cancellationToken);
        await PostFormAsync(userId, "api/playlist/update/name",
            new Dictionary<string, string> { ["id"] = playlistId, ["name"] = name.Trim() },
            cancellationToken, PlaylistEditFailed);
        await PostFormAsync(userId, "api/playlist/desc/update",
            new Dictionary<string, string> { ["id"] = playlistId, ["desc"] = description?.Trim() ?? "" },
            cancellationToken, PlaylistEditFailed);
    }

    public async Task DeletePlaylistAsync(string userId, string playlistId, CancellationToken cancellationToken = default)
    {
        await RequireOwnedPlaylistAsync(userId, playlistId, cancellationToken);
        await WeapiAsync(userId, "api/playlist/remove",
            new Dictionary<string, object> { ["ids"] = "[" + playlistId + "]" }, cancellationToken);
    }

    public Task AddTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default) =>
        ChangeTracksAsync(userId, playlistId, tracks, "add", cancellationToken);

    public Task RemoveTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks,
        CancellationToken cancellationToken = default) =>
        ChangeTracksAsync(userId, playlistId, tracks, "del", cancellationToken);

    private async Task<RemotePlaylistSummary> RequireOwnedPlaylistAsync(string userId, string playlistId,
        CancellationToken cancellationToken, bool membership = false)
    {
        ValidatePlaylistId(playlistId);
        var lists = await GetEditablePlaylistsAsync(userId, cancellationToken);
        return lists.FirstOrDefault(list => list.Id == playlistId && (list.IsEditable || membership && list.IsFavorites))
               ?? throw new ProviderException("This Netease playlist cannot be edited.");
    }

    private async Task ChangeTracksAsync(string userId, string playlistId, IReadOnlyList<Track> tracks, string operation,
        CancellationToken cancellationToken)
    {
        if (tracks.Count == 0) return;
        var list = await RequireOwnedPlaylistAsync(userId, playlistId, cancellationToken, membership: true);
        var ids = tracks.Select(SongIdForWrite).Distinct(StringComparer.Ordinal).ToArray();
        if (list.IsFavorites)
        {
            foreach (var id in ids)
                await PostFormAsync(userId, "api/song/like", new()
                {
                    ["trackId"] = id, ["userid"] = userId, ["like"] = operation == "add" ? "true" : "false"
                }, cancellationToken, PlaylistEditFailed);
            return;
        }
        await PostFormAsync(userId, "api/playlist/manipulate/tracks", new Dictionary<string, string>
        {
            ["op"] = operation,
            ["pid"] = playlistId,
            ["trackIds"] = JsonSerializer.Serialize(ids),
            ["imme"] = "true"
        }, cancellationToken, PlaylistEditFailed);
    }

    private async Task<JsonElement> WeapiAsync(string userId, string path, Dictionary<string, object> payload,
        CancellationToken cancellationToken)
    {
        var account = State;
        var (cookie, current) = await RequiredAuthenticationAsync(cancellationToken);
        if (userId != current || !ReferenceEquals(account, State))
            throw new ProviderException("Netease account changed.");
        var csrf = cookie.Split(';', StringSplitOptions.TrimEntries)
            .FirstOrDefault(value => value.StartsWith("__csrf=", StringComparison.Ordinal))?[7..];
        if (csrf is not null) payload["csrf_token"] = csrf;
        var (parameters, key) = NeteaseWebCrypto.Encrypt(payload);
        using var document = await RequestJsonAsync("weapi/" + path["api/".Length..], cookie, cancellationToken,
            method: HttpMethod.Post, form: new Dictionary<string, string>
            {
                ["params"] = parameters,
                ["encSecKey"] = key
            });
        var code = ReadInt32(document.RootElement, "code");
        if (IsExpiredSession(code)) await GetCookieAsync(cancellationToken, cookie);
        if (code != 200) throw new ProviderException(PlaylistEditFailed);
        return document.RootElement.Clone();
    }

    private static void ValidatePlaylistId(string playlistId)
    {
        if (string.IsNullOrWhiteSpace(playlistId) || !playlistId.All(char.IsAsciiDigit))
            throw new ProviderException("A Netease playlist id must contain only digits.");
    }

    private static string SongIdForWrite(Track track)
    {
        if (track.Id.ProviderId == ProviderId && track.Id.RemoteId.All(char.IsAsciiDigit) &&
            track.Id.RemoteId.Length > 0) return track.Id.RemoteId;
        var value = track.ExternalIdentities
            .Where(identity => identity.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase))
            .Select(identity => identity.GetValue("song-id") ??
                identity.Ids.FirstOrDefault(id => id.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase) &&
                    id.Value.All(char.IsAsciiDigit))?.Value)
            .FirstOrDefault(id => !string.IsNullOrWhiteSpace(id));
        return value is { Length: > 0 } && value.All(char.IsAsciiDigit)
            ? value : throw new ProviderException("Missing Netease song ID for the playlist change.");
    }
}

internal static class NeteaseWebCrypto
{
    private const string PresetKey = "0CoJUm6Qyw8W8jud";
    private const string Iv = "0102030405060708";
    private const string Base62 = "abcdefghijklmnopqrstuvwxyzABCDEFGHIJKLMNOPQRSTUVWXYZ0123456789";
    private const string PublicKey = """
        -----BEGIN PUBLIC KEY-----
        MIGfMA0GCSqGSIb3DQEBAQUAA4GNADCBiQKBgQDgtQn2JZ34ZC28NWYpAUd98iZ37BUrX/aKzmFbt7clFSs6sXqHauqKWqdtLkF2KexO40H1YTX8z2lSgBBOAxLsvaklV8k4cBFK9snQXE9/DDaFt6Rr7iVZMldczhC0JNgTz+SHXT6CBHuX3e9SdB1Ua44oncaTWz7OBGLbCiK45wIDAQAB
        -----END PUBLIC KEY-----
        """;

    internal static (string Parameters, string Key) Encrypt(object payload, string? secret = null)
    {
        secret ??= RandomNumberGenerator.GetString(Base62, 16);
        if (secret.Length != 16) throw new ArgumentException("The Netease secret must contain 16 characters.", nameof(secret));
        var text = JsonSerializer.Serialize(payload);
        var inner = Convert.ToBase64String(Aes(text, PresetKey));
        var outer = Convert.ToBase64String(Aes(inner, secret));
        using var rsa = RSA.Create();
        rsa.ImportFromPem(PublicKey);
        var encrypted = rsa.Encrypt(Encoding.UTF8.GetBytes(new string(secret.Reverse().ToArray())),
            RSAEncryptionPadding.Pkcs1);
        return (outer, Convert.ToHexStringLower(encrypted));
    }

    private static byte[] Aes(string text, string key)
    {
        using var aes = System.Security.Cryptography.Aes.Create();
        aes.Key = Encoding.UTF8.GetBytes(key);
        aes.IV = Encoding.UTF8.GetBytes(Iv);
        aes.Mode = CipherMode.CBC;
        aes.Padding = PaddingMode.PKCS7;
        using var encryptor = aes.CreateEncryptor();
        var bytes = Encoding.UTF8.GetBytes(text);
        return encryptor.TransformFinalBlock(bytes, 0, bytes.Length);
    }
}
