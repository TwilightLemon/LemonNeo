using Avalonia.Media;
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
    private const int FeaturedCount = 3;
    private const int CoverCount = 5;
    private const int SongCount = 9;
    private readonly DesktopContext _context;
    private readonly DesktopNavigation _navigation;
    private readonly PlaybackViewModel _playback;
    private readonly DiscoveryAccount _account;
    private readonly CancellationToken _lifetime;
    private readonly bool _preview;
    private long _radioLoadedAt;
    private bool _radioConsumed;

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
        Result = initial;
        Loader = context.Host.Get<ArtworkService>();
        Background = account.Theme.SectionBackground(section.Kind);
        PlayAllCommand = IsRadio ? OpenCommand : new AsyncRelayCommand(() => PlayAsync(0));
    }

    public DiscoverySection Section { get; }
    public DiscoveryResult? Result { get; private set; }
    internal Task LoadingTask { get; private set; } = Task.CompletedTask;
    public string Title => Section.Name ?? _context.Text["Discovery" + Section.Kind];
    public bool IsRadio => Section.Kind is DiscoveryKind.Radio or DiscoveryKind.PersonalMix;
    public bool HasTracks => Result?.Tracks.Count > 0;
    public bool HasCards => Cards.Count > 0;
    public bool IsEmpty => !IsLoading && !HasFailed && !HasCards && !HasTracks;
    public string Subtitle => Cards.FirstOrDefault()?.Name ?? "";
    public Uri? Cover => Cards.FirstOrDefault()?.Artwork;
    public ArtworkService Loader { get; }
    public IBrush Background { get; }
    public IAsyncRelayCommand PlayAllCommand { get; }
    public IReadOnlyList<DiscoveryCard> Cards { get; private set; } = [];
    private bool HasPosters => _account.Provider.Id == MusicIdNamespaces.QQMusic && Section.Kind == DiscoveryKind.Playlists;
    public IReadOnlyList<DiscoveryCard> PreviewCovers { get; private set; } = [];
    public IReadOnlyList<DiscoveryCard> PreviewTracks => HasTracks ? Cards : [];
    public IReadOnlyList<DiscoveryCard> Featured { get; private set; } = [];
    public bool ShowRow => !HasPosters || Cards.Count is 0 or > FeaturedCount || HasFailed;

    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty))] private bool _isLoading;
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(IsEmpty), nameof(ShowRow))] private bool _hasFailed;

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
            Result = result;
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
            HasFailed = true;
        }
        finally { IsLoading = false; }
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
            Cards = !_preview ? [] : data.Tracks.Take(IsRadio ? 1 : SongCount).Select((track, i) =>
                new DiscoveryCard(track.Title, string.Join(" / ", track.Artists.Select(a => a.Name)),
                    track.ArtworkUri, Loader, IsRadio ? OpenCommand : new AsyncRelayCommand(() => PlayAsync(i)))).ToArray();
        }
        else
        {
            // Keep the full result for the detail page, but only create commands for visible cards.
            var cards = CollectionCards(data);
            if (_preview) cards = cards.Take(CoverCount + (HasPosters ? FeaturedCount : 0));
            Cards = cards.ToArray();
        }
        Featured = _preview && HasPosters ? Cards.Take(FeaturedCount).ToArray() : [];
        PreviewCovers = _preview && !HasTracks ? Cards.Skip(Featured.Count).ToArray() : [];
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
            if (Result is null)
            {
                await LoadAsync(_lifetime);
                if (Result is null || !IsCurrentShelf) return;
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
        _navigation.Current is DiscoveryViewModel home && home.Sections.Contains(this);

    private Task PlayAsync(int index)
    {
        if (!_account.IsValid || Result is not { Tracks.Count: > 0 } result || index >= result.Tracks.Count)
            return Task.CompletedTask;
        return _playback.ExecutePlaybackAsync(ct => _context.Host.Get<PlaybackSessionService>()
            .PlayPlaylistAsync(result.Tracks, index, cancellationToken: ct));
    }
}
