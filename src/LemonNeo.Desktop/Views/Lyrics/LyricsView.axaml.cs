using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using LemonNeo.Application.Lyrics;
using LemonNeo.Desktop.ViewModels.Lyrics;
using LemonNeo.Desktop.Views.Shell;

namespace LemonNeo.Desktop.Views.Lyrics;

public partial class LyricsView : UserControl
{
    public LyricsView()
    {
        InitializeComponent();
        SizeChanged += (_, _) => UpdateLayoutMode();
    }

    private void OnOpenLyricEffects(object? sender, RoutedEventArgs args) =>
        (TopLevel.GetTopLevel(this) as MainWindow)?.OpenLyricEffects();

    private async void OnSearchLyrics(object? sender, RoutedEventArgs e)
    {
        if (DataContext is not LyricsViewModel { IsStopped: false } vm ||
            TopLevel.GetTopLevel(this) is not Window owner) return;
        var playback = vm.Playback.Snapshot;
        if (PlaybackLyricsService.GetSearchTrack(playback) is not { } track) return;
        var dialog = new LyricsSearchDialog(vm.LyricsSearch, track, vm.CurrentLyrics,
            playback.CurrentPlaylistEntry is not null, vm.Providers);
        void CheckTrack(object? _, EventArgs args)
        {
            var current = vm.Playback.Snapshot;
            if (current.RequestId != playback.RequestId || current.CurrentQueueItemId != playback.CurrentQueueItemId ||
                current.CurrentTrack?.Id != track.Id || vm.IsStopped) dialog.Close();
        }

        vm.Playback.MetadataChanged += CheckTrack;
        vm.Playback.StateChanged += CheckTrack;
        try
        {
            if (await dialog.ShowDialog<LyricsChoice?>(owner) is { } choice)
                await vm.SelectLyricsAsync(playback.RequestId, choice.Selection);
        }
        finally
        {
            vm.Playback.MetadataChanged -= CheckTrack;
            vm.Playback.StateChanged -= CheckTrack;
        }
    }

    private void UpdateLayoutMode()
    {
        var size = Math.Clamp(Math.Min(Bounds.Width * .36, Bounds.Height * .7), 180, 512);
        NowPlayingCover.Width = NowPlayingCover.Height = size;
    }
}
