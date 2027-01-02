using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Providers;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Metadata;

public sealed class MetadataMatchRow(
    MetadataMatch match,
    LocalizationService text,
    IProviderRegistry providers,
    RelayCommand<MetadataMatchRow> replaceMetadataCommand,
    RelayCommand<MetadataMatchRow> addExternalIdsCommand) : ObservableObject
{
    public MetadataMatch Match { get; } = match;
    public LocalizationService Text { get; } = text;
    public RelayCommand<MetadataMatchRow> ReplaceMetadataCommand { get; } = replaceMetadataCommand;
    public RelayCommand<MetadataMatchRow> AddExternalIdsCommand { get; } = addExternalIdsCommand;
    public Uri? ArtworkUri => Match.Track.ArtworkUri;
    public ArtworkService? ArtworkLoader { get; init; }
    public string Source
    {
        get
        {
            var platform = SourceNameResolver.Resolve(Match.SourceNamespace, providers);
            var provider = SourceNameResolver.Resolve(Match.MetadataProviderId, providers);
            return platform == provider ? platform : $"{provider} / {platform}";
        }
    }

    public string Title => Match.Track.Title;
    public string Artists => string.Join(" / ", Match.Track.Artists.Select(artist => artist.Name));
    public string Album => Match.Track.Album?.Title ?? "—";
    public string Confidence => Match.Confidence.ToString("P0", Text.Culture);
    public string Level => Match.MatchLevel;

    internal void RefreshLocalizedProperties()
    {
        OnPropertyChanged(nameof(Source));
        OnPropertyChanged(nameof(Confidence));
    }
}
