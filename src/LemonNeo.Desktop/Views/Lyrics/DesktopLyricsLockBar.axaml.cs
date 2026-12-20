using Avalonia;
using Avalonia.Controls;
using LemonNeo.Desktop.Platform;

namespace LemonNeo.Desktop.Views.Lyrics;

// The locked lyric window passes all pointer input through to the underlying application.
// Only this small, non-activating owned window should intercept clicks.
public partial class DesktopLyricsLockBar : Window
{
    public DesktopLyricsLockBar()
    {
        InitializeComponent();
        DesktopLyricsPlatform.Configure(this, clickThroughWhenFixed: false);
        Opened += (_, _) => DesktopLyricsPlatform.OnOpened(this);
        UnlockButton.Click += (_, _) => (Owner as DesktopLyricsWindow)?.SetLocked(false);
        CloseButton.Click += (_, _) => (Owner as DesktopLyricsWindow)?.Close();
    }

    internal void PlaceAbove(DesktopLyricsWindow lyrics)
    {
        var scale = lyrics.DesktopScaling;
        var width = (int)Math.Ceiling(Width * scale);
        var height = (int)Math.Ceiling(Height * scale);
        var x = lyrics.Position.X + ((int)Math.Round(lyrics.Bounds.Width * scale) - width) / 2;
        var y = lyrics.Position.Y - height - (int)Math.Round(4 * scale);
        if (lyrics.Screens.ScreenFromWindow(lyrics)?.WorkingArea is { } area)
        {
            x = Math.Clamp(x, area.X, Math.Max(area.X, area.Right - width));
            y = Math.Clamp(y, area.Y, Math.Max(area.Y, area.Bottom - height));
        }
        var target = new PixelPoint(x, y);
        if (Position != target) Position = target;
    }
}
