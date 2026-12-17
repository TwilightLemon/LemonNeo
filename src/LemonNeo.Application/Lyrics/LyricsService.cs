using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LyricsModel = LemonNeo.Core.Lyrics.Lyrics;

namespace LemonNeo.Application.Lyrics;

public sealed record LyricsLookupResult(
    LyricsModel? Lyrics,
    string? ProviderId,
    IReadOnlyDictionary<string, string> ProviderErrors)
{
    public bool IsManual { get; init; }
    // Providers need not include SourceId in their documents. Keep the actual lookup key.
    public ExternalMusicId? ResolvedId { get; init; }
    internal ExternalMusicIdentity? SelectedIdentity { get; init; }

    // Set only when a newly discovered identity actually supplied valid lyrics.
    internal Track? ExpandedTrack { get; init; }
}

/// <summary>A search result is only a suggestion until a provider supplies a valid document.</summary>
public sealed record LyricsMatch(Track Track, ExternalMusicId Id, double Confidence)
{
    // A search hit can carry sibling IDs, such as QQ's song-mid and numeric song-id.
    public ExternalMusicIdentity? Identity { get; init; }
}

public sealed record LyricsSearchResult(IReadOnlyList<LyricsMatch> Matches,
    IReadOnlyDictionary<string, string> ProviderErrors);

public sealed class LyricsService(IProviderRegistry registry, MetadataService metadata, LyricsCache? cache = null)
{
    private const int AutomaticAttempts = 3;

    private MusicIdScheme[] Schemes => registry.Providers.OfType<ILyricsProvider>()
        .SelectMany(p => p.AcceptedIdSchemes).Distinct().ToArray();

    public async Task<LyricsLookupResult> GetLyricsAsync(Track track,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var errors = new Dictionary<string, string>(StringComparer.Ordinal);
        var knownIds = MusicCacheIdentity.GetIdentifiers(MusicCacheIdentity.KnownIds(track));
        var known = knownIds.Select(id => new LyricsMatch(track, id, 1)).ToList();
        var schemes = Schemes;
        var hasSupportedId = known.Any(m => schemes.Any(s => s.Accepts(m.Id)));
        if (track.PreferredLyricsId is { } preference &&
            known.Find(m => m.Id == MusicCacheIdentity.Normalize(preference)) is { } preferred)
        {
            // Manual choices may deliberately refer to a longer recording, just like a preview.
            if (await ResolveAsync([preferred], errors, cancellationToken) is { } chosen)
                return Result(chosen, errors) with { IsManual = true };
            known.Remove(preferred);
        }

        if (await ResolveAsync(known, errors, cancellationToken, track.Duration) is { } exact)
            return Result(exact, errors);

        var expansion = await metadata.ExpandAsync(track, schemes, cancellationToken, AutomaticAttempts);
        foreach (var error in expansion.Errors) errors[$"metadata/{error.Key}"] = error.Value;
        var matches = expansion.Candidates.SelectMany(c => c.Group.Ids
            .Where(id => schemes.Any(s => s.Accepts(id)))
            .Select(id => new LyricsMatch(c.Track, id, c.Confidence))).ToList();

        if (matches.Count == 0 && !MetadataService.IsCurated(track) &&
            !hasSupportedId &&
            track.Artists.Any(a => !string.IsNullOrWhiteSpace(a.Name)) && !string.IsNullOrWhiteSpace(track.Title))
        {
            // Retry a simpler catalogue query, preserving the original recording checks.
            var query = ReversedFileMetadata(track) is { } reversed
                ? MetadataService.GetTrackSearchKeyword(reversed) : TrackMatchScorer.SearchText(track.Title);
            var retry = await SearchAsync(track, query, cancellationToken);
            foreach (var error in retry.ProviderErrors) errors[$"metadata/{error.Key}"] = error.Value;
            matches.AddRange(retry.Matches.Where(m => m.Confidence >= MetadataService.AutomaticThreshold));
        }

        // Compare recording confidence before lyric features. Try one edition per source at a time.
        var remaining = Ranked(matches)
            .Where(m => !knownIds.Contains(MusicCacheIdentity.Normalize(m.Id))).ToList();
        for (var attempt = 0; attempt < AutomaticAttempts && remaining.Count > 0; attempt++)
        {
            var batch = remaining.Where(m => m.Confidence == remaining[0].Confidence)
                .DistinctBy(m => m.Id.Namespace, StringComparer.OrdinalIgnoreCase).ToArray();
            var selected = await ResolveAsync(batch, errors, cancellationToken, track.Duration);
            if (selected is not null) return Finish(selected);
            foreach (var match in batch) remaining.Remove(match);
        }
        return Result(null, errors);

        LyricsLookupResult Finish(Candidate selected)
        {
            var updated = expansion.ForSource(track, selected.Id);
            return Result(selected, errors) with { ExpandedTrack = ReferenceEquals(track, updated) ? null : updated };
        }
    }

