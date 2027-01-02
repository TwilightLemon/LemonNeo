using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Services;

namespace LemonNeo.Desktop.Views.Library;

public partial class TrackExportProgressWindow : Window, IProgress<TrackExportProgress>
{
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromMilliseconds(80) };
    private TrackExportProgress? _latest;

    public TrackExportProgressWindow()
    {
        InitializeComponent();
        _timer.Tick += (_, _) => RefreshProgress();
        Opened += (_, _) => _timer.Start();
        Closed += (_, _) => _timer.Stop();
    }

    public void BeginTrack(Track track, int number, int total)
    {
        TrackTitle.Text = track.Title;
        Artists.Text = string.Join(", ", track.Artists.Select(artist => artist.Name));
        Artists.IsVisible = !string.IsNullOrEmpty(Artists.Text);
        TrackNumber.Text = $"{number} / {total}";
        Report(new TrackExportProgress(TrackExportStage.Resolving));
        RefreshProgress();
    }

    // Sample the latest value instead of posting every network block to the UI dispatcher.
    public void Report(TrackExportProgress value) => Interlocked.Exchange(ref _latest, value);

    private void RefreshProgress()
    {
        if (Interlocked.Exchange(ref _latest, null) is not { } update) return;
        var text = LanguageManager.GetCurrentValue(update.Stage switch
        {
            TrackExportStage.Copying => LanguageManager.Keys.ExportCopying,
            TrackExportStage.Encoding => LanguageManager.Keys.ExportEncoding,
            TrackExportStage.Metadata => LanguageManager.Keys.ExportMetadata,
            TrackExportStage.Verifying => LanguageManager.Keys.ExportVerifying,
            TrackExportStage.Publishing => LanguageManager.Keys.ExportPublishing,
            _ => LanguageManager.Keys.ExportResolving
        });
        StageLabel.Text = text;
        StageProgress.IsIndeterminate = update.Fraction == null;
        StageProgress.Value = update.Fraction ?? 0;
        Percentage.Text = update.Fraction?.ToString("P0");
    }

    private void OnCancel(object? sender, RoutedEventArgs args) => Close();
}
