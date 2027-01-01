using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using LemonNeo.Application.Library;
using LemonNeo.Core.Music;
using LemonNeo.Desktop.Views.Library;
using Xunit;

namespace LemonNeo.Desktop.Tests;

[Collection("Avalonia")]
public sealed class TrackExportProgressTests(AvaloniaFixture fixture)
{
    [Fact]
    public async Task ShowsStageAndBatchProgressWithoutBlockingPlayback()
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await fixture.Session.Dispatch(async () =>
        {
            var owner = new Window();
            owner.Show();
            try
            {
                var window = new TrackExportProgressWindow();
                window.Show(owner);
                var song = new Track { Id = new("local", "1"), Title = "Midnight in the Gardens",
                    Artists = [new() { Name = "Lemon Neo" }] };
                window.BeginTrack(song, 3, 12);
                var bar = window.FindControl<ProgressBar>("StageProgress")!;
                Assert.True(bar.IsIndeterminate);
                Assert.Equal("3 / 12", window.FindControl<TextBlock>("TrackNumber")!.Text);
                Assert.True(owner.IsEnabled);
                window.Report(new(TrackExportStage.Encoding, 0.64));
                while (bar.IsIndeterminate) await Task.Delay(10, timeout.Token);
                Assert.Equal(0.64, bar.Value);
                Assert.Contains("FLAC", window.FindControl<TextBlock>("StageLabel")!.Text);
                window.UpdateLayout();
                Assert.True(bar.Bounds.Width > 300);
                window.BeginTrack(song with { Title = new string('A', 300), Artists = [] }, 4, 12);
                Assert.True(bar.IsIndeterminate);
                Assert.False(window.FindControl<TextBlock>("Artists")!.IsVisible);
                window.UpdateLayout();
                Assert.True(window.FindControl<TextBlock>("TrackNumber")!.Bounds.Right <= window.Bounds.Width);
                var cancel = window.GetVisualDescendants().OfType<Button>().Single(b => b.IsCancel);
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(window.IsVisible);
                return true;
            }
            finally { owner.Close(); }
        }, timeout.Token);
    }
}

