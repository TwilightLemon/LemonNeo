using System.Globalization;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

public sealed partial class KugouUserPlugin
{
    public event Action? SessionExpired;

    public Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DiscoverySection>>([
            new(DiscoveryKind.Radio), new(DiscoveryKind.Daily), new(DiscoveryKind.Charts),
            new(DiscoveryKind.Playlists), new(DiscoveryKind.NewSongs), new(DiscoveryKind.NewAlbums)
        ]);

    public Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken = default) =>
        WithSessionAsync((session, ct) => ReadSectionAsync(section, session, ct), cancellationToken);

    private Task<JsonElement> RequestRadioAsync(KugouSessionState session, CancellationToken ct, string? dismissedId = null)
    {
        var time = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
        var userId = long.Parse(session.UserId, CultureInfo.InvariantCulture);
        var body = new Dictionary<string, object>
        {
            ["appid"] = KugouRequestSigner.AppId, ["clientver"] = KugouRequestSigner.ClientVersion,
            ["mid"] = Api.Mid, ["clienttime"] = time, ["key"] = KugouRequestSigner.MetadataKey(time),
            ["userid"] = userId, ["kguid"] = userId, ["token"] = session.Token, ["platform"] = "ios",
            ["action"] = dismissedId is null ? "play" : "garbage", ["mode"] = "normal",
            ["area_code"] = 1, ["m_type"] = 1, ["remain_songcnt"] = 0, ["recommend_source_locked"] = 0,
            ["song_pool_id"] = 0, ["callerid"] = 0, ["is_overplay"] = 0
        };
        if (dismissedId is not null)
        {
            if (KugouTrackMapper.ValidHash(dismissedId)) body["hash"] = dismissedId.ToLowerInvariant();
            else if (KugouTrackMapper.ValidId(dismissedId)) body["songid"] = dismissedId;
            else throw new ProviderException("Invalid Kugou radio song ID.");
        }
        return Api.RequestAsync("v2/personal_recommend", ct, "persnfm.service.kugou.com", body: body, session: session);
    }

    private async Task<DiscoveryResult> ReadSectionAsync(DiscoverySection section, KugouSessionState session, CancellationToken ct)
    {
        var page = section.Page;
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        var userId = long.Parse(session.UserId, CultureInfo.InvariantCulture);
        var now = DateTimeOffset.UtcNow;
        JsonElement root;
        JsonElement songs;
        switch (section.Kind)
        {
            case DiscoveryKind.Daily:
                root = await Api.RequestAsync("everyday_song_recommend", ct, "everydayrec.service.kugou.com",
                    body: new { platform = "android", userid = session.UserId }, session: session);
                songs = root.Field("data").Field("song_list");
                break;
            case DiscoveryKind.Radio:
                root = await RequestRadioAsync(session, ct);
                songs = root.Field("data").Field("song_list");
                break;
            case DiscoveryKind.Charts when section.Id is null:
                root = await Api.RequestAsync("ocean/v6/rank/list", ct,
                    query: new() { ["plat"] = "2", ["withsong"] = "1", ["parentid"] = "0" });
                return new DiscoveryResult
                {
                    LocalPageSize = 30,
                    Links = root.Field("data").Field("info").Items()
                        .Where(r => r.Number("rankid") > 0 && r.Text("rankname") is not null)
                        .Select(r => new DiscoverySection(DiscoveryKind.Charts, r.Text("rankid"), r.Text("rankname"),
                            KugouTrackMapper.Artwork(r.Text("imgurl", "banner7url", "imgurl_2")))).ToArray()
                };
            case DiscoveryKind.Charts when int.TryParse(section.Id, out var rank) && rank > 0:
                root = await Api.RequestAsync("openapi/kmr/v2/rank/audio", ct, body: new
                {
                    show_portrait_mv = 1, show_type_total = 1, filter_original_remarks = 1, area_code = 1,
                    pagesize = 100, rank_cid = 0, type = 1, page, rank_id = rank
                }, tid: "369");
                songs = root.Field("data").Field("songlist");
                break;
            case DiscoveryKind.Playlists:
                var seconds = now.ToUnixTimeSeconds();
                root = await Api.RequestAsync("v2/special_recommend", ct, "specialrec.service.kugou.com", body: new
                {
                    appid = KugouRequestSigner.AppId, clientver = KugouRequestSigner.ClientVersion,
                    mid = Api.Mid, platform = "android", clienttime = seconds.ToString(CultureInfo.InvariantCulture),
                    userid = userId, module_id = 1, page, pagesize = 30, key = KugouRequestSigner.MetadataKey(seconds),
                    special_recommend = new
                    {
                        withtag = 1, withsong = 1, sort = 1, ugc = 1, is_selected = 0,
                        withrecommend = 1, area_code = 1, categoryid = 0
                    },
                    req_multi = 1, retrun_min = 5, return_special_falg = 1
                }, session: session);
                var specials = root.Field("data").Field("special_list");
                return new DiscoveryResult
                {
                    HasMore = specials.ValueKind == JsonValueKind.Array && specials.GetArrayLength() >= 30,
                    Playlists = specials.Items().Select(PublicSummary)
                        .OfType<RemotePlaylistSummary>().DistinctBy(p => p.Id).ToArray()
                };
            case DiscoveryKind.NewSongs:
                root = await Api.RequestAsync("musicadservice/container/v1/newsong_publish", ct, body: new
                {
                    show_video = 1, filter_original_remarks = 1, user_id = userId, page,
                    pagesize = 50, rank_id = 0, area_code = "1"
                });
                songs = root.Field("data");
                break;
            case DiscoveryKind.NewAlbums:
                root = await Api.RequestAsync("musicadservice/v1/mobile_newalbum_sp", ct,
                    body: new { apiver = 5, token = "", page, pagesize = 10, withpriv = 1 });
                var regions = new[] { "chn", "eur", "jpn", "kor" }.Select(region => root.Field("data").Field(region)).ToArray();
                return new DiscoveryResult
                {
                    HasMore = regions.Any(r => r.ValueKind == JsonValueKind.Array && r.GetArrayLength() >= 10),
                    Albums = regions.SelectMany(region => region.Items())
                        .Select(KugouTrackMapper.Album).OfType<Album>().DistinctBy(a => a.Id).ToArray()
                };
            default:
                throw new ArgumentOutOfRangeException(nameof(section));
        }
        if (songs.ValueKind != JsonValueKind.Array) throw new ProviderException("Missing Kugou discovery tracks.");
        var rows = songs.Items().ToArray();
        return new DiscoveryResult
        {
            HasMore = section.Kind switch
            {
                DiscoveryKind.Charts => root.Field("data").Number("total") is { } total ? page * 100L < total : rows.Length >= 100,
                DiscoveryKind.NewSongs => rows.Length >= 50,
                _ => false
            },
            Tracks = ValidateResults(rows, await MapTracksAsync(rows, ct, enrichArtwork: true))
        };
    }
}
