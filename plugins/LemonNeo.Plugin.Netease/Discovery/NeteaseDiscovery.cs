using System.Text.Json;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.Netease.NeteaseApiClient;
using static LemonNeo.Plugin.Netease.NeteaseJson;
using static LemonNeo.Plugin.Netease.NeteaseTrackMapper;

namespace LemonNeo.Plugin.Netease;

public sealed partial class NeteaseUserPlugin
{
    public event Action? SessionExpired;

    public Task<IReadOnlyList<DiscoverySection>> GetSectionsAsync(CancellationToken cancellationToken = default) =>
        Task.FromResult<IReadOnlyList<DiscoverySection>>([
            new(DiscoveryKind.Daily), new(DiscoveryKind.Radio), new(DiscoveryKind.Playlists),
            new(DiscoveryKind.Charts), new(DiscoveryKind.NewSongs), new(DiscoveryKind.NewAlbums)
        ]);

    public async Task<DiscoveryResult> GetSectionAsync(DiscoverySection section, CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(section.Page, 1);
        var path = section.Kind switch
        {
            DiscoveryKind.Daily => "api/v3/discovery/recommend/songs",
            DiscoveryKind.Radio => $"api/radio/get?limit=10&timestamp={DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}",
            DiscoveryKind.Playlists => "api/v1/discovery/recommend/resource",
            DiscoveryKind.Charts => "api/toplist",
            DiscoveryKind.NewSongs => "api/v1/discovery/new/songs?areaId=0&limit=50",
            DiscoveryKind.NewAlbums => $"api/album/new?area=ALL&limit=30&offset={(section.Page - 1L) * 30}&total=true",
            _ => throw new ArgumentOutOfRangeException(nameof(section))
        };
        using var document = await GetAuthenticatedJsonAsync(path, cancellationToken);
        var root = document.RootElement;
        EnsureApiSuccess(root);
        var result = MapDiscovery(section.Kind, root);
        if (section.Kind != DiscoveryKind.NewAlbums) return result;
        return result with { HasMore = result.Albums.Count > 0 && (ReadInt32(root, "total") is { } total
            ? section.Page * 30L < total : result.Albums.Count == 30) };
    }

    internal static DiscoveryResult MapDiscovery(DiscoveryKind kind, JsonElement root)
    {
        if (kind == DiscoveryKind.NewAlbums)
            return new DiscoveryResult { Albums = GetItems(root, "albums").Select(TryMapAlbum).OfType<Album>().ToArray() };
        if (kind is DiscoveryKind.Playlists or DiscoveryKind.Charts)
        {
            // Netease charts are normal playlists and can be opened by the existing playlist reader.
            var rows = GetItems(root, kind == DiscoveryKind.Charts ? "list" : "recommend");
            return new DiscoveryResult
            {
                LocalPageSize = 30,
                Playlists = rows.Where(r => r.ValueKind == JsonValueKind.Object)
                    .Select(r => ReadMusicId(r) is { } id && ReadString(r, "name") is { Length: > 0 } name
                        ? new RemotePlaylistSummary(id.RemoteId, name, ReadInt32(r, "trackCount"))
                        {
                            ArtworkUri = TryCreateAvatarUri(ReadString(r, "picUrl") ?? ReadString(r, "coverImgUrl"))
                        } : null)
                    .OfType<RemotePlaylistSummary>().ToArray()
            };
        }
        var songs = kind == DiscoveryKind.Daily && root.TryGetProperty("data", out var data)
            ? GetItems(data, "dailySongs") : GetItems(root, "data");
        return new DiscoveryResult
        {
            LocalPageSize = kind == DiscoveryKind.NewSongs ? 50 : null,
            Tracks = songs.Where(s => s.ValueKind == JsonValueKind.Object).Select(TryMapTrack).OfType<Track>().ToArray()
        };
    }
}
