using Avalonia;
using Avalonia.Media;

namespace LemonNeo.Desktop.Abstractions.Lyrics;

public static class LyricBrushes
{
    public static IBrush Fade(Color tint, bool horizontal, double edgeFraction)
    {
        var edge = Color.FromArgb(0, tint.R, tint.G, tint.B);
        return new LinearGradientBrush
        {
            StartPoint = RelativePoint.TopLeft,
            EndPoint = new RelativePoint(horizontal ? 1 : 0, horizontal ? 0 : 1, RelativeUnit.Relative),
            GradientStops = [new(edge, 0), new(tint, edgeFraction), new(tint, 1 - edgeFraction), new(edge, 1)]
        };
    }
}
