using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Discovery;

public sealed partial class DiscoveryViewModel : PageViewModel
{
    private readonly DesktopNavigation _navigation;
    private readonly PlaybackViewModel _playback;
    private DateOnly _loadedOn;
    public DiscoveryAccount Account { get; }
    public IReadOnlyList<DiscoveryShelf> Sections { get; private set; } = [];
    private IReadOnlyList<DiscoveryShelf> Highlights { get; set; } = [];
    public IReadOnlyList<DiscoveryShelf> Rows { get; private set; } = [];
    public bool IsKugou => Account.Provider.Id == MusicIdNamespaces.KugouMusic;
    public bool IsQQ => Account.Provider.Id == MusicIdNamespaces.QQMusic;
    public IReadOnlyList<DiscoveryShelf> Tiles => IsKugou ? Highlights : [];
    public IReadOnlyList<DiscoveryShelf> Banners => IsKugou ? [] : Highlights;
    public DiscoveryShelf? Mix => Sections.FirstOrDefault(s => s.Section.Kind == DiscoveryKind.PersonalMix);
    public DiscoveryShelf? Playlists => Sections.FirstOrDefault(s => s.Section.Kind == DiscoveryKind.Playlists);
    public bool ShowEmpty => !IsBusy && Sections.Count == 0;

    public DiscoveryViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        DiscoveryAccount account) : base(context, DesktopRoutes.Discovery)
    {
        Account = account;
        _navigation = navigation;
        _playback = playback;
    }

    public override Task ActivateAsync() => Sections.Count == 0 || _loadedOn != DateOnly.FromDateTime(DateTime.Now)
        ? RefreshAsync() : Task.CompletedTask;

    [RelayCommand]
    private Task RefreshAsync() => ExecuteAsync(async ct =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Account.Token, ct);
        if (!Account.IsValid) return;
        var today = DateOnly.FromDateTime(DateTime.Now);
        var sections = await Account.Provider.GetSectionsAsync(linked.Token);
        if (linked.IsCancellationRequested || !Account.IsValid) return;

        // Leave displayed cards and in-flight section requests in place during a refresh.
        if (!Sections.Select(s => s.Section).SequenceEqual(sections))
            UpdateLayout(sections);
        await Task.WhenAll(Sections.Select(s => s.LoadAsync(linked.Token)));
        if (!linked.IsCancellationRequested && Account.IsValid) _loadedOn = today;
    });

    private void UpdateLayout(IReadOnlyList<DiscoverySection> sections)
    {
        var previous = Sections;
        Sections = sections.Select(section => previous.FirstOrDefault(s => s.Section == section) ??
            new DiscoveryShelf(Context, _navigation, _playback, Account, section, LifetimeToken, preview: true)).ToArray();
        Highlights = Sections.Where(s => IsKugou ? s.Section.Kind != DiscoveryKind.NewAlbums :
            s.Section.Kind is DiscoveryKind.Radio or DiscoveryKind.Daily).ToArray();
        Rows = Sections.Where(s => s.Section.Kind switch
        {
            DiscoveryKind.Radio or DiscoveryKind.PersonalMix => false,
            DiscoveryKind.Daily or DiscoveryKind.Charts => !IsKugou,
            _ => true
        }).ToArray();
        if (IsQQ) Rows = Rows.OrderByDescending(s => s.Section.Kind == DiscoveryKind.NewSongs).ToArray();
        OnPropertyChanged(string.Empty);
    }

    protected override void RaiseInteractionProperties()
    {
        base.RaiseInteractionProperties();
        OnPropertyChanged(nameof(ShowEmpty));
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        foreach (var section in Sections) section.RefreshCards();
    }

    public override async ValueTask DisposeAsync()
    {
        await base.DisposeAsync();
        await Task.WhenAll(Sections.Select(s => s.LoadingTask));
    }
}