    public async Task<LyricsSearchResult> SearchAsync(Track track, string? keyword = null,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var query = string.IsNullOrWhiteSpace(keyword) ? MetadataService.GetTrackSearchKeyword(track) : keyword.Trim();
        var errors = new Dictionary<string, string>();
        if (query.Length == 0) return new([], errors);

        var schemes = Schemes;
        if (schemes.Length == 0) return new([], errors);
        var result = await metadata.LookupAsync(track, schemes.Select(s => s.Namespace).ToArray(),
            limitPerSource: 15, minimumConfidence: 0, searchKeyword: query, cancellationToken: cancellationToken);
        var matches = result.Matches.SelectMany(match => Sources(match.Track, schemes, match.Confidence)
            .Where(m => m.Id.Namespace.Equals(match.SourceNamespace, StringComparison.OrdinalIgnoreCase))).ToArray();
        return new(Ranked(ScoreFileOrder(track, matches)).ToArray(), result.SourceErrors);
    }

    public IReadOnlyList<LyricsMatch> GetSources(Track track) => Sources(track, Schemes, 1).ToArray();

    private static IEnumerable<LyricsMatch> Sources(Track track, MusicIdScheme[] schemes, double confidence)
    {
        foreach (var id in MusicCacheIdentity.KnownIds(track))
        {
            if (string.IsNullOrWhiteSpace(id.Value) || !schemes.Any(s => s.Accepts(id))) continue;
            var group = track.ExternalIdentities.FirstOrDefault(g => g.Ids.Contains(id));
            yield return new LyricsMatch(track, id, confidence) { Identity = group };
        }
    }

    private static IEnumerable<LyricsMatch> ScoreFileOrder(Track track, IReadOnlyList<LyricsMatch> matches)
    {
        if (matches.Any(m => m.Confidence >= MetadataService.AutomaticThreshold) ||
            ReversedFileMetadata(track) is not { Duration: { } length } reversed) return matches;

        // Require a measured length on both sides. These results are for lyrics only and cannot
        // write the reversed fields or a speculative catalogue identity back to the library.
        return matches.Select(match =>
        {
            if (match.Track.Duration is not { Ticks: > 0 } duration ||
                Math.Abs((duration - length).TotalSeconds) > 2) return match;
            var score = TrackMatchScorer.Compare(reversed, match.Track).Confidence;
            return score > match.Confidence ? match with { Confidence = score } : match;
        });
    }

    private static Track? ReversedFileMetadata(Track track)
    {
        // FolderImportService falls back to "title - artist". Only try "artist - title"
        // when both fields still agree with that exact filename split.
        if (track.Id.ProviderId != "local" || track.Duration is not { Ticks: > 0 } ||
            track.Artists is not [var artist] || string.IsNullOrWhiteSpace(artist.Name) ||
            track.ExternalIds is not [{ Namespace: MusicIdNamespaces.File, Kind: "path" } file]) return null;
        var stem = Path.GetFileNameWithoutExtension(file.Value);
        var separator = stem.LastIndexOf(" -", StringComparison.Ordinal);
        if (separator <= 0 || stem[..separator].Trim() != track.Title ||
            stem[(separator + 2)..].Trim() != artist.Name) return null;
        return track with { Title = artist.Name, Artists = [new() { Name = track.Title }] };
    }

    private static IEnumerable<LyricsMatch> Ranked(IEnumerable<LyricsMatch> matches) =>
        matches.OrderByDescending(m => m.Confidence).DistinctBy(m => MusicCacheIdentity.Normalize(m.Id));

    public async Task<LyricsLookupResult> PreviewAsync(LyricsMatch match, CancellationToken cancellationToken = default)
    {
        var errors = new Dictionary<string, string>();
        var choice = await ResolveAsync([match], errors, cancellationToken);
        return Result(choice, errors) with
        {
            ResolvedId = choice is null ? null : match.Id,
            SelectedIdentity = match.Identity ?? new ExternalMusicIdentity([match.Id])
        };
    }

