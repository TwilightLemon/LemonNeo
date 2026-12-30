using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Discovery;

public sealed record DiscoveryCard(string Name, string? Subtitle, Uri? Artwork, ArtworkService Loader,
    IAsyncRelayCommand OpenCommand);

public sealed partial class DiscoveryShelf : ObservableObject
{
    private static readonly TimeSpan RadioPreviewLifetime = TimeSpan.FromMinutes(5);
    private const int CoverCount = 5;
    private const int SongCount = 6;
    private readonly DesktopContext _context;
    private readonly DesktopNavigation _navigation;
    private readonly PlaybackViewModel _playback;
    private readonly DiscoveryAccount _account;
    private readonly CancellationToken _lifetime;
    private readonly bool _preview;
    private long _radioLoadedAt;
    private bool _radioConsumed;
    private int _page = 1;
    private DiscoveryResult? _snapshot;

    internal DiscoveryShelf(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        DiscoveryAccount account, DiscoverySection section, CancellationToken lifetime, bool preview,
        DiscoveryResult? initial = null)
    {
        _context = context;
        _navigation = navigation;
        _playback = playback;
        _account = account;
        _lifetime = lifetime;
        _preview = preview;
        Section = section;
        if (initial is not null) StartSection(initial);
        Loader = context.Host.Get<ArtworkService>();
        PlayAllCommand = IsRadio ? OpenCommand : new AsyncRelayCommand(() => PlayAsync(0));
    }

