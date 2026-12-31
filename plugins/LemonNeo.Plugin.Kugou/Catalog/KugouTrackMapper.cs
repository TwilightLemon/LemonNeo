using System.Globalization;
using System.Text.Json;
using LemonNeo.Core.Music;

namespace LemonNeo.Plugin.Kugou;

internal static class KugouTrackMapper
{
    private const string ProviderId = MusicIdNamespaces.KugouMusic;

    public static bool ValidId(string? value) =>
        long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var number) && number > 0;

    public static bool ValidHash(string? value) => value is { Length: 32 } && value.All(char.IsAsciiHexDigit);

    private static MusicItemId? Id(string? value) => ValidId(value) ? new MusicItemId(ProviderId, value!) : null;

    public static Uri? Artwork(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        if (value.StartsWith("//", StringComparison.Ordinal)) value = "https:" + value;
        value = value.Replace("{size}", "400", StringComparison.OrdinalIgnoreCase);
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return null;
        return uri.Scheme == "http" ? new UriBuilder(uri) { Scheme = "https", Port = -1 }.Uri : uri;
    }

    public static string? SongId(JsonElement item)
    {
        var id = item.Text("album_audio_id", "MixSongID", "mixsongid", "mixsong_id") ?? item.Field("base").Text("album_audio_id");
        return ValidId(id) ? id : null;
    }

    public static string? Hash(JsonElement item)
    {
        var hash = item.Text("FileHash", "hash", "filehash") ?? item.Field("audio_info").Text("hash_128", "hash");
        return ValidHash(hash) ? hash!.ToLowerInvariant() : null;
    }

    public static Track? Track(JsonElement item)
    {
        var info = item.Field("base");
        var audio = item.Field("audio_info");
        var album = item.Field("album_info", "albuminfo");
        var songId = SongId(item);
        var hash = Hash(item);
        if ((songId ?? hash) is not { } remoteId) return null;
        var title = item.Text("SongName", "songname", "song_name") ?? info.Text("songname", "audio_name");
        // Artist pages use audio_name as the literal title, including any " - " in it.
        if (item.Field("authors").ValueKind == JsonValueKind.Array) title ??= item.Text("audio_name");
        string? singer = null;
        if (title is null)
        {
            var filename = item.Text("filename", "FileName", "name", "audio_name", "ori_audio_name")
                           ?? audio.Text("songname", "filename", "name");
            if (filename is null) return null;
            var parts = filename.Split(" - ", 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2) singer = parts[0];
            title = parts[^1];
            if (Path.GetExtension(title).ToLowerInvariant() is ".mp3" or ".flac" or ".ogg" or ".m4a")
                title = title[..title.LastIndexOf('.')];
        }
        if (string.IsNullOrWhiteSpace(title)) return null;
        var albumTitle = item.Text("AlbumName", "album_name", "albumname") ?? info.Text("album_name")
                         ?? album.Text("album_name", "albumname", "name");
        var albumId = item.Text("AlbumID", "AlbumId", "albumid", "album_id") ?? info.Text("album_id") ?? album.Text("album_id");
        var ids = new List<ExternalMusicId>();
        if (songId is not null) ids.Add(new ExternalMusicId(ProviderId, songId, "song-id"));
        if (hash is not null) ids.Add(new ExternalMusicId(ProviderId, hash, "audio-hash"));

        // Search returns seconds, while cloud lists and catalogue audio_info report milliseconds.
        var seconds = item.Number("Duration", "time_length");
        var milliseconds = item.Number("timelen", "timelength", "duration") ??
                           audio.Number("duration", "duration_128", "timelength", "timelength_128");
        return new Track
        {
            Id = new MusicItemId(ProviderId, remoteId),
            Title = title,
            Artists = Artists(item, singer ?? info.Text("author_name") ?? audio.Text("author_name", "singername")),
            Album = albumTitle is null ? null : new AlbumRef { Title = albumTitle, Id = Id(albumId) },
            Duration = seconds is > 0 ? TimeSpan.FromSeconds(seconds.Value)
                : milliseconds is > 0 ? TimeSpan.FromMilliseconds(milliseconds.Value) : null,
            ArtworkUri = Artwork(item.Text("Image", "ImgUrl", "cover", "pic", "img", "album_sizable_cover", "sizable_cover") ??
                album.Text("sizable_cover", "cover") ?? item.Field("trans_param").Text("union_cover") ??
                item.Field("TransParam").Text("union_cover") ?? audio.Text("img")),
            ExternalIds = ids
        };
    }

    private static IReadOnlyList<ArtistRef> Artists(JsonElement item, string? fallback = null)
    {
        var artists = new List<ArtistRef>();
        foreach (var entry in item.Field("authors", "singers", "Singers", "SingerInfo").Items())
        {
            var artist = entry.Field("base") is { ValueKind: JsonValueKind.Object } nested ? nested : entry;
            if (artist.Text("author_name", "name", "singername", "SingerName") is { } name)
                artists.Add(new ArtistRef { Name = name, Id = Id(artist.Text("author_id", "id", "singerid", "SingerId")) });
        }
        if (artists.Count != 0) return artists;
        var names = item.Text("SingerName", "singername", "author_name", "singer") ?? fallback;
        if (names is null) return [];
        var ids = item.Field("SingerId", "singerids").Items().Select(id => id.ToString()).ToArray();
        return names.Split(['、', '，', '；'], StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .Select((name, i) => new ArtistRef { Name = name, Id = Id(ids.ElementAtOrDefault(i)) }).ToArray();
    }

    public static Album? Album(JsonElement item) =>
        Id(item.Text("album_id", "albumid", "AlbumId", "AlbumID")) is { } id &&
        item.Text("album_name", "albumname", "AlbumName") is { } name
            ? new Album
            {
                Id = id, Title = name, Artists = Artists(item),
                ReleaseDate = DateTime.TryParse(item.Text("publish_date"), CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out var date) ? DateOnly.FromDateTime(date) : null,
                ArtworkUri = Artwork(item.Text("sizable_cover", "img", "cover", "Image", "ImgUrl", "imgurl"))
            } : null;

    public static Artist? Artist(JsonElement item) =>
        Id(item.Text("AuthorId", "author_id", "singerid", "SingerId")) is { } id &&
        item.Text("AuthorName", "author_name", "singername", "SingerName") is { } name
            ? new Artist { Id = id, Name = name, ArtworkUri = Artwork(item.Text("sizable_avatar", "Avatar", "avatar")) }
            : null;
}
