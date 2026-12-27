using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.QqMusic;

public sealed partial class QqMusicUserPlugin
{
    public event Action? SessionExpired;

    public Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DiscoverySection>>([
            new(DiscoveryKind.PersonalMix), new(DiscoveryKind.Playlists), new(DiscoveryKind.NewSongs),
            new(DiscoveryKind.Charts), new(DiscoveryKind.NewAlbums)
        ]);

    public Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken = default) =>
        WithSessionAsync(async (session, ct) =>
        {
            try
            {
                return await Required(_api).GetDiscoveryAsync(section, session, ct);
            }
            catch (QqSessionExpiredException)
            {
                // A specific recommendation endpoint may reject an otherwise valid web login.
                if (await VerifySavedSessionAsync(session, ct))
                    throw new ProviderException("QQ Music recommendations are unavailable for this session.");
                throw;
            }
        }, cancellationToken);
}

internal sealed partial class QqMusicApiClient
{
    internal async Task<DiscoveryResult> GetDiscoveryAsync(DiscoverySection section, QqMusicCredentials session,
        CancellationToken ct)
    {
        Task<JsonElement> Request(string module, string method, object param) =>
            CallAsync(module, method, param, ct, session.Cookie, session.UserId);

        const string charts = "musicToplist.ToplistInfoServer";
        JsonElement data;
        switch (section.Kind)
        {
            case DiscoveryKind.PersonalMix:
                data = await Request("music.radioProxy.MbTrackRadioSvr", "get_radio_track",
                    new { id = 99, num = 10, from = 0, scene = 0, song_ids = Array.Empty<int>() });
                return new DiscoveryResult { Tracks = MapTrackArray(data, "tracks") };
            case DiscoveryKind.Playlists:
                data = await Request("playlist.HotRecommendServer", "get_new_hot_recommend",
                    new { cmd = 0, page = 0, daily_page = 0, size = 1 });
                // Personalized grids (including Daily 30 when available) carry real playlist ids.
                var items = Rows(data, "modules").SelectMany(m => Rows(m, "grids")).Concat(Rows(data, "grids"));
                return new DiscoveryResult
                {
                    Playlists = items.Select(item =>
                        ReadInt64(item, "id") is > 0 and var id && ReadString(item, "title") is { Length: > 0 } title
                            ? new RemotePlaylistSummary($"playlist:{id}", title, ReadTrackCount(item))
                            { ArtworkUri = ParseHttpsUri(ReadString(item, "picurl")) } : null)
                        .OfType<RemotePlaylistSummary>().DistinctBy(p => p.Id).ToArray()
                };
            case DiscoveryKind.Charts when section.Id is null:
                data = await Request(charts, "GetAll", new { });
                return new DiscoveryResult
                {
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
                data = await Request(charts, "GetDetail", new { topId, offset = 0, num = 100, period = parts[1] });
                return new DiscoveryResult { Tracks = MapTrackArray(data, "songInfoList") };
            case DiscoveryKind.NewSongs:
                data = await Request("newsong.NewSongServer", "get_new_song_info", new { type = 5 });
                return new DiscoveryResult { Tracks = MapTrackArray(data, "songlist") };
            case DiscoveryKind.NewAlbums:
                data = await Request("newalbum.NewAlbumServer", "get_new_album_info", new { area = 1, sin = 0, num = 30 });
                return new DiscoveryResult { Albums = Rows(data, "albums").Select(TryMapAlbum).OfType<Album>().ToArray() };
            default:
                throw new ArgumentOutOfRangeException(nameof(section));
        }
    }

    private static IEnumerable<JsonElement> Rows(JsonElement value, string key) =>
        value.ValueKind == JsonValueKind.Object && TryGetArray(value, out var array, key)
            ? array.EnumerateArray().Where(item => item.ValueKind == JsonValueKind.Object) : [];
}