    public DiscoverySection Section { get; }
    public DiscoveryResult? Result { get; private set; }
    internal Task LoadingTask { get; private set; } = Task.CompletedTask;
    public string Title => IsRadio ? _context.Text[LanguageManager.Keys.DiscoveryRadio] :
        Section.Name ?? _context.Text["Discovery" + Section.Kind];
    public bool IsRadio => Section.Kind == DiscoveryKind.Radio;
    public bool HasTracks => Result?.Tracks.Count > 0;
    public bool HasCards => Cards.Count > 0;
    public bool IsEmpty => !IsLoading && !HasFailed && !HasCards && !HasTracks;
    public string Subtitle => Cards.FirstOrDefault()?.Name ?? "";
    public Uri? Cover => Cards.FirstOrDefault()?.Artwork;
    public ArtworkService Loader { get; }
    public IAsyncRelayCommand PlayAllCommand { get; }
    public IReadOnlyList<DiscoveryCard> Cards { get; private set; } = [];
    public IReadOnlyList<DiscoveryCard> PreviewCovers => HasTracks ? [] : Cards;
    public IReadOnlyList<DiscoveryCard> PreviewTracks => HasTracks ? Cards : [];

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))] private bool _isLoading;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))] private bool _hasFailed;

    [RelayCommand]
    private Task RefreshAsync() => LoadAsync(_lifetime);

    internal Task LoadAsync(CancellationToken cancellationToken)
    {
        if (!LoadingTask.IsCompleted) return LoadingTask;
        return LoadingTask = LoadCoreAsync(cancellationToken);
    }

    private async Task LoadCoreAsync(CancellationToken cancellationToken)
    {
        if (!_account.IsValid || _lifetime.IsCancellationRequested || cancellationToken.IsCancellationRequested) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _account.Token, _lifetime);
        IsLoading = true;
        HasFailed = false;
        try
        {
            var result = await _account.Provider.GetSectionAsync(Section, linked.Token);
            if (linked.IsCancellationRequested || !_account.IsValid) return;
            StartSection(result);
            if (IsRadio)
            {
                _radioLoadedAt = Environment.TickCount64;
                _radioConsumed = false;
            }
            RefreshCards();
        }
        catch (OperationCanceledException) when (linked.IsCancellationRequested) { }
        catch (Exception error)
        {
            // Do not expose provider responses or account details in a tile.
            System.Diagnostics.Trace.WriteLine($"Discovery {_account.Provider.Id}/{Section.Kind}: {error.GetType().Name}");
            if (!linked.IsCancellationRequested && _account.IsValid) HasFailed = true;
        }
        finally { IsLoading = false; }
    }

    private void StartSection(DiscoveryResult result)
    {
        _page = 1;
        _snapshot = !_preview && !result.HasMore && result.LocalPageSize > 0
            ? result : null;
        Result = _snapshot is null ? result : Slice(result, 1);
    }

    private static DiscoveryResult Slice(DiscoveryResult all, int page)
    {
        var count = page * all.LocalPageSize!.Value;
        if (all.Tracks.Count <= count && all.Albums.Count <= count &&
            all.Playlists.Count <= count && all.Links.Count <= count) return all;
        return all with
        {
            HasMore = true, Tracks = all.Tracks.Take(count).ToArray(), Albums = all.Albums.Take(count).ToArray(),
            Playlists = all.Playlists.Take(count).ToArray(), Links = all.Links.Take(count).ToArray()
        };
    }

    internal async Task AppendAsync(CancellationToken cancellationToken)
    {
        if (_preview || !_account.IsValid || Result is not { HasMore: true } current || IsLoading) return;
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _account.Token, _lifetime);
        if (_snapshot is { } all)
        {
            linked.Token.ThrowIfCancellationRequested();
            Result = Slice(all, ++_page);
            RefreshCards();
            return;
        }
        var next = await _account.Provider.GetSectionAsync(Section with { Page = _page + 1 }, linked.Token);
        if (linked.IsCancellationRequested || !_account.IsValid || !ReferenceEquals(Result, current)) return;
        var combined = new DiscoveryResult
        {
            Tracks = current.Tracks.Concat(next.Tracks).DistinctBy(t => t.Id).ToArray(),
            Albums = current.Albums.Concat(next.Albums).DistinctBy(a => a.Id).ToArray(),
            Playlists = current.Playlists.Concat(next.Playlists).DistinctBy(p => p.Id).ToArray(),
            Links = current.Links.Concat(next.Links).DistinctBy(l => (l.Kind, l.Id)).ToArray()
        };
        var advanced = combined.Tracks.Count > current.Tracks.Count || combined.Albums.Count > current.Albums.Count ||
                       combined.Playlists.Count > current.Playlists.Count || combined.Links.Count > current.Links.Count;
        Result = combined with { HasMore = advanced && next.HasMore };
        _page++;
        RefreshCards();
    }

    internal void RefreshCards()
    {
        if (Result is not { } data)
        {
            OnPropertyChanged(nameof(Title));
            return;
        }
        if (data.Tracks.Count > 0)
        {
            var count = IsRadio || Section.Kind == DiscoveryKind.Daily ? 1 : SongCount;
            Cards = !_preview ? [] : data.Tracks.Take(count).Select((track, i) =>
                new DiscoveryCard(track.Title, string.Join(" / ", track.Artists.Select(a => a.Name)),
                    track.ArtworkUri, Loader, IsRadio ? OpenCommand : new AsyncRelayCommand(() => PlayAsync(i)))).ToArray();
        }
        else
        {
            // Keep the full result for the detail page, but only create commands for visible cards.
            var cards = CollectionCards(data);
            if (_preview) cards = cards.Take(CoverCount);
            Cards = cards.ToArray();
        }
        OnPropertyChanged(string.Empty);
    }

    private IEnumerable<DiscoveryCard> CollectionCards(DiscoveryResult data)
    {
        DiscoveryCard Catalog(CatalogItem item) => new(item.Name, item.Subtitle, item.ArtworkUri, Loader,
            new AsyncRelayCommand(() => _navigation.OpenCatalogItemAsync(item, _account)));

        foreach (var playlist in data.Playlists)
        {
            var subtitle = playlist.TrackCount is { } count
                ? _context.Text.Format(LanguageManager.Keys.RemoteTrackCount, count) : null;
            yield return Catalog(new CatalogItem(SearchKind.Playlist, new MusicItemId(_account.Provider.Id, playlist.Id),
                playlist.Name, playlist.ArtworkUri, subtitle));
        }
        foreach (var album in data.Albums)
            yield return Catalog(new CatalogItem(SearchKind.Album, album.Id, album.Title, album.ArtworkUri,
                string.Join(" / ", album.Artists.Select(artist => artist.Name))));
        foreach (var link in data.Links)
            yield return new DiscoveryCard(link.Name ?? Title, null, link.ArtworkUri, Loader,
                new AsyncRelayCommand(() => _navigation.OpenSectionAsync(_account, link, null)));
    }

    [RelayCommand]
    private async Task OpenAsync()
    {
        if (!IsRadio)
        {
            if (Result is null || HasFailed)
            {
                await LoadAsync(_lifetime);
                if (Result is null || HasFailed || !IsCurrentShelf) return;
            }
            await _navigation.OpenSectionAsync(_account, Section, Result);
            return;
        }

        var session = _context.Host.Get<PlaybackSessionService>();
        var request = session.Snapshot.RequestId;
        if (!HasTracks || HasFailed || _radioConsumed ||
            Environment.TickCount64 - _radioLoadedAt > RadioPreviewLifetime.TotalMilliseconds)
            await LoadAsync(_lifetime);
        if (!IsCurrentShelf || HasFailed || !HasTracks || request != session.Snapshot.RequestId) return;

        // Keep the feed alive across page eviction, but never across an account change.
        var fetch = RadioFetcher(_account.Provider, Section);
        _radioConsumed = true;
        await _playback.ExecutePlaybackAsync(ct => session.PlayRadioAsync(Result!.Tracks, fetch, _account.Token, ct));
    }

    private static Func<CancellationToken, Task<IReadOnlyList<Track>>> RadioFetcher(
        IDiscoveryProvider provider, DiscoverySection section) =>
        async token => (await provider.GetSectionAsync(section, token).ConfigureAwait(false)).Tracks;

    private bool IsCurrentShelf => _account.IsValid && !_lifetime.IsCancellationRequested &&
        _navigation.IsLibrary && _navigation.Discovery.Current?.Sections.Contains(this) == true;

    private Task PlayAsync(int index)
    {
        if (!_account.IsValid || Result is not { Tracks.Count: > 0 } result || index >= result.Tracks.Count)
            return Task.CompletedTask;
        return _playback.ExecutePlaybackAsync(ct => _context.Host.Get<PlaybackSessionService>()
            .PlayPlaylistAsync(result.Tracks, index, cancellationToken: ct));
    }
}
