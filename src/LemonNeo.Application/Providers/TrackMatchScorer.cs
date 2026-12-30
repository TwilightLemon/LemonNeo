using System.Text;
using System.Text.RegularExpressions;
using LemonNeo.Core.Music;

namespace LemonNeo.Application.Providers;

internal static partial class TrackMatchScorer
{
    private const int TitleWeight = 35, ArtistWeight = 40, DurationWeight = 20, AlbumWeight = 5;

    // Only populated fields count here. A candidate can explain a filename during scoring,
    // but that does not make the original artist tag complete.
    public static int Completeness(Track track) =>
        (string.IsNullOrWhiteSpace(track.Title) ? 0 : TitleWeight) +
        (NormalizeArtists(track).Count > 0 ? ArtistWeight : 0) +
        (track.Duration is { Ticks: > 0 } ? DurationWeight : 0) +
        (string.IsNullOrWhiteSpace(track.Album?.Title) ? 0 : AlbumWeight);

    public static (double Confidence, string Level) Compare(Track original, Track candidate, string? unstructured = null)
    {
        // A partial identity collision (e.g. matching MID but a different numeric ID) is unsafe.
        var (shared, conflict) = CompareIdentities(original, candidate);
        if (!conflict && (original.Id == candidate.Id || shared)) return (1, "Same ID");

        var artists = NormalizeArtists(original);
        var candidateArtists = NormalizeArtists(candidate);
        var artistOverlap = artists.Count(candidateArtists.Contains);
        var artist = artists.Count == 0 ? 0d : (double)artistOverlap / Math.Max(artists.Count, candidateArtists.Count);
        var title = CompareTitle(original.Title, candidate.Title);
        // A combined label can verify both fields, in either order. Never override a conflicting tag.
        var combined = (artists.Count == 0 || artist == 1) &&
            (MatchesLabel(original.Title, candidate) ||
             title == 1 && unstructured is not null && MatchesLabel(unstructured, candidate));
        if (combined) title = artist = 1;

        var album = CompareAlbum(original.Album?.Title, candidate.Album?.Title);
        var duration = CompareDuration(original.Duration, candidate.Duration);
        // Score each field once. Missing candidate data earns no credit for known evidence.
        var available = TitleWeight + (artists.Count > 0 || combined ? ArtistWeight : 0) +
            (duration.HasValue ? DurationWeight : 0) + (album.HasValue ? AlbumWeight : 0);
        var earned = title * TitleWeight + artist * ArtistWeight +
            duration.GetValueOrDefault() * DurationWeight + album.GetValueOrDefault() * AlbumWeight;
        var confidence = 0.65 * earned / available + 0.35 * earned / 100;

        if (title < 0.82) confidence = Math.Min(confidence, 0.69);
        if (artists.Count > 0 && artist < 1) confidence = Math.Min(confidence, 0.79);
        if (conflict) return (Math.Min(confidence, 0.74), "Different song ID");

        var editions = Editions(original);
        if (!editions.SetEquals(Editions(candidate)) ||
            editions.Count > 0 && !combined && EditionTitle(original.Title) != EditionTitle(candidate.Title))
            return (Math.Min(confidence, 0.74), "Different edition");
        if (duration is 0 && candidate.Duration is { Ticks: > 0 }) return (Math.Min(confidence, 0.74), "Different duration");
        if (duration is 0.5) confidence = Math.Min(confidence, 0.79);

        return (Math.Min(confidence, 0.99), confidence switch
        {
            >= 0.90 => "High",
            >= MetadataService.AutomaticThreshold => "Likely",
            > 0 => "Possible",
            _ => "No match"
        });
    }

