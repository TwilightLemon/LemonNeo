using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using LemonNeo.Desktop.ViewModels.Library;
using LemonNeo.Desktop.Views.Shell;

namespace LemonNeo.Desktop.Views.Library;

public partial class LibraryHomeView : UserControl
{
    private readonly DispatcherTimer _clock = new() { Interval = TimeSpan.FromMinutes(1) };

    public LibraryHomeView()
    {
        InitializeComponent();
        // Leave the banner actions above the floating playback bar on short windows.
        SizeChanged += (_, e) => Classes.Set("short", e.NewSize.Height < 620);
        _clock.Tick += (_, _) => (DataContext as LibraryHomeViewModel)?.UpdateClock();
        Loaded += (_, _) => _clock.Start();
        Unloaded += (_, _) => _clock.Stop();
    }

    private async void OnCreate(object? sender, RoutedEventArgs args)
    {
        if (TopLevel.GetTopLevel(this) is MainWindow window)
            await window.ShowCreatePlaylistAsync(sender == ImportFolderButton);
    }
}
