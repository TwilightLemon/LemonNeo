using System.Globalization;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin : IListeningHistoryProvider
{
    public string PlaybackProviderId => QqMusicPlaybackProvider.ProviderId;

    private Task<T> WithFeedbackSessionAsync<T>(string userId, Func<QqMusicCredentials, CancellationToken, Task<T>> send,
        CancellationToken cancellationToken)
    {
        var account = State;
        return WithSessionAsync(async (session, ct) =>
        {
            if (session.UserId != userId || !account.IsAuthenticated || !ReferenceEquals(State, account))
                throw new ProviderException("QQ Music account changed.");
            return await send(session, ct);
        }, cancellationToken);
    }

    public Task ReportListeningAsync(string userId, ListeningRecord record, CancellationToken cancellationToken) =>
        WithFeedbackSessionAsync(userId, async (session, ct) =>
        {
            await Required(_api).SendListeningAsync(session, record, ct);
            return true;
        }, cancellationToken);

    internal static (string Key, int Type) FeedbackLogin(QqMusicCredentials session)
    {
        var cookies = ReadCookies(session.Cookie);
        return (cookies["qm_keyst"], cookies["tmeLoginType"] == "1" ? 1 : 2);
    }
}

internal sealed partial class QqMusicApiClient
{
    private async Task<long> ResolveSongIdAsync(QqMusicCredentials session, ExternalMusicIdentity identity, CancellationToken ct)
    {
        if (!identity.Namespace.Equals(ProviderId, StringComparison.OrdinalIgnoreCase)) throw new ProviderException("Not a QQ Music recording.");
        var value = identity.GetValue("song-id");
        if (value is null && identity.GetValue("song-mid") is { } mid)
        {
            var resolved = await GetTrackAsync(session, new ExternalMusicId(ProviderId, mid, "song-mid"), ct);
            value = resolved?.ExternalIdentities.FirstOrDefault(i => i.GetValue("song-mid") == mid)?.GetValue("song-id");
        }
        return long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var songId) && songId > 0
            ? songId : throw new ProviderException("Missing QQ Music song ID.");
    }

    internal async Task SendListeningAsync(QqMusicCredentials session, ListeningRecord record, CancellationToken ct)
    {
        var (key, type) = QqMusicUserPlugin.FeedbackLogin(session);
        var songId = await ResolveSongIdAsync(session, record.Recording, ct);
        var seconds = (long)record.Played.TotalSeconds;
        if (seconds is < 1 or > 86400) throw new ProviderException("Invalid listening duration.");
        var now = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        // The reporting gateway checks the timestamp, elapsed seconds and listener ID together.
        var input = FormattableString.Invariant($"{now}{seconds}{session.UserId}gk2$Lh-&l4#!4iow");
        var item = new XElement("item", new XAttribute("cmd", 1), new XAttribute("optime", now),
            new XAttribute("QQ", session.UserId), new XAttribute("songid", songId),
            new XAttribute("songtype", 0), new XAttribute("playtype", 5), new XAttribute("from", "8,"),
            new XAttribute("time", seconds), new XAttribute("play_duration_mi", (long)record.Played.TotalMilliseconds),
            new XAttribute("timekey", Convert.ToHexString(MD5.HashData(Encoding.UTF8.GetBytes(input)))),
            new XAttribute("audiotime", (long)(record.Duration?.TotalMilliseconds ?? 0)));
        var xml = new XElement("root", new XElement("ct", 11), new XElement("cv", 14090008),
            new XElement("tmeAppID", "qqmusic"), new XElement("tmeLoginType", type),
            new XElement("qq", session.UserId), new XElement("authst", key), new XElement("cid", 228), item);
        using var buffer = new MemoryStream();
        using (var gzip = new GZipStream(buffer, CompressionLevel.Fastest, true))
            gzip.Write(Encoding.UTF8.GetBytes(xml.ToString(SaveOptions.DisableFormatting)));

        using var request = new HttpRequestMessage(HttpMethod.Post, "https://stat6.y.qq.com/android/fcgi-bin/imusic_tj");
        request.Content = new ByteArrayContent(buffer.ToArray());
        request.Content.Headers.ContentEncoding.Add("gzip");
        request.Headers.TryAddWithoutValidation("Cookie", $"uin={session.UserId}; qm_keyst={key}");
        using var response = await httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
        response.EnsureSuccessStatusCode();
        await response.Content.LoadIntoBufferAsync(65536, ct);
        var bytes = await response.Content.ReadAsByteArrayAsync(ct);
        using var stream = new MemoryStream(bytes);
        if (bytes.Length > 5 && bytes.AsSpan(0, 5).IndexOfAnyExcept((byte)0) == -1)
        {
            stream.Position = 5;
            using var zipped = new ZLibStream(stream, CompressionMode.Decompress);
            var decoded = new byte[65537];
            var length = await zipped.ReadAtLeastAsync(decoded, decoded.Length, false, ct);
            if (length == decoded.Length) throw new ProviderException("Oversized QQ Music reply.");
            using var json = JsonDocument.Parse(decoded.AsMemory(0, length));
            EnsureReportAccepted(json.RootElement);
            return;
        }
        using var result = await ReadRpcJsonAsync(stream, ct);
        EnsureReportAccepted(result.RootElement);
    }

    private static void EnsureReportAccepted(JsonElement response)
    {
        if (ReadInt32(response, "code") != 0) throw new ProviderException("QQ Music rejected listening history.");
    }
}
