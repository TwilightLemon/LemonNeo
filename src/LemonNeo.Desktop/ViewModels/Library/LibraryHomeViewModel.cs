using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Core.Library;
using LemonNeo.Core.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Library;

public sealed record HomePlaylist(Guid Id, string Name, Uri? Artwork, string Summary, bool CanPlay,
    string PlayLabel, ArtworkService Loader, AsyncRelayCommand<Guid> Open, AsyncRelayCommand<Guid> Play);

public sealed record HomeChartRow(string Name, string Count, double Fraction);

public sealed class LibraryHomeViewModel : PageViewModel
{
    private const int PreviewCount = 3;
    private readonly DesktopNavigation _navigation;
    private readonly PlaybackViewModel _playback;
    private readonly AsyncRelayCommand<Guid> _openPlaylist;
    private readonly AsyncRelayCommand<Guid> _playPlaylist;
    private bool _expanded;
    private DateTime _now = DateTime.Now;
    private bool _dirty = true;

    public LibraryHomeViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback)
        : base(context, DesktopRoutes.Library)
    {
        _navigation = navigation;
        _playback = playback;
        _openPlaylist = new AsyncRelayCommand<Guid>(id => Find(id) is null ? Task.CompletedTask :
            _navigation.NavigateAsync(DesktopRoutes.Library, id));
        _playPlaylist = new AsyncRelayCommand<Guid>(id => PlayAsync(Find(id), false));
        SurpriseCommand = new AsyncRelayCommand(() =>
        {
            var choices = Context.Playlists.Where(p => p.Items.Count > 0).ToArray();
            return choices.Length == 0 ? Task.CompletedTask : PlayAsync(choices[Random.Shared.Next(choices.Length)], true);
        });
        ToggleAllCommand = new RelayCommand(() =>
        {
            _expanded = !_expanded;
            RefreshPlaylists();
        });
        Context.LibraryChanged += OnLibraryChanged;
        if (Context.IsInitialized) Refresh();
    }

    public DiscoveryService Discovery => _navigation.Discovery;
    internal override object? ScrollScope => Discovery.Current?.Account.Token;
    public AsyncRelayCommand<string> NavigateCommand => _navigation.NavigateCommand;
    public AsyncRelayCommand SurpriseCommand { get; }
    public RelayCommand ToggleAllCommand { get; }
    public string DateLabel => _now.ToString(_text.Culture.TwoLetterISOLanguageName == "zh" ?
        "M月d日  dddd" : "dddd, MMMM d", _text.Culture);
    public string Greeting => _text[!HasTracks ? "HomeWelcome" : _now.Hour switch
    {
        < 5 => "HomeNight",
        < 12 => "HomeMorning",
        < 18 => "HomeNoon",
        _ => "HomeEvening"
    }];

    public string PlaylistCount { get; private set; } = "";
    public string TrackCount { get; private set; } = "";
    public string Duration { get; private set; } = "";
    public bool HasTracks { get; private set; }
    public bool HasPlaylists => Playlists.Count != 0;
    public int PlaylistColumns => Math.Clamp(Playlists.Count, 1, 3);
    public bool IsExpanded => _expanded;
    public bool CanExpand => Context.Playlists.Count > PreviewCount;
    public string ListHeading => _text[_expanded ? "HomeAll" : "HomeRecent"];
    public string ToggleLabel => _text[_expanded ? "HomeLess" : "HomeAll"];
    public IReadOnlyList<HomePlaylist> Playlists { get; private set; } = [];
    public IReadOnlyList<HomeChartRow> Artists { get; private set; } = [];
    public IReadOnlyList<HomeChartRow> Sources { get; private set; } = [];
    public bool HasArtists => Artists.Count > 0;

    private Playlist? Find(Guid id) => Context.Playlists.FirstOrDefault(p => p.Id == id);

    private Task PlayAsync(Playlist? playlist, bool randomStart)
    {
        if (playlist is not { Items.Count: > 0 }) return Task.CompletedTask;
        var items = TrackSorting.Order(playlist, TrackSort.Manual).Select(item => new PlaybackQueueItem
        {
            Track = item.Track, PlaylistEntry = new PlaylistEntryId(playlist.Id, item.Id)
        }).ToArray();
        var index = randomStart ? Random.Shared.Next(items.Length) : 0;
        return _playback.ExecutePlaybackAsync(ct => _host.Get<PlaybackSessionService>()
            .PlayItemsAsync(items, index, cancellationToken: ct));
    }

    private void OnLibraryChanged(object? sender, EventArgs args)
    {
        _dirty = true;
        if (IsNavigationActive) Refresh();
    }

    public override Task ActivateAsync()
    {
        if (_dirty) Refresh();
        UpdateClock();
        Discovery.Activate();
        return Task.CompletedTask;
    }

    internal void UpdateClock()
    {
        var now = DateTime.Now;
        if (_now.Date == now.Date && _now.Hour == now.Hour) return;
        if (_now.Date != now.Date && IsNavigationActive) Discovery.Activate();
        _now = now;
        OnPropertyChanged(nameof(Greeting));
        OnPropertyChanged(nameof(DateLabel));
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        if (Context.IsInitialized) Refresh();
    }

    private string Count(int value) => value.ToString("N0", _text.Culture);

    private void Refresh()
    {
        _dirty = false;
        var totals = LibraryStatistics.Calculate(Context.Playlists);
        HasTracks = totals.Unique.Count > 0;
        PlaylistCount = Count(totals.PlaylistCount);
        TrackCount = Count(totals.Unique.Count);
        Duration = totals.DurationText;
        var artists = totals.Artists().Take(5).ToArray();
        Artists = artists.Select(a => new HomeChartRow(a.Name, Count(a.Count), (double)a.Count / artists[0].Count)).ToArray();
        var providers = _host.Get<IProviderRegistry>();
        var sources = totals.Sources().ToArray();
        string SourceName(string id) => id switch
        {
            "local" => _text[LanguageManager.Keys.HomeLocal],
            "library" => _text[LanguageManager.Keys.HomeManual],
            _ => providers.Get(id)?.Descriptor.Name ?? id
        };
        var visible = sources.Length > 5 ? 4 : sources.Length;
        var chart = sources.Take(visible).Select(s =>
            new HomeChartRow(SourceName(s.Provider), Count(s.Count), (double)s.Count / totals.Unique.Count)).ToList();
        if (visible < sources.Length)
        {
            var other = sources.Skip(visible).Sum(s => s.Count);
            chart.Add(new HomeChartRow(_text[LanguageManager.Keys.HomeOther], Count(other), (double)other / totals.Unique.Count));
        }
        Sources = chart;
        RefreshPlaylists();
    }

    private void RefreshPlaylists()
    {
        if (!CanExpand) _expanded = false;
        var loader = _host.Get<ArtworkService>();
        Playlists = Context.Playlists.OrderByDescending(p => p.UpdatedAt).Take(_expanded ? int.MaxValue : PreviewCount)
            .Select(p => new HomePlaylist(p.Id, p.Name,
                PlaylistArtworkFiles.ResolveForDisplay(_host.StorageLocations.LibraryDirectory, p),
                _text.Format(LanguageManager.Keys.RemoteTrackCount, Count(p.Items.Count)), p.Items.Count > 0,
                _text.Format(LanguageManager.Keys.HomePlayList, p.Name), loader, _openPlaylist, _playPlaylist)).ToArray();
        OnPropertyChanged(string.Empty);
    }

    public override async ValueTask DisposeAsync()
    {
        Context.LibraryChanged -= OnLibraryChanged;
        await base.DisposeAsync();
    }
}
