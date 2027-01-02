using System.Globalization;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;
using static LemonNeo.Plugin.Netease.NeteaseApiClient;
using static LemonNeo.Plugin.Netease.NeteaseJson;

namespace LemonNeo.Plugin.Netease;

internal sealed class NeteasePlaybackProvider(NeteaseUserPlugin accounts) : IMusicProvider, IPlaybackProvider
{
    internal const string ProviderId = MusicIdNamespaces.NeteaseMusic + "-playback";

    public string Id => ProviderId;
    public ProviderDescriptor Descriptor { get; } = new(
        "Netease Music Playback Source",
        "Resolves Netease song IDs using the signed-in account.")
    {
        Icon = NeteaseUserPlugin.BrandIcon
    };

    public MusicIdScheme PrimaryIdScheme { get; } = new(MusicIdNamespaces.NeteaseMusic, "song-id");

    public async Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
        CancellationToken cancellationToken = default)
    {
        var account = accounts.State;
        var id = identity.Ids.FirstOrDefault(PrimaryIdScheme.Accepts)?.Value;
        if (id is null || !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var song) ||
            song <= 0 || account is not { IsAuthenticated: true, UserId: not null }) return null;

        try
        {
            return await ResolveAuthorizedAsync(id, quality, async (path, token) =>
            {
                using var response = await accounts.GetAuthenticatedJsonAsync(path, token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(accounts.State, account))
                    throw new ProviderException("Netease account changed.");
                EnsureApiSuccess(response.RootElement);
                return response.RootElement.Clone();
            }, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is ProviderException or HttpRequestException or OperationCanceledException or JsonException)
        {
            return null;
        }
    }

    internal static async Task<HttpPlaybackSource?> ResolveAuthorizedAsync(string id, AudioQuality quality,
        Func<string, CancellationToken, Task<JsonElement>> request, CancellationToken token)
    {
        var bitrate = quality switch
        {
            AudioQuality.Low => 128000,
            AudioQuality.Medium => 192000,
            AudioQuality.High => 320000,
            AudioQuality.Lossless => 999000,
            _ => 1999000
        };

        token.ThrowIfCancellationRequested();
        var root = await request($"api/song/enhance/player/url?ids=%5B{id}%5D&br={bitrate}", token);
        var row = GetItems(root, "data").FirstOrDefault(item => item.ValueKind == JsonValueKind.Object &&
            TryReadId(item, "id", out var resultId) && resultId == id);
        if (row.ValueKind != JsonValueKind.Object || ReadInt32(row, "code") is not (null or 200) ||
            row.TryGetProperty("freeTrialInfo", out var trial) && trial.ValueKind != JsonValueKind.Null ||
            !Uri.TryCreate(ReadString(row, "url"), UriKind.Absolute, out var url) ||
            url.Scheme is not ("https" or "http") || !string.IsNullOrEmpty(url.UserInfo)) return null;

        var kbps = ReadInt32(row, "br") / 1000;
        var level = ReadString(row, "level");
        var actual = level switch
        {
            "hires" => AudioQuality.HiRes,
            "lossless" => AudioQuality.Lossless,
            _ when ReadString(row, "type") == "flac" => AudioQuality.Lossless,
            _ when kbps > 192 => AudioQuality.High,
            _ when kbps > 128 => AudioQuality.Medium,
            _ when kbps > 0 => AudioQuality.Low,
            _ => (AudioQuality?)null
        };
        // Only the account endpoint receives the cookie. Never forward it to a media host.
        return new HttpPlaybackSource
        {
            Uri = url, Quality = actual, BitrateKbps = kbps,
            ExpiresAt = DateTimeOffset.UtcNow.AddSeconds(Math.Clamp(ReadInt32(row, "expi") ?? 300, 1, 3600)),
            Headers = new Dictionary<string, string> { ["Referer"] = Site.AbsoluteUri, ["User-Agent"] = UserAgent }
        };
    }
}
