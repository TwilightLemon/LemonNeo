using CommunityToolkit.Mvvm.Input;
using LemonNeo.Abstractions.Providers;
using LemonNeo.Application.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Discovery;

public sealed partial class DiscoveryDetailViewModel : TrackListViewModel, IPagedList
{
    private readonly DiscoveryAccount _account;
    public DiscoveryShelf Shelf { get; }
    public override string PageTitle => Shelf.Title;
    public override string? PageSummary => Shelf.HasTracks ? TrackSummary : _account.Name;
    public bool CanLoadMore => CanInteract && _account.IsValid && Shelf.Result?.HasMore == true;

    public Task LoadMoreAsync() => !CanLoadMore ? Task.CompletedTask : RunOperationAsync(async ct =>
    {
        await Shelf.AppendAsync(ct);
        if (_account.IsValid && !ct.IsCancellationRequested) RefreshTracks();
    }, busyDelay: TimeSpan.FromMilliseconds(300));

    internal DiscoveryDetailViewModel(DesktopContext context, DesktopNavigation navigation, PlaybackViewModel playback,
        DiscoveryAccount account, DiscoverySection section, DiscoveryResult? initial)
        : base(context, navigation, playback, DesktopRoutes.Discovery)
    {
        _account = account;
        Shelf = new DiscoveryShelf(context, navigation, playback, account, section, LifetimeToken, preview: false, initial);
        if (initial is not null)
        {
            Shelf.RefreshCards();
            RefreshTracks();
        }
    }

    public override async Task ActivateAsync()
    {
        await base.ActivateAsync();
        if (Shelf.Result is null) await ReloadAsync();
    }

    [RelayCommand]
    private Task ReloadAsync() => ExecuteAsync(async ct =>
    {
        await Shelf.LoadAsync(ct);
        if (!_account.IsValid || ct.IsCancellationRequested || Shelf.HasFailed) return;
        Filter = "";
        IsSelectionMode = false;
        RefreshTracks();
    });

    protected override IEnumerable<TrackRow> GetTracks() =>
        Shelf.Result?.Tracks.Select((track, i) => new TrackRow(track, i + 1, _text)) ?? [];

    protected override string RowKey(TrackRow row) => $"{row.Number}:{row.Identity}";

    public override Task PlayAsync(TrackRow? selected = null)
    {
        if (!CanPlay || !_account.IsValid) return Task.CompletedTask;
        var tracks = Tracks.Select(row => row.Track).ToArray();
        var start = selected is null ? 0 : Tracks.IndexOf(selected);
        return start < 0 ? Task.CompletedTask : Playback.ExecutePlaybackAsync(ct =>
            _host.Get<PlaybackSessionService>().PlayPlaylistAsync(tracks, start, cancellationToken: ct));
    }

    protected override void RefreshLocalizedProperties()
    {
        base.RefreshLocalizedProperties();
        Shelf.RefreshCards();
    }
}
