using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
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
    public IReadOnlyList<DiscoveryShelf> Banners { get; private set; } = [];
    public IReadOnlyList<DiscoveryShelf> Rows { get; private set; } = [];
    public bool HasFailed { get; private set; }
    public bool ShowEmpty => !IsBusy && !HasFailed && Sections.Count == 0;

    public DiscoveryViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        DiscoveryAccount account) : base(context, DesktopRoutes.Discovery)
    {
        Account = account;
        _navigation = navigation;
        _playback = playback;
    }

    public override Task ActivateAsync() => Account.IsValid && _loadedOn != DateOnly.FromDateTime(DateTime.Now)
        ? RefreshAsync() : Task.CompletedTask;

    [RelayCommand]
    private Task RefreshAsync() => ExecuteAsync(async ct =>
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(Account.Token, ct);
        if (!Account.IsValid) return;
        var today = DateOnly.FromDateTime(DateTime.Now);
        IReadOnlyList<DiscoverySection> sections;
        HasFailed = false;
        OnPropertyChanged(nameof(HasFailed));
        try { sections = await Account.Provider.GetSectionsAsync(linked.Token); }
        catch (Exception error)
        {
            if (linked.IsCancellationRequested || !Account.IsValid) return;
            System.Diagnostics.Trace.WriteLine($"Discovery {Account.Provider.Id}: {error.GetType().Name}");
            HasFailed = true;
            OnPropertyChanged(nameof(HasFailed));
            return;
        }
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
        var ordered = Sections.OrderBy(s => s.Section.Kind switch
        {
            DiscoveryKind.Daily => 0,
            DiscoveryKind.Radio => 1,
            DiscoveryKind.NewSongs => 2,
            DiscoveryKind.Playlists => 3,
            DiscoveryKind.Charts => 4,
            DiscoveryKind.NewAlbums => 5,
            _ => 6
        }).ToArray();
        Banners = ordered.Where(s => s.Section.Kind is DiscoveryKind.Daily or DiscoveryKind.Radio).ToArray();
        Rows = ordered.Where(s => s.Section.Kind is not (DiscoveryKind.Daily or DiscoveryKind.Radio)).ToArray();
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
