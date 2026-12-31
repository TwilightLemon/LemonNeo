using System.Runtime.CompilerServices;
using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;
using static LemonNeo.Plugin.QqMusic.QqMusicTrackMapper;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    public event Action? SessionExpired;

    public Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DiscoverySection>>([
            new(DiscoveryKind.Daily), new(DiscoveryKind.Radio), new(DiscoveryKind.Playlists), new(DiscoveryKind.NewSongs),
            new(DiscoveryKind.Charts), new(DiscoveryKind.NewAlbums)
        ]);

    public Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken = default) =>
        WithSessionAsync((session, ct) => Required(_api).GetDiscoveryAsync(section, session, ct), cancellationToken);
}

internal sealed partial class QqMusicApiClient
{
    internal async Task<DiscoveryResult> GetDiscoveryAsync(DiscoverySection section, QqMusicCredentials session,
        CancellationToken ct)
    {
        Task<JsonElement> Request(string module, string method, object param) =>
            CallAsync(module, method, param, ct, session.Cookie, session.UserId);

        const string charts = "musicToplist.ToplistInfoServer";
        var page = section.Page;
        ArgumentOutOfRangeException.ThrowIfLessThan(page, 1);
        JsonElement data;
        switch (section.Kind)
        {
            case DiscoveryKind.Radio:
                data = await Request("music.radioProxy.MbTrackRadioSvr", "get_radio_track",
                    new { id = 99, num = 10, from = 0, scene = 0, song_ids = Array.Empty<int>() });
                return new DiscoveryResult { Tracks = MapTrackArray(data, "tracks") };
            case DiscoveryKind.Daily:
            case DiscoveryKind.Playlists:
                // QQ returns the daily selection as the first grid, not as a separate radio station.
                var grids = page == 1 ? await RecommendedPlaylistsAsync(session, section.Kind, ct)
                    : await LoadGridsAsync(session, ct, page - 1);
                if (section.Kind == DiscoveryKind.Playlists)
                    return new DiscoveryResult { Playlists = grids.Playlists, HasMore = grids.Playlists.Count > 0 };
                if (grids.DailyId is null) return new DiscoveryResult();
                var daily = await GetPlaylistAsync(session, grids.DailyId, ct)
                    ?? throw new ProviderException("QQ Music daily playlist is unavailable.");
                return new DiscoveryResult { Tracks = daily.Tracks };
            case DiscoveryKind.Charts when section.Id is null:
                data = await Request(charts, "GetAll", new { });
                return new DiscoveryResult
                {
                    LocalPageSize = 30,
                    Links = Rows(data, "group").SelectMany(g => Rows(g, "toplist"))
                        .Where(t => ReadInt32(t, "topId") > 0 && ReadString(t, "title") is { Length: > 0 })
                        .Select(t => new DiscoverySection(DiscoveryKind.Charts,
                            $"{ReadInt32(t, "topId")}:{ReadString(t, "period")}", ReadString(t, "title"),
                            ParseHttpsUri(ReadFirstString(t, "frontPicUrl", "headPicUrl"))))
                        .DistinctBy(t => t.Id).ToArray()
                };
            case DiscoveryKind.Charts:
                var parts = section.Id.Split(':', 2);
                if (parts.Length != 2 || !int.TryParse(parts[0], out var topId) || topId <= 0)
                    throw new ArgumentException("Invalid QQ Music chart.", nameof(section));
                data = await Request(charts, "GetDetail", new { topId, offset = (page - 1L) * 100, num = 100, period = parts[1] });
                var tracks = MapTrackArray(data, "songInfoList");
                var count = TryGetObject(data, out var chart, "data") ? ReadInt32(chart, "totalNum") : null;
                return new DiscoveryResult { Tracks = tracks, HasMore = count is { } n ? page * 100L < n : tracks.Count >= 100 };
            case DiscoveryKind.NewSongs:
                data = await Request("newsong.NewSongServer", "get_new_song_info", new { type = 5 });
                return new DiscoveryResult { Tracks = MapTrackArray(data, "songlist"), LocalPageSize = 50 };
            case DiscoveryKind.NewAlbums:
                data = await Request("newalbum.NewAlbumServer", "get_new_album_info", new { area = 1, sin = (page - 1L) * 30, num = 30 });
                var albums = Rows(data, "albums").Select(TryMapAlbum).OfType<Album>().ToArray();
                return new DiscoveryResult { Albums = albums, HasMore = albums.Length > 0 &&
                    (ReadInt32(data, "total") is { } total ? page * 30L < total : albums.Length >= 30) };
            default:
                throw new ArgumentOutOfRangeException(nameof(section));
        }
    }

    // Pair the two home requests within one login. A second request for the same kind
    // always starts a fresh load, even during the pairing window.
    private static readonly TimeSpan PairWindow = TimeSpan.FromSeconds(2);
    private readonly ConditionalWeakTable<QqMusicCredentials, GridRequest> _grids = new();

    private sealed record Recommendations(string? DailyId, IReadOnlyList<RemotePlaylistSummary> Playlists);

    private sealed class GridRequest
    {
        public Task<Recommendations>? Pending;
        public DiscoveryKind Kind;
        public long Started;
    }

    private async Task<Recommendations> RecommendedPlaylistsAsync(QqMusicCredentials session,
        DiscoveryKind kind, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var pair = _grids.GetOrCreateValue(session);
        Task<Recommendations> task;
        lock (pair)
        {
            if (pair.Pending is { IsCanceled: false, IsFaulted: false } pending && pair.Kind != kind &&
                Environment.TickCount64 - pair.Started < PairWindow.TotalMilliseconds)
            {
                pair.Pending = null;
                task = pending;
            }
            else
            {
                pair.Started = Environment.TickCount64;
                pair.Kind = kind;
                task = pair.Pending = LoadGridsAsync(session, ct);
            }
        }
        try { return await task.WaitAsync(ct); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested && task.IsCanceled)
        {
            // A different section owned the cancelled request.
            return await LoadGridsAsync(session, ct);
        }
    }

    private async Task<Recommendations> LoadGridsAsync(QqMusicCredentials session, CancellationToken ct, int page = 0)
    {
        var data = await CallAsync("playlist.HotRecommendServer", "get_new_hot_recommend",
            new { cmd = 0, page, daily_page = 0, size = 1 }, ct, session.Cookie, session.UserId);
        var items = Rows(data, "modules").SelectMany(m => Rows(m, "grids")).Concat(Rows(data, "grids"));
        var seen = new HashSet<long>();
        var playlists = new List<RemotePlaylistSummary>();
        string? dailyId = null;
        foreach (var item in items)
        {
            if (ReadInt64(item, "id") is not { } id || id <= 0 || !seen.Add(id)) continue;
            // A missing display title must not promote an ordinary playlist into the daily slot.
            if (page == 0 && dailyId is null)
            {
                dailyId = id.ToString(System.Globalization.CultureInfo.InvariantCulture);
                continue;
            }
            if (ReadString(item, "title") is { Length: > 0 } title)
                playlists.Add(new RemotePlaylistSummary($"playlist:{id}", title, ReadTrackCount(item))
                    { ArtworkUri = ParseHttpsUri(ReadString(item, "picurl")) });
        }
        return new Recommendations(dailyId, playlists);
    }

    private static IEnumerable<JsonElement> Rows(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && TryGetArray(value, out var array, key)
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object) : [];
}
