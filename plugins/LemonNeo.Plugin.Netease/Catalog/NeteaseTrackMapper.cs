using System.Text.Json;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.Netease.NeteaseJson;

namespace LemonNeo.Plugin.Netease;

internal static class NeteaseTrackMapper
{
    internal static Uri? TryCreateAvatarUri(string? value)
    {
        if (value?.StartsWith("//", StringComparison.Ordinal) == true) value = "https:" + value;
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        return uri.Scheme == "http" && uri.Host.EndsWith(".music.126.net", StringComparison.OrdinalIgnoreCase)
            ? new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri : uri;
    }

    internal static Track? TryMapTrack(JsonElement value)
    {
        if (!TryReadId(value, "id", out var id) || string.IsNullOrWhiteSpace(ReadString(value, "name"))) return null;

        var artists = MapArtists(value);
        AlbumRef? album = null;
        Uri? artwork = null;
        if ((value.TryGetProperty("al", out var albumValue) || value.TryGetProperty("album", out albumValue)) &&
            albumValue.ValueKind == JsonValueKind.Object)
        {
            if (ReadString(albumValue, "name") is { Length: > 0 } title)
                album = new AlbumRef { Title = title, Id = ReadMusicId(albumValue) };

            artwork = TryCreateAvatarUri(ReadString(albumValue, "picUrl"));
        }

        var durationMilliseconds = ReadInt64(value, "dt") ?? ReadInt64(value, "duration");
        return new Track
        {
            Id = new MusicItemId(MusicIdNamespaces.NeteaseMusic, id),
            Title = ReadString(value, "name")!,
            Artists = artists,
            Album = album,
            Duration = durationMilliseconds is > 0
                ? TimeSpan.FromMilliseconds(durationMilliseconds.Value)
                : null,
            ArtworkUri = artwork,
            ExternalIds =
            [
                new ExternalMusicId(MusicIdNamespaces.NeteaseMusic, id, "song-id")
            ]
        };
    }

    internal static MusicItemId? ReadMusicId(JsonElement value) =>
        TryReadId(value, "id", out var id) && id != "0" ? new MusicItemId(MusicIdNamespaces.NeteaseMusic, id) : null;

    internal static IReadOnlyList<ArtistRef> MapArtists(JsonElement value) =>
        GetItems(value, "ar").Concat(GetItems(value, "artists"))
            .Where(artist => artist.ValueKind == JsonValueKind.Object && ReadString(artist, "name") is { Length: > 0 })
            .Select(artist => new ArtistRef { Name = ReadString(artist, "name")!, Id = ReadMusicId(artist) })
            .ToArray();

    internal static Album? TryMapAlbum(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && ReadMusicId(value) is { } id &&
        ReadString(value, "name") is { Length: > 0 } title
            ? new Album { Id = id, Title = title, Artists = MapArtists(value), ArtworkUri = TryCreateAvatarUri(ReadString(value, "picUrl")),
                ReleaseDate = ReadInt64(value, "publishTime") is > 0 and < 253402272000000 and var time
                    ? DateOnly.FromDateTime(DateTimeOffset.FromUnixTimeMilliseconds(time).UtcDateTime.AddHours(8)) : null }
            : null;

    internal static Artist? TryMapArtist(JsonElement value) =>
        value.ValueKind == JsonValueKind.Object && ReadMusicId(value) is { } id &&
        ReadString(value, "name") is { Length: > 0 } name
            ? new Artist { Id = id, Name = name, ArtworkUri = TryCreateAvatarUri(ReadString(value, "picUrl") ?? ReadString(value, "img1v1Url")) }
            : null;
}
