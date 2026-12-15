using System.Text.Json;
using LemonNeo.Abstractions.Playback;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Core.Playback;

namespace LemonNeo.Plugin.Kugou;

internal sealed class KugouPlaybackProvider(HttpClient http, KugouApiClient api, KugouUserPlugin plugin)
    : IMusicProvider, IPlaybackProvider
{
    private const string AuthorizationRouter = "trackercdngz.kugou.com";

    public string Id => "kugou-playback";
    public ProviderDescriptor Descriptor { get; } =
        new("Kugou Music Playback Source", "Resolves authorized audio for a Kugou Music recording.");

    public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes { get; } = [KugouRecording.AudioHash];

    public IReadOnlyList<AudioQuality> SelectableQualities { get; } =
        [AudioQuality.Automatic, AudioQuality.HiRes, AudioQuality.Lossless, AudioQuality.High, AudioQuality.Low];

    public Task<PlaybackSource?> ResolvePlaybackAsync(MusicItemId trackId, PlaybackRequest request,
        CancellationToken cancellationToken = default) =>
        ResolveTrackPlaybackAsync(trackId, null, request, cancellationToken);

    public async Task<PlaybackSource?> ResolveTrackPlaybackAsync(MusicItemId trackId, Track? track, PlaybackRequest request,
        CancellationToken cancellationToken = default)
    {
        if (!Id.Equals(trackId.ProviderId, StringComparison.OrdinalIgnoreCase) ||
            !KugouTrackMapper.ValidHash(trackId.RemoteId)) return null;
        var quality = request.Quality switch
        {
            AudioQuality.Low => "128",
            AudioQuality.High => "320",
            AudioQuality.Lossless => "flac",
            AudioQuality.HiRes or AudioQuality.Automatic => "high",
            _ => null
        };
        if (quality is null || !plugin.State.IsAuthenticated) return null;

        var hash = trackId.RemoteId.ToLowerInvariant();
        var recording = KugouRecording.FromTrack(hash, track);
        return await plugin.WithSessionAsync((session, ct) => ResolveAsync(recording, quality, session, ct),
            cancellationToken);
    }

    private async Task<HttpPlaybackSource?> ResolveAsync(KugouRecording recording, string quality, KugouSession session,
        CancellationToken token)
    {
        recording = await recording.ResolveSongIdAsync(api, session, quality, token);
        var hash = recording.Hash;
        var verification = await api.RequestAsync("v1/user_verify", token, AuthorizationRouter,
            new() { ["module_id"] = "51" }, session: session);
        if (verification.Field("data").Text("auth") is not { } grant) return null;

        var authorization = await api.RequestAsync("v1/authorization", token, AuthorizationRouter, new()
        {
            ["authorization"] = grant, ["hash"] = hash, ["clientver"] = "11561",
            ["album_audio_id"] = recording.SongId, ["module_id"] = "51"
        }, session: session);
        var data = authorization.Field("data");
        if (data.Text("auth") is not { } auth || data.Text("open_time") is not { } openTime) return null;

        var root = await api.RequestAsync("tracker/v5/url", token, session: session, query: new()
        {
            ["hash"] = hash, ["quality"] = quality, ["open_time"] = openTime, ["auth"] = auth,
            ["key"] = KugouRequestSigner.PlaybackKey(hash, api.Mid, session.UserId),
            ["album_audio_id"] = recording.SongId, ["album_id"] = recording.AlbumId,
            ["area_code"] = "1", ["module"] = "",
            ["ssa_flag"] = "is_fromtrack", ["version"] = "11430", ["need_m"] = "0", ["need_ogg"] = "1",
            ["page_id"] = "967177915", ["ppage_id"] = "356753938,823673182,967485191",
            ["pid"] = "411", ["pidversion"] = "3001", ["ptype"] = "0", ["mtype"] = "0",
            ["clientver"] = "11561", ["behavior"] = "play", ["module_id"] = "51", ["cmd"] = "26",
            ["cdnBackup"] = "1", ["IsFreePart"] = "0"
        });
        return await ReadSourceAsync(http, root, token);
    }

    internal static async Task<HttpPlaybackSource?> ReadSourceAsync(HttpClient http, JsonElement root,
        CancellationToken token)
    {
        var data = root.Field("data") is { ValueKind: JsonValueKind.Object } nested ? nested : root;
        if (data.Number("status") == 0 || IsPreview(data) || IsPreview(root)) return null;
        var urls = data.Field("url");
        var url = urls.ValueKind == JsonValueKind.Array ? urls.Items().FirstOrDefault().ToString() : data.Text("url");
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("https" or "http") ||
            uri.UserInfo.Length > 0 || uri.IsLoopback || uri.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase))
            return null;

        var format = data.Text("extName", "extname", "ext_name", "format")?.ToLowerInvariant() ??
                     Path.GetExtension(uri.AbsolutePath).TrimStart('.').ToLowerInvariant();
        if (format is not ("mp3" or "ogg" or "flac" or "m4a" or "aac")) return null;
        var bitrate = data.Number("bitRate", "bitrate");
        if (bitrate <= 0) bitrate = null;
        if (bitrate > 10000) bitrate /= 1000;
        var now = DateTimeOffset.UtcNow;
        var lifetime = data.Number("ttl", "expire") ?? 300;
        var expiresAt = lifetime >= 1_000_000_000
            ? DateTimeOffset.FromUnixTimeSeconds(lifetime)
            : now.AddSeconds(lifetime);
        if (expiresAt <= now) return null;
        var source = new HttpPlaybackSource
        {
            Uri = uri,
            BitrateKbps = bitrate,
            ExpiresAt = expiresAt,
            Headers = new Dictionary<string, string> { ["Referer"] = "https://www.kugou.com/" }
        };
        var actual = format == "flac"
            ? await PlaybackSourceProbe.ReadFlacQualityAsync(http, source, token)
            : AudioQualities.Classify(new AudioStreamInfo(IsLossless: false, BitrateKbps: bitrate));
        return source with { Quality = actual };
    }

    private static bool IsPreview(JsonElement value)
    {
        if (value.Text("type") is "trial" or "clip" or "preview") return true;
        foreach (var field in new[] { "is_free_part", "isFreePart", "is_trial", "is_try", "is_clip", "start_byte", "end_byte" })
            if (value.Field(field).ValueKind == JsonValueKind.True || value.Number(field) > 0) return true;
        return false;
    }
}
