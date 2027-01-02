using System.Text.Json;
using LemonNeo.Core.Music;
using static LemonNeo.Plugin.QqMusic.QqMusicJson;

namespace LemonNeo.Plugin.QqMusic;

internal static class QqMusicTrackMapper
{
    internal static MusicIdScheme? TrackIdScheme(string value) =>
        value is { Length: > 0 and <= 128 } && value.All(char.IsAsciiLetterOrDigit)
            ? new(MusicIdNamespaces.QQMusic, value.All(char.IsAsciiDigit) ? "song-id" : "song-mid")
            : null;

    internal static bool IsCompleteTrackArray(JsonElement parent, string property, int mappedCount) =>
        TryGetArray(parent, out var values, property) && values.GetArrayLength() == mappedCount &&
        (ReadTrackCount(parent) ?? ReadInt32(parent, "total")) is { } total && total == mappedCount;

    internal static IReadOnlyList<Track> MapTrackArray(JsonElement parent, string property)
    {
        if (!TryGetArray(parent, out var values, property)) return [];

        var result = new List<Track>();
        foreach (var value in values.EnumerateArray())
            if (TryMapTrack(value) is { } track)
                result.Add(track);

        return result;
    }

    internal static Track? TryMapTrack(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object) return null;
        var songMid = ReadFirstString(value, "songmid", "mid");
        var songId = ReadFirstString(value, "songid", "id");
        var remoteId = !string.IsNullOrWhiteSpace(songMid) ? songMid : songId;
        var title = ReadFirstString(value, "songname", "name", "title");
        if (string.IsNullOrWhiteSpace(remoteId) || string.IsNullOrWhiteSpace(title)) return null;

        var artists = new List<ArtistRef>();
        if (TryGetArray(value, out var singerValues, "singer"))
            foreach (var singer in singerValues.EnumerateArray())
            {
                if (ReadString(singer, "name") is not { Length: > 0 } name) continue;

                var singerMid = ReadString(singer, "mid");
                artists.Add(new ArtistRef
                {
                    Name = name,
                    Id = string.IsNullOrWhiteSpace(singerMid)
                        ? null
                        : new MusicItemId(MusicIdNamespaces.QQMusic, singerMid)
                });
            }

        var albumMid = ReadFirstString(value, "albummid");
        var albumName = ReadFirstString(value, "albumname");
        if (TryGetObject(value, out var albumValue, "album"))
        {
            albumMid ??= ReadString(albumValue, "mid");
            albumName ??= ReadString(albumValue, "name");
        }

        var externalIds = new List<ExternalMusicId>();
        if (!string.IsNullOrWhiteSpace(songId))
            externalIds.Add(new ExternalMusicId(
                MusicIdNamespaces.QQMusic,
                songId,
                "song-id"));

        if (!string.IsNullOrWhiteSpace(songMid))
            externalIds.Add(new ExternalMusicId(
                MusicIdNamespaces.QQMusic,
                songMid,
                "song-mid"));

        var durationSeconds = ReadInt64(value, "interval");
        return new Track
        {
            Id = new MusicItemId(MusicIdNamespaces.QQMusic, remoteId),
            Title = title,
            Artists = artists,
            Album = string.IsNullOrWhiteSpace(albumName)
                ? null
                : new AlbumRef
                {
                    Title = albumName,
                    Id = string.IsNullOrWhiteSpace(albumMid)
                        ? null
                        : new MusicItemId(MusicIdNamespaces.QQMusic, albumMid)
                },
            Duration = durationSeconds is > 0 ? TimeSpan.FromSeconds(durationSeconds.Value) : null,
            ArtworkUri = string.IsNullOrWhiteSpace(albumMid)
                ? null
                : GetAlbumArtworkUri(albumMid),
            ExternalIds = externalIds
        };
    }

    internal static Uri GetAlbumArtworkUri(string albumMid) =>
        new($"https://y.gtimg.cn/music/photo_new/T002R500x500M000{Uri.EscapeDataString(albumMid)}.jpg");

    internal static Uri? ParseHttpsUri(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;

        var normalized = value.StartsWith("//", StringComparison.Ordinal)
            ? $"https:{value}"
            : value.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                ? $"https://{value["http://".Length..]}"
                : value;
        return Uri.TryCreate(normalized, UriKind.Absolute, out var uri) ? uri : null;
    }

    internal static Album? TryMapAlbum(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            ReadFirstString(value, "albumMID", "albumMid", "albummid", "mid") is not { } id || !IsValidMid(id) ||
            ReadFirstString(value, "albumName", "albumname", "album_name", "name", "title") is not { } name) return null;
        return new Album
        {
            Id = new MusicItemId(MusicIdNamespaces.QQMusic, id),
            Title = name,
            ReleaseDate = DateOnly.TryParseExact(ReadString(value, "publishDate"), "yyyy-MM-dd",
                System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.None, out var date)
                ? date : null,
            Artists = ReadArtists(value),
            ArtworkUri = ParseHttpsUri(ReadFirstString(value, "albumPic", "albumpic", "pic")) ??
                         GetAlbumArtworkUri(id)
        };
    }

    internal static Artist? TryMapArtist(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Object ||
            ReadFirstString(value, "singerMID", "singerMid", "singer_mid", "singermid", "mid") is not { } id ||
            !IsValidMid(id) || ReadFirstString(value, "singerName", "singer_name", "singername", "name", "title") is not { } name)
            return null;
        return new Artist
        {
            Id = new MusicItemId(MusicIdNamespaces.QQMusic, id),
            Name = name,
            ArtworkUri = ParseHttpsUri(ReadFirstString(value, "singerPic", "singer_pic", "singerpic", "pic")) ??
                         SingerArtwork(id)
        };
    }

    internal static IReadOnlyList<ArtistRef> ReadArtists(JsonElement value)
    {
        if (TryGetArray(value, out var singers, "singer") || TryGetArray(value, out singers, "singer_list") ||
            TryGetArray(value, out singers, "singers"))
            return singers.EnumerateArray().Select(TryMapArtist).OfType<Artist>()
                .Select(artist => new ArtistRef { Id = artist.Id, Name = artist.Name }).ToArray();
        return ReadFirstString(value, "singerName", "singername", "singer_name") is { } name
            ? [new ArtistRef { Name = name }] : [];
    }

    internal static bool IsValidMid(string value) => value.Length is > 0 and <= 128 && value.All(char.IsAsciiLetterOrDigit);

    internal static Uri SingerArtwork(string mid) => new($"https://y.gtimg.cn/music/photo_new/T001R500x500M000{mid}.jpg");
}
