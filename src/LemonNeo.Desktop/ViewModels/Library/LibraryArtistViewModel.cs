using LemonNeo.Application.Library;
using LemonNeo.Application.Playback;
using LemonNeo.Desktop.Services;
using LemonNeo.Desktop.ViewModels.Playback;
using LemonNeo.Desktop.ViewModels.Shared;

namespace LemonNeo.Desktop.ViewModels.Library;

public sealed class LibraryArtistViewModel : TrackListViewModel
{
    private readonly PlaybackSessionService _session;

    internal LibraryArtistViewModel(DesktopContext context, DesktopNavigation navigation,
        PlaybackViewModel playback, string artist) : base(context, navigation, playback, DesktopRoutes.Library)
    {
        PageTitle = artist;
        _session = context.Host.Get<PlaybackSessionService>();
        RefreshTracks();
    }

    public override string PageTitle { get; }

    protected override IEnumerable<TrackRow> GetTracks() =>
        LibraryStatistics.Calculate(Context.Playlists).ByArtist(PageTitle)
            .Select((track, index) => new TrackRow(track, index + 1, _text));

    public override Task PlayAsync(TrackRow? selected = null)
    {
        if (!CanPlay) return Task.CompletedTask;
        var tracks = Tracks.Select(row => row.Track).ToArray();
        var start = selected is null ? 0 : Tracks.IndexOf(selected);
        return start < 0 ? Task.CompletedTask : Playback.ExecutePlaybackAsync(ct =>
            _session.PlayPlaylistAsync(tracks, start, cancellationToken: ct));
    }
}
