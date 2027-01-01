using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using LemonNeo.Core.Exceptions;
using LemonNeo.Core.Music;
using LemonNeo.Plugin.Shared;
using Lyricify.Lyrics.Parsers;
using LyricsDocument = LemonNeo.Core.Lyrics.Lyrics;

namespace LemonNeo.Plugin.AppleMusic;

public sealed partial class AppleMusicPlugin
{
    private static readonly MusicIdScheme LyricsScheme = new(MusicIdNamespaces.AppleMusic, "catalog-song-id");
    public IReadOnlyCollection<MusicIdScheme> AcceptedIdSchemes { get; } = [LyricsScheme];

    public async Task<LyricsDocument?> GetLyricsAsync(ExternalMusicId musicId, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!LyricsScheme.Accepts(musicId) || AppleMusicClient.NativeSongId(musicId.Value) is not
            { Kind: "catalog-song-id" } id) return null;

        var session = Current;
        var lyrics = await session.Client.GetLyricsAsync(id, cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (!ReferenceEquals(session, _session)) throw new ProviderException("Apple Music account changed.");
        return lyrics;
    }
}

internal sealed partial class AppleMusicClient
{
    private sealed record LyricsResponse(LyricsSong[]? Data);
    private sealed record LyricsSong(string Id, string Type, LyricsRelationships? Relationships);
    private sealed record LyricsRelationships(
        [property: JsonPropertyName("syllable-lyrics")] LyricsPage? Syllables, LyricsPage? Lyrics);
    private sealed record LyricsPage(LyricsResource[]? Data);
    private sealed record LyricsResource(LyricsAttributes? Attributes);
    private sealed record LyricsAttributes(JsonElement TtmlLocalizations, JsonElement Ttml);

    internal async Task<LyricsDocument?> GetLyricsAsync(ExternalMusicId id, CancellationToken ct)
    {
        var url = new Uri($"{ItemUri("songs", id.Value)}?include[songs]=syllable-lyrics,lyrics&extend=ttmlLocalizations&l=zh-Hans-CN");
        using var response = await player.SendAsync(HttpMethod.Get, url, userToken, storefront, ct,
            authenticatedCatalog: true);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        var result = await ReadAsync<LyricsResponse>(response, ct);
        if (result.Data is []) return null;
        if (result.Data is not [{ Type: "songs" } song] || song.Id != id.Value) throw InvalidResponse();
        return ParseLyrics(song.Relationships?.Syllables, id, ct) ?? ParseLyrics(song.Relationships?.Lyrics, id, ct);
    }

    private static LyricsDocument? ParseLyrics(LyricsPage? page, ExternalMusicId id, CancellationToken ct)
    {
        foreach (var resource in page?.Data ?? [])
        {
            if (resource?.Attributes is not { } attributes) continue;
            foreach (var value in new[] { attributes.TtmlLocalizations, attributes.Ttml })
            {
                ct.ThrowIfCancellationRequested();
                if (value.ValueKind != JsonValueKind.String || value.GetString() is not { Length: > 0 } raw) continue;
                var parsed = TtmlParser.Parse(raw);
                // Never pass an unparsed XML document to the converter's plain-text fallback.
                if (parsed.Lines is not { Count: > 0 } || !parsed.Lines.Any(line => !string.IsNullOrWhiteSpace(line.Text)))
                    continue;
                return LyricsConverter.Convert(parsed, raw, Apple, id) with
                {
                    Language = parsed.TrackMetadata?.Language?.FirstOrDefault()
                };
            }
        }
        return null;
    }
}