    private async Task<Candidate?> ResolveAsync(IReadOnlyList<LyricsMatch> matches,
        Dictionary<string, string> errors, CancellationToken cancellationToken, TimeSpan? playbackDuration = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var results = new List<Candidate>();
        var missing = new List<Candidate>();
        foreach (var match in matches)
        {
            var id = MusicCacheIdentity.Normalize(match.Id);
            if (cache is not null && await cache.TryGetAsync(id, cancellationToken) is { } cached &&
                FitsRecording(cached.Lyrics!, playbackDuration))
            {
                results.Add(new Candidate(id, cached.ProviderId, Lyrics: cached.Lyrics, IsCached: true));
                continue;
            }
            foreach (var provider in registry.Providers)
                if (provider is ILyricsProvider lyrics && lyrics.AcceptedIdSchemes.Any(s => s.Accepts(id)))
                    missing.Add(new Candidate(id, provider.Id, token =>
                        lyrics.GetLyricsAsync(id, playbackDuration ?? match.Track.Duration, token)));
        }

        var best = Best(results);
        if (best is not null && Quality(best.Lyrics!) == (2, 2)) return best;
        var fetched = await Task.WhenAll(missing.Select(candidate =>
            FetchAsync(candidate, playbackDuration, cancellationToken)));
        cancellationToken.ThrowIfCancellationRequested();
        foreach (var (candidate, error) in fetched)
        {
            if (candidate.Lyrics is not null) results.Add(candidate);
            if (error is not null)
                errors[$"{candidate.ProviderId}/{candidate.Id.Namespace}:{candidate.Id.Kind}:{candidate.Id.Value}"] = error;
        }
        if (cache is not null)
            // Different plugins can fetch the same ID. Persist its best result once, not the last response.
            foreach (var group in fetched.Select(item => item.Candidate).Where(candidate => candidate.Lyrics is not null)
                         .GroupBy(candidate => candidate.Id))
            {
                var selected = Best(group)!;
                await cache.StoreAsync(selected.Id, selected.Lyrics!, selected.ProviderId, cancellationToken);
            }
        cancellationToken.ThrowIfCancellationRequested();
        return Best(results);
    }

    // Some recordings share an ID with a longer cut. Ignore trailing blank cues and allow a short outro.
    private static bool FitsRecording(LyricsModel lyrics, TimeSpan? duration) =>
        duration is not { Ticks: > 0 } length || lyrics.Lines?.Any(line =>
            line.EffectiveStartTimeMs > length.TotalMilliseconds + 8000 && !string.IsNullOrWhiteSpace(line.Text)) != true;

    private static async Task<(Candidate Candidate, string? Error)> FetchAsync(Candidate candidate,
        TimeSpan? duration, CancellationToken token)
    {
        try
        {
            var lyrics = await candidate.DownloadAsync!(token).WaitAsync(token);
            token.ThrowIfCancellationRequested();
            if (!LyricsCache.IsValid(lyrics) || !FitsRecording(lyrics!, duration)) return (candidate, null);
            return (candidate with { Lyrics = lyrics }, null);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception exception) { return (candidate, exception.Message); }
    }

    private static Candidate? Best(IEnumerable<Candidate> candidates) => candidates
        .OrderByDescending(candidate => Quality(candidate.Lyrics!))
        .ThenByDescending(candidate => candidate.IsCached)
        .ThenBy(candidate => candidate.Id.Namespace, StringComparer.Ordinal)
        .ThenBy(candidate => candidate.Id.Kind, StringComparer.Ordinal)
        .ThenBy(candidate => candidate.Id.Value, StringComparer.Ordinal)
        .ThenBy(candidate => candidate.ProviderId, StringComparer.Ordinal).FirstOrDefault();

    private static LyricsLookupResult Result(Candidate? candidate, IReadOnlyDictionary<string, string> errors) =>
        new(candidate?.Lyrics, candidate?.ProviderId, errors) { ResolvedId = candidate?.Id };

    private static (int Synchronization, int AuxiliaryKinds) Quality(LyricsModel lyrics)
    {
        var words = lyrics.Lines?.Any(line => !string.IsNullOrWhiteSpace(line.Text) &&
            line.Words?.Any(word => !string.IsNullOrWhiteSpace(word.Text) &&
                word.StartTimeMs >= 0 && word.EndTimeMs > word.StartTimeMs) == true) == true;
        var lines = lyrics.Lines?.Any(line => !string.IsNullOrWhiteSpace(line.Text) && line.StartTimeMs >= 0) == true;
        var translation = LyricsTimeline.PlainAuxiliaryLines(lyrics.Translation).Length > 0 ||
            lyrics.TranslationLines?.Any(line => !string.IsNullOrWhiteSpace(line.Text)) == true ||
            lyrics.Lines?.Any(line => line.Translations?.Values.Any(text => !string.IsNullOrWhiteSpace(text)) == true) == true;
        var romanization = LyricsTimeline.PlainAuxiliaryLines(lyrics.Romanization).Length > 0 ||
            lyrics.RomanizationLines?.Any(line => !string.IsNullOrWhiteSpace(line.Text)) == true ||
            lyrics.Lines?.Any(line => !string.IsNullOrWhiteSpace(line.Romanization)) == true;
        return (words ? 2 : lines ? 1 : 0, (translation ? 1 : 0) + (romanization ? 1 : 0));
    }

    private sealed record Candidate(ExternalMusicId Id, string? ProviderId, Func<CancellationToken, Task<LyricsModel?>>? DownloadAsync = null,
        LyricsModel? Lyrics = null, bool IsCached = false);
}
