using System.Globalization;
using System.Text.Json;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    public MusicIdScheme PrimaryIdScheme { get; } = new(MusicIdNamespaces.NeteaseMusic, "song-id");
    public string? SignedOutAccountId => State.IsAuthenticated ? null : ProviderId;
    public bool ManagesAccountAccess => State.IsAuthenticated;

    public async Task<PlaybackSource?> ResolvePlaybackAsync(ExternalMusicIdentity identity, AudioQuality quality,
        CancellationToken cancellationToken = default)
    {
        var account = State;
        var id = identity.Ids.FirstOrDefault(PrimaryIdScheme.Accepts)?.Value;
        if (id is null || !long.TryParse(id, NumberStyles.None, CultureInfo.InvariantCulture, out var song) ||
            song <= 0 || account is not { IsAuthenticated: true, UserId: not null }) return null;

        try
        {
            return await ResolveAuthorizedAsync(id, quality, async (path, token) =>
            {
                using var response = await GetAuthenticatedJsonAsync(path, token);
                token.ThrowIfCancellationRequested();
                if (!ReferenceEquals(State, account))
                    throw new ProviderException("Netease account changed.");
                EnsureApiSuccess(response.RootElement);
                return response.RootElement.Clone();
            }, cancellationToken);
        }
        catch (Exception error) when (!cancellationToken.IsCancellationRequested &&
            error is ProviderException or HttpRequestException or OperationCanceledException or JsonException)
        {
            throw new PlaybackSourceUnavailableException("Netease playback service is unavailable.", error)
                { Issue = PlaybackIssue.SourceError };
        }
    }

    internal static async Task<HttpPlaybackSource> ResolveAuthorizedAsync(string id, AudioQuality quality,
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

        while (true)
        {
            token.ThrowIfCancellationRequested();
            var root = await request($"api/song/enhance/player/url?ids=%5B{id}%5D&br={bitrate}", token);
            var row = GetItems(root, "data").FirstOrDefault(item => item.ValueKind == JsonValueKind.Object &&
                TryReadId(item, "id", out var resultId) && resultId == id);
            if (row.ValueKind != JsonValueKind.Object)
                throw new PlaybackSourceUnavailableException("Netease returned no matching recording.")
                    { Issue = PlaybackIssue.SourceError };

            var preview = row.TryGetProperty("freeTrialInfo", out var trial) && trial.ValueKind != JsonValueKind.Null;
            var code = ReadInt32(row, "code");
            if (code is 401 or 408 or 429 or >= 500 and < 600)
                throw new PlaybackSourceUnavailableException($"Netease playback service returned code {code}.")
                    { Issue = PlaybackIssue.SourceError };

            if (!preview && code is null or 200 &&
                Uri.TryCreate(ReadString(row, "url"), UriKind.Absolute, out var url) &&
                url.Scheme is "https" or "http" && string.IsNullOrEmpty(url.UserInfo))
            {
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

            // A restricted high tier need not imply the standard stream is restricted.
            if (bitrate > 128000 && code != 404)
            {
                bitrate = 128000;
                continue;
            }
            var issue = ReadInt32(row, "fee") switch
            {
                _ when code == 404 => PlaybackIssue.Unavailable,
                1 => PlaybackIssue.Membership,
                4 => PlaybackIssue.Purchase,
                _ when preview => PlaybackIssue.PreviewOnly,
                _ => PlaybackIssue.Unavailable
            };
            throw new PlaybackSourceUnavailableException($"Netease playback unavailable ({issue}).") { Issue = issue };
        }
    }
}
