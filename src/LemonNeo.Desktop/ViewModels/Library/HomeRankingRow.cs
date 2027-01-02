using System.Globalization;
using LemonNeo.Abstractions.Providers;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.ViewModels.Library;

public sealed class HomeRankingRow(int rank, string name, string? subtitle, string count,
    ArtworkService loader, Func<HomeRankingRow, Task> open, IReadOnlyList<Track>? artistTracks = null,
    Artist? artist = null, Uri? artwork = null) : ObservableObject
{
    private IAsyncRelayCommand? _open;

    public int Rank { get; } = rank;
    public string Name { get; } = name;
    public string? Subtitle { get; } = subtitle;
    public bool IsArtist => ArtistTracks.Count > 0;
    public string Initial => StringInfo.GetNextTextElement(Name);
    public string Count { get; } = count;
    public ArtworkService Loader { get; } = loader;
    public IAsyncRelayCommand Open => _open ??= new AsyncRelayCommand(() => open(this));
    public Uri? Artwork => Artist?.ArtworkUri ?? artwork;
    internal IReadOnlyList<Track> ArtistTracks { get; } = artistTracks ?? [];
    internal Artist? Artist { get; private set; } = artist;

    internal void SetArtist(Artist artist)
    {
        Artist = artist;
        OnPropertyChanged(nameof(Artwork));
    }
}

public sealed record HomeSourceRow(string Provider, string Name, string Count, double Fraction, string Percentage,
    ProviderIcon? Icon = null);
