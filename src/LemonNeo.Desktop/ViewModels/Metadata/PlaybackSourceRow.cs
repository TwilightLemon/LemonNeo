using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed record PlaybackSourceRow(PlaybackSourceCandidate Candidate, LocalizationService Text, IProviderRegistry Providers)
{
    public string? Icon => SourceNameResolver.Icon(Candidate.SourceId.Namespace, Providers);
    public string Provider => SourceNameResolver.Resolve(Candidate.SourceId.Namespace, Providers);
    private string Resolver => SourceNameResolver.Resolve(Candidate.ProviderId, Providers);
    public string Identity => string.Join(" · ", Candidate.Identity.Ids.Select(id =>
        $"{id.Namespace}:{id.Kind}:{id.Value}"));
    public string Quality => Text["AudioQuality" + (Candidate.Source.Quality?.ToString() ?? "Unknown")];
    public string Method => Candidate.IsCached || Resolver == Provider ? Candidate.ResolutionMethod :
        $"{Resolver} · {Candidate.ResolutionMethod}";

    public string Location => Candidate.Source switch
    {
        FilePlaybackSource file => file.Path, HttpPlaybackSource http => http.Uri.AbsoluteUri,
        _ => Candidate.Source.GetType().Name
    };
}
