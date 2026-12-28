using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using LemonNeo.Desktop.Controls.Backgrounds;
using LemonNeo.Desktop.Controls.Playback;
using LemonNeo.Desktop.ViewModels.Shell;
using LemonNeo.Desktop.Views.Lyrics;

namespace LemonNeo.Desktop.Views.Shell;

public partial class MainWindow
{
    private sealed record Immersion(LyricsView Page, MainViewModel Shell, WindowState State,
        PixelPoint Position, Size Size, bool Expanded);

    private Immersion? _immersion;
    internal AudioVisualizer LyricSpectrum => PlaybackSpectrum;
    internal AppleMusicMeshBackground LyricBackground => DynamicArtworkBackground;

    internal void ToggleLyricImmersion(LyricsView page)
    {
        if (_immersion is not null)
        {
            ExitLyricImmersion(page);
            return;
        }

        if (DataContext is not MainViewModel { Navigation.IsLyrics: true } vm ||
            !ReferenceEquals(vm.Navigation.Host.Child, page)) return;
        _immersion = new Immersion(page, vm, WindowState, Position, _normalSize, vm.IsLyricsExpanded);
        vm.SetLyricImmersion(true, vm.IsLyricsExpanded);
        page.SetImmersive(true);
        WindowState = WindowState.FullScreen;
    }

    private void OnImmersionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Handled || e.Key != Key.Escape || _immersion is not { } session) return;
        e.Handled = true;
        if (session.Page.DismissFlyout()) return;
        if (VolumePopup.IsOpen) VolumePopup.IsOpen = false;
        else if (SourceDetailsPopup.IsOpen) SourceDetailsPopup.IsOpen = false;
        else if (session.Shell.IsQueueOpen) session.Shell.IsQueueOpen = false;
        else ExitLyricImmersion(session.Page);
    }

    internal void ExitLyricImmersion(LyricsView page)
    {
        if (_immersion is not { } session || session.Page != page) return;
        _immersion = null;
        page.SetImmersive(false);
        session.Shell.SetLyricImmersion(false, session.Expanded);
        // A window that was already fullscreen belongs to the OS, not the lyric page.
        if (session.State == WindowState.FullScreen) return;
        WindowState = session.State;
        _maximized = session.State == WindowState.Maximized;
        _normalSize = session.Size;
        if (_maximized || session.Size.Width < MinWidth || session.Size.Height < MinHeight) return;
        var position = session.Position;
        var screen = Screens.ScreenFromPoint(position) ?? Screens.ScreenFromWindow(this) ?? Screens.Primary;
        if (screen is not null)
        {
            var work = screen.WorkingArea;
            var scale = screen.Scaling;
            var size = new Size(Math.Min(session.Size.Width, work.Width / scale),
                Math.Min(session.Size.Height, work.Height / scale));
            _normalSize = size;
            position = new PixelPoint(
                Math.Clamp(position.X, work.X, Math.Max(work.X, work.Right - (int)(size.Width * scale))),
                Math.Clamp(position.Y, work.Y, Math.Max(work.Y, work.Bottom - (int)(size.Height * scale))));
        }
        var restored = _normalSize;
        Width = restored.Width;
        Height = restored.Height;
        Position = position;
    }
}
