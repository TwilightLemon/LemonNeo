using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Application.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using Microsoft.Extensions.Logging;

namespace LemonNeo.Desktop.ViewModels.Library;

public enum HomeStatTab { Artists, TopTracks, Sources }

public sealed partial class LibraryChartsViewModel(
    PlayCountService counts, IProviderRegistry providers, ArtistResolver artists,
    ArtworkService artwork, LocalizationService text, ILogger<LibraryChartsViewModel> logger,
    Func<string, Artist?, Task> openArtist, Func<IReadOnlyList<Track>, int, Task> playTracks) : ObservableObject, IAsyncDisposable
{
    private readonly ArtistPortraitLoader _portraits = new(artists, logger);
    private LibraryStatistics? _totals;
    private HomeRanking? _artists;
    private CancellationTokenSource? _artistSelection;
    private HomeRanking? _plays;
    private IReadOnlyDictionary<MusicItemId, int>? _rankedCounts;
    private IReadOnlyDictionary<MusicItemId, int>? _pendingCounts;
    private bool _disposed;
    private bool _mounted;
    private bool _isExpanded = true;
    private HomeStatTab _tab = HomeStatTab.Artists;

    public bool HasTracks => _totals?.Unique.Count > 0;
    public bool IsExpanded
    {
        get => _isExpanded;
        private set
        {
            if (!SetProperty(ref _isExpanded, value)) return;
            OnPropertyChanged(nameof(ToggleLabel));
            RefreshPortraits();
        }
    }
    public string ToggleLabel => text[_isExpanded ? LanguageManager.Keys.HomeLess : LanguageManager.Keys.HomeExpand];
    public IReadOnlyList<HomeSourceRow> Sources { get; private set; } = [];
    public IReadOnlyList<HomeRankingRow> TopTracks => _plays?.Rows ?? [];
    private HomeRanking? Ranking => IsTabArtists ? _artists : IsTabTopTracks ? _plays : null;
    public HomeRankingRow? Leader => Ranking?.Leader;
    public IEnumerable<HomeRankingRow> RunnersUp => Ranking?.RunnersUp ?? [];
    public bool ShowEmptyRanking => !IsTabSources && Leader is null;
    public bool ShowCountError => IsTabTopTracks && counts.StorageError;
    public string EmptyRanking => text[IsTabArtists ? LanguageManager.Keys.HomeNoArtists : LanguageManager.Keys.HomeNoPlays];
    public string SourceSummary => text.Format(LanguageManager.Keys.HomeSourceRule, Count(_totals?.Unique.Count ?? 0));
    public bool IsTabArtists => _tab == HomeStatTab.Artists;
    public bool IsTabSources => _tab == HomeStatTab.Sources;
    public bool IsTabTopTracks => _tab == HomeStatTab.TopTracks;
    public bool ShowPages => Ranking?.PageCount > 1;
    public bool HasPrevious => Ranking?.Page > 1;
    public bool HasNext => Ranking is { } current && current.Page < current.PageCount;
    public string PageLabel => Ranking is { } current
        ? text.Format(LanguageManager.Keys.HomeRankingPage, Count(current.Page), Count(current.PageCount)) : "";
    public bool HasNewRanking => IsTabTopTracks && _pendingCounts is not null;

    [RelayCommand]
    private void Toggle() => IsExpanded = !IsExpanded;

    [RelayCommand]
    private void SelectTab(HomeStatTab tab)
    {
        if (_tab == tab)
        {
            IsExpanded = true;
            return;
        }
        _tab = tab;
        if (IsTabTopTracks) UpdatePlays(counts.Counts);
        if (IsExpanded) RefreshPortraits();
        else IsExpanded = true;
        OnPropertyChanged(string.Empty);
    }

    [RelayCommand]
    private void FirstPage() => MoveTo(1);

    [RelayCommand]
    private void PreviousPage() => MoveTo((Ranking?.Page ?? 1) - 1);

    [RelayCommand]
    private void NextPage() => MoveTo((Ranking?.Page ?? 1) + 1);

    private void MoveTo(int page)
    {
        if (Ranking?.MoveTo(page) != true) return;
        if (IsTabTopTracks && page == 1) UpdatePlays(_pendingCounts ?? counts.Counts);
        RefreshPortraits();
        OnPropertyChanged(string.Empty);
    }

    internal void Refresh(LibraryStatistics totals)
    {
        _totals = totals;
        var artists = totals.Artists().ToArray();
        var previous = _artists?.First.Where(row => row.Artist is not null)
            .ToDictionary(row => row.Name, row => (row.ArtistTracks, row.Artist));
        _artists = new HomeRanking(artists.Length, index =>
        {
            var artist = artists[index];
            var match = previous is not null && previous.TryGetValue(artist.Name, out var cached) &&
                cached.ArtistTracks.SequenceEqual(artist.Tracks) ? cached.Artist : null;
            return new HomeRankingRow(index + 1, artist.Name, null, TrackCountLabel(artist.Count), artwork,
                OpenArtistAsync, artist.Tracks, match);
        });
        Sources = totals.Sources().Select(source =>
        {
            var id = source.Provider;
            var name = SourceNameResolver.Resolve(id, providers);
            var fraction = source.Fraction;
            return new HomeSourceRow(id, name, TrackCountLabel(source.Count), fraction,
                fraction.ToString("P1", text.Culture), SourceNameResolver.Icon(id, providers));
        }).ToArray();
        _plays = null;
        _rankedCounts = null;
        _pendingCounts = null;
        if (IsTabTopTracks) UpdatePlays(counts.Counts);
        RefreshPortraits();
        OnPropertyChanged(string.Empty);
    }

    private string Count(int value) => value.ToString("N0", text.Culture);
    private string TrackCountLabel(int count) => text.Format(LanguageManager.Keys.HomeTrackCount, Count(count));

    private void OnCountsChanged(object? sender, EventArgs args) => Dispatcher.UIThread.Post(() =>
    {
        if (!_mounted || !IsTabTopTracks) return;
        var previous = _plays;
        UpdatePlays(counts.Counts);
        if (ReferenceEquals(previous, _plays))
        {
            OnPropertyChanged(nameof(HasNewRanking));
            OnPropertyChanged(nameof(ShowCountError));
        }
        else OnPropertyChanged(string.Empty);
    });

    internal void UpdatePlays(IReadOnlyDictionary<MusicItemId, int> snapshot)
    {
        // Keep a stable snapshot while paging. Revisiting the first page picks up new plays.
        if (_totals is null || ReferenceEquals(snapshot, _rankedCounts)) return;
        if (_rankedCounts is not null && !_totals.HasPlayChanges(_rankedCounts, snapshot)) return;
        if (_plays?.Page > 1)
        {
            _pendingCounts = snapshot;
            return;
        }
        _pendingCounts = null;
        _rankedCounts = snapshot;
        var top = _totals.TopPlayed(snapshot).ToArray();
        var tracks = top.Select(x => x.Track).ToArray();
        _plays = new HomeRanking(top.Length, index =>
        {
            var track = tracks[index];
            return new HomeRankingRow(index + 1, track.Title,
                track.Artists.Count == 0 ? text[LanguageManager.Keys.UnknownArtist] :
                    string.Join(" / ", track.Artists.Select(a => a.Name)),
                text.Format(LanguageManager.Keys.HomePlayCount, Count(top[index].Count)), artwork,
                _ => playTracks(tracks, index), artwork: track.ArtworkUri);
        });
    }

    internal void SetMounted(bool mounted)
    {
        if (_mounted == mounted || _disposed) return;
        _mounted = mounted;
        if (mounted)
        {
            counts.Changed += OnCountsChanged;
            if (IsTabTopTracks)
            {
                UpdatePlays(counts.Counts);
                OnPropertyChanged(string.Empty);
            }
        }
        else counts.Changed -= OnCountsChanged;
        RefreshPortraits();
    }

    private async Task OpenArtistAsync(HomeRankingRow row)
    {
        if (!_mounted || !IsExpanded || !IsTabArtists || (row != Leader && !RunnersUp.Contains(row))) return;
        // A later selection stops waiting without cancelling the visible row's portrait.
        _artistSelection?.Cancel();
        using var selection = _artistSelection = new CancellationTokenSource();
        try { await _portraits.WaitForAsync(row, selection.Token); }
        catch (OperationCanceledException) when (selection.IsCancellationRequested) { return; }
        finally
        {
            if (ReferenceEquals(_artistSelection, selection)) _artistSelection = null;
        }
        if (!selection.IsCancellationRequested) await openArtist(row.Name, row.Artist);
    }

    private void RefreshPortraits()
    {
        _artistSelection?.Cancel();
        if (_mounted && IsExpanded && IsTabArtists && _artists?.Leader is { } leader)
            _ = _portraits.LoadAsync(_artists.RunnersUp.Prepend(leader));
        else _portraits.Cancel();
    }

    public ValueTask DisposeAsync()
    {
        SetMounted(false);
        _disposed = true;
        return _portraits.DisposeAsync();
    }
}