    private static bool MatchesLabel(string label, Track candidate)
    {
        var title = Normalize(candidate.Title);
        var artist = string.Concat(candidate.Artists.Select(a => Normalize(SearchText(a.Name))));
        if (title.Length == 0 || artist.Length == 0) return false;

        // Require a real separator at the field boundary, even after punctuation normalization.
        var text = label.Normalize(NormalizationForm.FormKC);
        if (MatchesPair(text)) return true;
        var simplified = LabelDecoration().Replace(text, "");
        return simplified != text && MatchesPair(simplified);

        bool MatchesPair(string value)
        {
            var parts = LabelSeparator().Split(value).Select(Normalize).ToArray();
            var full = string.Concat(parts);
            var artistFirst = full == artist + title;
            var titleFirst = full == title + artist;
            if (!artistFirst && !titleFirst) return false;
            var offset = 0;
            foreach (var part in parts)
            {
                offset += part.Length;
                if (artistFirst && offset == artist.Length || titleFirst && offset == title.Length) return true;
            }
            return false;
        }
    }

    // Ignore explicit track numbers and format labels only when testing a complete artist/title pair.
    [GeneratedRegex(@"^\s*\d{1,3}\s*[.、-]\s*|\s*\[(?:flac|mp3|wav|ape|aac)\]\s*$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex LabelDecoration();

    [GeneratedRegex(@"[^\p{L}\p{N}]+")]
    private static partial Regex LabelSeparator();

    internal static string SearchText(string text)
    {
        // Strip balanced annotations only. Preserve unpaired brackets and the original text
        // when the entire title is enclosed. Do not normalize the user's explicit search input.
        var result = text;
        for (var depth = 0; depth < 8; depth++)
        {
            var next = Annotation().Replace(result, match =>
                match.Index == 0 && match.Length < result.Length && char.IsLetterOrDigit(result[match.Length])
                    ? match.Value : " ");
            if (next == result) break;
            result = next;
        }
        return string.IsNullOrWhiteSpace(result) ? text.Trim() : WhiteSpace().Replace(result.Trim(), " ");
    }

    // Some stores put the characters in a feat. suffix and their performers in a CV annotation.
    // Other catalogues list the performers alongside the main artist. Only project a search copy.
    internal static Track? ExpandFeaturedCredits(Track track)
    {
        if (track.Duration is not { TotalSeconds: > 0 } || track.Artists.Count == 0) return null;
        var title = track.Title.Normalize(NormalizationForm.FormKC);
        var feature = FeaturedCredits().Match(title);
        if (!feature.Success || NormalizeArtists(track).Count == 0) return null;
        var shortTitle = title[..feature.Index].Trim();
        var credits = feature.Groups["credits"].Value;
        if (Normalize(shortTitle).Length == 0 || EditionPattern().IsMatch(credits)) return null;

        var voices = VoiceCredits().Match(credits);
        var performers = voices.Success ? voices.Groups["names"].Value : credits;
        var guests = performers.Split(['&', '/', '、', ',', ';'], StringSplitOptions.RemoveEmptyEntries |
            StringSplitOptions.TrimEntries);
        if (guests.Length == 0 || guests.Any(name => Normalize(name).Length == 0)) return null;
        return track with
        {
            Title = shortTitle,
            Artists = [.. track.Artists, .. guests.Select(name => new ArtistRef { Name = name })]
        };
    }

    internal static Track? MatchFeaturedRecording(Track reference, IEnumerable<Track> candidates)
    {
        if (reference.Duration is not { TotalSeconds: > 0 } duration) return null;
        var title = Normalize(reference.Title);
        var artists = NormalizeArtists(reference);
        // A short title alone is insufficient for an account write. Require every credited performer,
        // close timing and a single recording that passes the usual version and identity checks.
        var found = candidates.Where(candidate =>
                candidate.Duration is { TotalSeconds: > 0 } length && Math.Abs((duration - length).TotalSeconds) <= 2 &&
                Normalize(candidate.Title) == title && artists.SetEquals(NormalizeArtists(candidate)) &&
                Compare(reference, candidate).Confidence >= MetadataService.BatchThreshold)
            .DistinctBy(candidate => candidate.Id).Take(2).ToArray();
        return found.Length == 1 ? found[0] : null;
    }

    [GeneratedRegex(@"\s+(?:feat(?:uring)?|ft)(?:\.\s*|\s+)(?<credits>.+)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex FeaturedCredits();

    [GeneratedRegex(@"\(\s*CV\s*:\s*(?<names>[^()]+)\)\s*$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking)]
    private static partial Regex VoiceCredits();

    private static double CompareTitle(string left, string right)
    {
        var fullLeft = Normalize(left);
        var fullRight = Normalize(right);
        if (fullLeft.Length == 0 || fullRight.Length == 0) return 0;
        if (fullLeft == fullRight) return 1;

        var baseLeft = Normalize(TitleSuffix().Replace(left.Normalize(NormalizationForm.FormKC), ""));
        var baseRight = Normalize(TitleSuffix().Replace(right.Normalize(NormalizationForm.FormKC), ""));
        if (baseLeft.Length > 0 && baseLeft == baseRight) return 0.88;
        var simpleLeft = Normalize(SearchText(left));
        if (simpleLeft.Length > 0 && simpleLeft == Normalize(SearchText(right))) return 0.88;
        return Similarity(fullLeft, fullRight);
    }

    private static double? CompareAlbum(string? left, string? right)
    {
        if (string.IsNullOrWhiteSpace(left)) return null;
        const double unconfirmedRelease = 0.4;
        if (string.IsNullOrWhiteSpace(right)) return 0;
        // A deluxe/radio reissue can share title, artist and millisecond duration with the
        // original. Reserve enough of the album weight to distinguish an exact release.
        var similarity = CompareTitle(left, right);
        return similarity == 1 ? 1 : similarity * unconfirmedRelease;
    }

    private static double? CompareDuration(TimeSpan? left, TimeSpan? right)
    {
        if (left is not { TotalSeconds: > 0 } actual) return null;
        if (right is not { TotalSeconds: > 0 } candidate) return 0;
        var difference = Math.Abs((actual - candidate).TotalSeconds);
        return difference switch
        {
            <= 0.7 => 1,
            <= 2 => 0.96,
            <= 5 => 0.85,
            <= 8 => 0.5,
            _ => 0
        };
    }

    private static double Similarity(string left, string right)
    {
        var length = Math.Max(left.Length, right.Length);
        if (length is < 4 or > 256 || Math.Abs(left.Length - right.Length) > length / 2) return 0;
        var row = new int[right.Length + 1];
        for (var j = 0; j < row.Length; j++) row[j] = j;
        for (var i = 0; i < left.Length; i++)
        {
            var diagonal = row[0]++;
            for (var j = 0; j < right.Length; j++)
            {
                var above = row[j + 1];
                row[j + 1] = Math.Min(Math.Min(above, row[j]) + 1, diagonal + (left[i] == right[j] ? 0 : 1));
                diagonal = above;
            }
        }
        return 1d - (double)row[^1] / length;
    }

    private static (bool Shared, bool Conflict) CompareIdentities(Track original, Track candidate)
    {
        var shared = false;
        foreach (var ns in candidate.ExternalIdentities.GroupBy(g => g.Namespace, StringComparer.OrdinalIgnoreCase))
        {
            var comparable = false;
            var matched = false;
            foreach (var left in original.ExternalIdentities.Where(g => ns.Key.Equals(g.Namespace,
                         StringComparison.OrdinalIgnoreCase)))
            foreach (var right in ns)
            {
                var common = left.Ids.Where(id => IsSongId(id) && right.GetValue(id.Kind) is not null).ToArray();
                if (common.Length == 0) continue;
                comparable = true;
                if (common.All(id => right.GetValue(id.Kind) == id.Value)) matched = true;
            }
            if (comparable && !matched) return (false, true);
            shared |= matched;
        }
        return (shared, false);
    }

    private static bool IsSongId(ExternalMusicId id) => !string.IsNullOrWhiteSpace(id.Value) &&
        (string.Equals(id.Kind, "song-id", StringComparison.OrdinalIgnoreCase) ||
         string.Equals(id.Kind, "song-mid", StringComparison.OrdinalIgnoreCase));

    private static HashSet<string> NormalizeArtists(Track track) =>
        track.Artists.SelectMany(artist => ArtistSeparator().Split(SearchText(artist.Name)))
            .Select(Normalize).Where(name => name.Length > 0).ToHashSet();

    private static string Normalize(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return "";
        var text = new StringBuilder(value.Length);
        foreach (var rune in value.Normalize(NormalizationForm.FormKC).EnumerateRunes())
            if (Rune.IsLetterOrDigit(rune)) text.Append(Rune.ToUpperInvariant(rune).ToString());
        return text.ToString();
    }

    // Normalize equivalent version labels without dropping the venue, year or remix artist.
    private static string EditionTitle(string title) =>
        Normalize(EditionPattern().Replace(title.Normalize(NormalizationForm.FormKC), EditionName));

    private static HashSet<string> Editions(Track track) => EditionPattern()
        .Matches($"{track.Title} {track.Album?.Title}".Normalize(NormalizationForm.FormKC))
        .Select(EditionName).ToHashSet();

    private static string EditionName(Match match) => match.Value.ToUpperInvariant() switch
    {
        "现场" or "現場" or "现场版" or "現場版" or "演唱会" or "演唱會" or "LIVE版" => "LIVE",
        "混音" => "REMIX",
        "伴奏" or "伴奏版" or "OFF VOCAL" or "INST" => "INSTRUMENTAL",
        "日语版" or "日文版" or "日語版" or "JAPANESE VER" or "JPN VER" => "JAPANESE VERSION",
        "韩语版" or "韓語版" or "KOREAN VER" => "KOREAN VERSION",
        "英文版" or "英语版" or "ENGLISH VER" => "ENGLISH VERSION",
        "国语版" or "國語版" or "普通话版" or "MANDARIN VER" => "MANDARIN VERSION",
        "粤语版" or "粵語版" or "广东话版" or "CANTONESE VER" => "CANTONESE VERSION",
        "翻唱版" => "COVER",
        "REMASTERED" => "REMASTER",
        "TAYLOR’S VERSION" => "TAYLOR'S VERSION",
        var edition => edition
    };

    [GeneratedRegex(@"\b(?:live|remix|acoustic|instrumental|karaoke|demo|cover|remaster(?:ed)?|radio edit|off vocal|inst|sped up|slowed|reverb|clean|taylor[’']s version|part\s+(?:[ivx]+|\d+)|(?:japanese|jpn|korean|english|mandarin|cantonese) ver(?:sion)?)\b" +
        @"|日语版|日文版|日語版|韩语版|韓語版|英文版|英语版|国语版|國語版|普通话版|粤语版|粵語版|广东话版" +
        @"|加速版|降速版|现场版?|現場版?|live版|演唱会|演唱會|混音|伴奏版?|翻唱版|DJ版|钢琴版|鋼琴版|纯音乐|純音樂|铃声版|片段版",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex EditionPattern();

    [GeneratedRegex(@"(?:\s*(?:\([^()]+\)|\[[^\[\]]+\]|【[^【】]+】)|\s+[-–—]\s+.+)+\s*$")]
    private static partial Regex TitleSuffix();

    [GeneratedRegex(@"\([^()（）\[\]【】]*\)|（[^()（）\[\]【】]*）|\[[^()（）\[\]【】]*\]|【[^()（）\[\]【】]*】|［[^［］]*］")]
    private static partial Regex Annotation();

    [GeneratedRegex(@"\s+")]
    private static partial Regex WhiteSpace();

    [GeneratedRegex(@"\s+(?:/|&|＆|／)\s+|[;；、]")]
    private static partial Regex ArtistSeparator();
}
